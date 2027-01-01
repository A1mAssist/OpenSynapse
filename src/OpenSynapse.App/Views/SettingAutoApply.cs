using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.System;
using OpenSynapse.App.Controls;

namespace OpenSynapse.App.Views;

/// <summary>Commit boundaries for device settings; the caller compares drafts to confirmed state.</summary>
internal sealed class SettingAutoApply
{
    private static readonly ConditionalWeakTable<FrameworkElement, SettingAutoApply> Editors = new();
    private readonly StackPanel _group;
    private readonly SettingApplyQueue _queue;
    private readonly Func<object?> _getContext;
    private readonly Func<Func<Task<string?>>?> _prepareApply;
    private readonly HashSet<DependencyObject> _hooked = [];
    private readonly Dictionary<DependencyObject, Action> _unhook = [];
    private readonly DispatcherTimer _delay = new();
    private readonly DispatcherTimer _dismiss = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _retry = new() { Visibility = Visibility.Collapsed };
    private readonly Grid _feedback = new() { ColumnSpacing = 8, MinHeight = 18, Visibility = Visibility.Collapsed };
    private object? _scheduledContext;
    private DependencyObject[] _scheduledInputs = [];
    private object? _retryContext;
    private Func<Task<string?>>? _retryApply;
    private bool _pointerDown;
    private bool _applying;
    private bool _scheduledUserEdit;
    private bool _refreshQueued;
    private UIElement? _pointerRoot;
    private long _revision;
    private long _scheduleRevision;
    private (DependencyObject Input, object Value)[]? _submittedValues;

    // Some panels can resolve an error without repeating an already confirmed device write.
    internal Func<bool>? FailureHandledByPanel { get; set; }

    internal static SettingAutoApply Attach(StackPanel group, SettingApplyQueue queue,
        Func<object?> getContext, Func<Func<Task<string?>>?> prepareApply) =>
        new(group, queue, getContext, prepareApply);

    internal void CommitEdit()
    {
        // Explicit actions can change a draft without changing a hooked input.
        _submittedValues = null;
        Schedule(TimeSpan.Zero, userEdit: true);
    }

    private SettingAutoApply(StackPanel group, SettingApplyQueue queue,
        Func<object?> getContext, Func<Func<Task<string?>>?> prepareApply)
    {
        _group = group;
        _queue = queue;
        _getContext = getContext;
        _prepareApply = prepareApply;
        Editors.AddOrUpdate(group, this);
        _feedback.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        _feedback.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _status.Foreground = (Brush)Application.Current.Resources["MutedBrush"];
        _retry.Style = (Style)Application.Current.Resources["SecondaryButtonStyle"];
        _retry.Content = AppStrings.Text("SettingAutoApplyRetry");
        _retry.Padding = new Thickness(10, 3, 10, 3);
        Grid.SetColumn(_retry, 1);
        _feedback.Children.Add(_status);
        _feedback.Children.Add(_retry);
        group.Children.Add(_feedback);
        AutomationProperties.SetAutomationId(_status, group.Name + "ApplyStatus");
        AutomationProperties.SetAutomationId(_retry, group.Name + "ApplyRetry");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _delay.Tick += (_, _) =>
        {
            _delay.Stop();
            var inputs = _scheduledInputs;
            _scheduledInputs = [];
            Commit(_scheduledContext, inputs, _scheduledUserEdit);
        };
        _dismiss.Tick += (_, _) => { _dismiss.Stop(); _status.Text = string.Empty; _feedback.Visibility = Visibility.Collapsed; };
        _retry.Click += (_, _) =>
        {
            if (_retryApply is { } apply && Equals(_retryContext, _getContext()))
                Submit(_retryContext, apply);
        };
        group.Loaded += (_, _) => QueueRefreshHooks();
        group.Unloaded += (_, _) =>
        {
            if (_scheduledUserEdit && _scheduledInputs.Length > 0)
                Commit(_scheduledContext, _scheduledInputs, userEdit: true);
            UnhookPointerRoot();
            _delay.Stop();
            _dismiss.Stop();
            _scheduleRevision++;
            _pointerDown = false;
            _scheduledContext = null;
            _scheduledInputs = [];
            _retryContext = null;
            _retryApply = null;
            _submittedValues = null;
            foreach (var unhook in _unhook.Values) unhook();
            _unhook.Clear();
            _hooked.Clear();
        };
        group.DataContextChanged += (_, _) => { Reset(); QueueRefreshHooks(); };
        group.GotFocus += (_, _) =>
        {
            UnhookPointerRoot();
            if (group.XamlRoot is { } root &&
                FindInput(FocusManager.GetFocusedElement(root) as DependencyObject) is NumberBox)
            {
                _pointerRoot = root.Content as UIElement;
                _pointerRoot?.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PointerPressedOutsideInput), true);
            }
        };
        group.LostFocus += (_, e) =>
        {
            if (FindInput(e.OriginalSource as DependencyObject) is NumberBox && !ContainsFocus())
            {
                UnhookPointerRoot();
                Schedule(TimeSpan.Zero, userEdit: true);
            }
        };
        group.PreviewKeyDown += (_, e) =>
        {
            // Commit on key-up, before disabling a busy input can redirect Enter to another button.
            if (e.Key == VirtualKey.Enter && FindInput(e.OriginalSource as DependencyObject) is NumberBox)
                e.Handled = true;
        };
        group.AddHandler(UIElement.KeyUpEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Enter)
            {
                if (FindInput(e.OriginalSource as DependencyObject) is SegmentedControl) return;
                if (FindInput(e.OriginalSource as DependencyObject) is NumberBox) e.Handled = true;
                Schedule(TimeSpan.Zero, userEdit: true);
            }
            else if (e.Key is VirtualKey.Space or VirtualKey.Left or VirtualKey.Right or
                VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End or VirtualKey.PageUp or VirtualKey.PageDown)
            {
                if (FindInput(e.OriginalSource as DependencyObject) is Slider or ToggleSwitch or ComboBox or CheckBox)
                    Schedule(TimeSpan.FromMilliseconds(300), userEdit: true);
                else if (FindInput(e.OriginalSource as DependencyObject) is NumberBox &&
                    e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown)
                    Schedule(TimeSpan.FromMilliseconds(300), userEdit: true);
            }
        }), true);
        if (group.IsLoaded) Hook(group);
    }

    private void Reset()
    {
        UnhookPointerRoot();
        _revision++;
        _scheduleRevision++;
        _delay.Stop();
        _dismiss.Stop();
        _pointerDown = false;
        _applying = false;
        _status.Text = string.Empty;
        _feedback.Visibility = Visibility.Collapsed;
        _scheduledContext = null;
        _scheduledInputs = [];
        _retryContext = null;
        _retryApply = null;
        _submittedValues = null;
        _retry.Visibility = Visibility.Collapsed;
    }

    private void UnhookPointerRoot()
    {
        _pointerRoot?.RemoveHandler(UIElement.PointerPressedEvent, new PointerEventHandler(PointerPressedOutsideInput));
        _pointerRoot = null;
    }

    private void PointerPressedOutsideInput(object sender, PointerRoutedEventArgs e)
    {
        var input = FindInput(e.OriginalSource as DependencyObject);
        // Moving between a group's X/Y fields is still the same edit.
        if (input is not null && _hooked.Contains(input)) return;
        Schedule(TimeSpan.Zero, userEdit: true);
    }

    private void QueueRefreshHooks()
    {
        if (_refreshQueued) return;
        _refreshQueued = _group.DispatcherQueue.TryEnqueue(() =>
        {
            _refreshQueued = false;
            if (!_group.IsLoaded) return;
            var live = new HashSet<DependencyObject>();
            Hook(_group, live);
            foreach (var element in _hooked.Where(element => !live.Contains(element)).ToArray())
                Unhook(element);
        });
    }

    private void Unhook(DependencyObject element)
    {
        _hooked.Remove(element);
        if (_unhook.Remove(element, out var unhook)) unhook();
        if (_submittedValues?.Any(value => ReferenceEquals(value.Input, element)) == true)
            _submittedValues = null;
    }

    private void UnhookTree(DependencyObject element)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            UnhookTree(VisualTreeHelper.GetChild(element, i));
        Unhook(element);
    }

    private void Hook(DependencyObject element, HashSet<DependencyObject>? live = null)
    {
        if (ReferenceEquals(element, _feedback)) return;
        live?.Add(element);
        if (_hooked.Add(element))
        {
            if (element is FrameworkElement framework)
            {
                RoutedEventHandler unloaded = (_, _) => QueueRefreshHooks();
                framework.Unloaded += unloaded;
                _unhook[element] = () => framework.Unloaded -= unloaded;
            }
            switch (element)
            {
                case EqualizerCurveEditor editor:
                    EventHandler rebuilt = (_, _) => QueueRefreshHooks();
                    editor.ControlsRebuilt += rebuilt;
                    _unhook[element] += () => editor.ControlsRebuilt -= rebuilt;
                    break;
                case ToggleSwitch toggle:
                    RoutedEventHandler toggled = (_, _) => Schedule(TimeSpan.Zero);
                    PointerEventHandler toggledByPointer = (_, _) => Schedule(TimeSpan.Zero, userEdit: true);
                    toggle.Toggled += toggled;
                    toggle.AddHandler(UIElement.PointerReleasedEvent, toggledByPointer, true);
                    _unhook[element] += () => { toggle.Toggled -= toggled; toggle.RemoveHandler(UIElement.PointerReleasedEvent, toggledByPointer); };
                    return;
                case CheckBox check:
                    RoutedEventHandler checkedChanged = (_, _) => { if (check.IsLoaded) Schedule(TimeSpan.Zero); };
                    RoutedEventHandler checkedByUser = (_, _) => Schedule(TimeSpan.Zero, userEdit: true);
                    check.Checked += checkedChanged;
                    check.Unchecked += checkedChanged;
                    check.Click += checkedByUser;
                    _unhook[element] += () =>
                    {
                        check.Checked -= checkedChanged;
                        check.Unchecked -= checkedChanged;
                        check.Click -= checkedByUser;
                    };
                    return;
                case SegmentedControl segments:
                    EventHandler selected = (_, _) => Schedule(TimeSpan.Zero, userEdit: true);
                    segments.SelectionCommitted += selected;
                    _unhook[element] += () => segments.SelectionCommitted -= selected;
                    return;
                case ComboBox combo:
                    EventHandler<object> closed = (_, _) => Schedule(TimeSpan.Zero, userEdit: true);
                    // Replacing ItemsSource re-selects an item without user intent;
                    // only real input may start an apply.
                    KeyEventHandler keyed = (_, args) =>
                    {
                        if (!combo.IsDropDownOpen &&
                            args.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.Home or VirtualKey.End)
                            Schedule(TimeSpan.Zero, userEdit: true);
                    };
                    PointerEventHandler wheeled = (_, _) =>
                    {
                        if (!combo.IsDropDownOpen) Schedule(TimeSpan.Zero, userEdit: true);
                    };
                    combo.DropDownClosed += closed;
                    combo.KeyUp += keyed;
                    combo.AddHandler(UIElement.PointerWheelChangedEvent, wheeled, true);
                    _unhook[element] += () =>
                    {
                        combo.DropDownClosed -= closed;
                        combo.KeyUp -= keyed;
                        combo.RemoveHandler(UIElement.PointerWheelChangedEvent, wheeled);
                    };
                    return;
                case Slider slider:
                    PointerEventHandler pressed = (_, _) => { _pointerDown = true; _delay.Stop(); };
                    PointerEventHandler released = (_, _) =>
                    {
                        if (!_pointerDown) return;
                        _pointerDown = false;
                        Schedule(TimeSpan.Zero, userEdit: true);
                    };
                    Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventHandler changed = (_, _) =>
                    {
                        if (!_pointerDown) Schedule(TimeSpan.FromMilliseconds(300));
                    };
                    slider.AddHandler(UIElement.PointerPressedEvent, pressed, true);
                    slider.AddHandler(UIElement.PointerReleasedEvent, released, true);
                    slider.AddHandler(UIElement.PointerCaptureLostEvent, released, true);
                    slider.ValueChanged += changed;
                    _unhook[element] += () =>
                    {
                        slider.RemoveHandler(UIElement.PointerPressedEvent, pressed);
                        slider.RemoveHandler(UIElement.PointerReleasedEvent, released);
                        slider.RemoveHandler(UIElement.PointerCaptureLostEvent, released);
                        slider.ValueChanged -= changed;
                    };
                    return;
                case NumberBox number:
                    number.ApplyTemplate();
                    foreach (var button in NumberSpinButtons(number))
                    {
                        RoutedEventHandler spun = (_, _) => Schedule(TimeSpan.FromMilliseconds(300), userEdit: true);
                        button.Click += spun;
                        _unhook[element] += () => button.Click -= spun;
                    }
                    return;
                case ItemsRepeater repeater:
                    global::Windows.Foundation.TypedEventHandler<ItemsRepeater, ItemsRepeaterElementPreparedEventArgs> prepared =
                        (_, args) => { if (_group.IsLoaded) Hook(args.Element); };
                    global::Windows.Foundation.TypedEventHandler<ItemsRepeater, ItemsRepeaterElementClearingEventArgs> clearing =
                        (_, args) => UnhookTree(args.Element);
                    repeater.ElementPrepared += prepared;
                    repeater.ElementClearing += clearing;
                    _unhook[element] += () =>
                    {
                        repeater.ElementPrepared -= prepared;
                        repeater.ElementClearing -= clearing;
                    };
                    break;
                case ItemsControl items:
                    // Keyboard rows and Snap Tap pairs can appear after the group was loaded.
                    var rowsChanged = true;
                    global::Windows.Foundation.Collections.VectorChangedEventHandler<object> collectionChanged =
                        (_, _) => rowsChanged = true;
                    EventHandler<object> layout = (_, _) =>
                    {
                        if (!rowsChanged) return;
                        rowsChanged = false;
                        QueueRefreshHooks();
                    };
                    items.Items.VectorChanged += collectionChanged;
                    items.LayoutUpdated += layout;
                    _unhook[element] += () =>
                    {
                        items.Items.VectorChanged -= collectionChanged;
                        items.LayoutUpdated -= layout;
                    };
                    break;
            }
        }
        // Inputs own their templates; only collection containers contribute new inputs.
        if (element is ToggleSwitch or CheckBox or ComboBox or SegmentedControl or Slider or NumberBox) return;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            // A repeater can keep recycled elements in its visual tree after ElementClearing.
            if (element is ItemsRepeater owner && child is UIElement item && owner.GetElementIndex(item) < 0) continue;
            Hook(child, live);
        }
    }

    private bool ContainsFocus()
    {
        if (_group.XamlRoot is null) return false;
        for (var element = FocusManager.GetFocusedElement(_group.XamlRoot) as DependencyObject;
             element is not null; element = VisualTreeHelper.GetParent(element))
            if (ReferenceEquals(element, _group)) return true;
        return false;
    }

    // Readback must not replace a queued/retryable draft or a NumberBox's uncommitted text.
    internal static bool HasPendingEdits(DependencyObject element)
    {
        if (element is FrameworkElement group && Editors.TryGetValue(group, out var apply) &&
            (apply._applying || apply._submittedValues is not null || apply._scheduledInputs.Length > 0 ||
             apply._retryApply is not null || apply._pointerDown)) return true;
        if (element is ComboBox { IsDropDownOpen: true }) return true;
        if (element is TextBox text && FindInput(text) is NumberBox number &&
            !(double.TryParse(text.Text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture,
                out var value) && value == number.Value || string.IsNullOrWhiteSpace(text.Text) && double.IsNaN(number.Value))) return true;
        if (element is Control { FocusState: not FocusState.Unfocused }) return true;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (HasPendingEdits(VisualTreeHelper.GetChild(element, i))) return true;
        return false;
    }

    internal static bool CanRefreshValues(FrameworkElement editor)
    {
        if (!editor.IsLoaded || editor.XamlRoot is not { } root || !IsVisible(editor)) return false;
        for (DependencyObject? current = editor; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is FrameworkElement group && Editors.TryGetValue(group, out var apply) &&
                (apply._applying || apply._submittedValues is not null || apply._scheduledInputs.Length > 0 ||
                 apply._retryApply is not null)) return false;
        if (FocusManager.GetFocusedElement(root) is not TextBox text || FindInput(text) is not NumberBox number)
            return true;
        return double.TryParse(text.Text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture,
            out var value) && value == number.Value;
    }

    private static bool IsVisible(DependencyObject element)
    {
        for (DependencyObject? current = element; current is not null; current = VisualTreeHelper.GetParent(current))
            if (current is UIElement { Visibility: Visibility.Collapsed }) return false;
        return true;
    }

    private static DependencyObject? FindInput(DependencyObject? element)
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is Slider or NumberBox or ComboBox or SegmentedControl or ToggleSwitch or CheckBox) return element;
        return null;
    }

    private static IEnumerable<RepeatButton> NumberSpinButtons(DependencyObject element)
    {
        if (element is RepeatButton button)
        {
            yield return button;
            yield break;
        }
        if (element is Popup { Child: { } child })
        {
            foreach (var spin in NumberSpinButtons(child)) yield return spin;
            yield break;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var spin in NumberSpinButtons(VisualTreeHelper.GetChild(element, i))) yield return spin;
    }

    private void Schedule(TimeSpan delay, bool userEdit = false)
    {
        if (!_group.IsLoaded || !IsVisible(_group) || (_applying && !userEdit) || _pointerDown) return;
        if (userEdit)
        {
            _retryContext = null;
            _retryApply = null;
            _retry.Visibility = Visibility.Collapsed;
        }
        _scheduledContext = _getContext();
        _scheduledUserEdit = userEdit;
        var inputs = _hooked.Where(input => input is FrameworkElement { IsLoaded: true } && IsVisible(input)).ToArray();
        var scheduleRevision = ++_scheduleRevision;
        _delay.Stop();
        _scheduledInputs = inputs;
        if (delay == TimeSpan.Zero)
        {
            var context = _scheduledContext;
            _group.DispatcherQueue.TryEnqueue(() =>
            {
                if (scheduleRevision != _scheduleRevision) return;
                _scheduledInputs = [];
                Commit(context, inputs, userEdit);
            });
        }
        else
        {
            _delay.Interval = delay;
            _delay.Start();
        }
    }

    private void Commit(object? context, DependencyObject[] inputs, bool userEdit = false)
    {
        // Inputs were loaded and visible at the edit boundary; leaving the page must not discard that edit.
        if ((_applying && !userEdit) || context is null || !Equals(context, _getContext())) return;
        if (inputs.OfType<ComboBox>().Any(combo => combo.IsDropDownOpen)) return;
        foreach (var number in inputs.OfType<NumberBox>().Where(number => number.IsEnabled))
        {
            var text = NumberText(number) ?? number.Text;
            if (!double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out var value) ||
                !double.IsFinite(value) || value < number.Minimum || value > number.Maximum)
            {
                Show(AppStrings.Text("SettingAutoApplyInvalid"), retry: false);
                return;
            }
            // A click on non-focusable space does not make NumberBox commit its TextBox.
            if (userEdit) number.Value = value;
        }
        var values = CaptureValues(inputs);
        if (_submittedValues is not null && _submittedValues.SequenceEqual(values)) return;
        if (_prepareApply() is { } apply) Submit(context, apply, values);
    }

    private static string? NumberText(DependencyObject element)
    {
        if (element is TextBox text) return text.Text;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (NumberText(VisualTreeHelper.GetChild(element, i)) is { } value) return value;
        return null;
    }

    private (DependencyObject Input, object Value)[] CaptureValues(IEnumerable<DependencyObject>? inputs = null) =>
        (inputs ?? _hooked.Where(input => input is FrameworkElement { IsLoaded: true } && IsVisible(input)))
        .Select(input => (Input: input, Value: input switch
        {
            NumberBox number => (object)number.Value,
            Slider slider => slider.Value,
            ComboBox combo => combo.SelectedIndex,
            SegmentedControl segments => segments.SelectedIndex,
            ToggleSwitch toggle => toggle.IsOn,
            CheckBox check => check.IsChecked,
            _ => null,
        }))
        .Where(item => item.Value is not null)
        .Select(item => (item.Input, item.Value!)).ToArray();

    private void Submit(object? context, Func<Task<string?>> apply, (DependencyObject Input, object Value)[]? values = null)
    {
        var revision = ++_revision;
        var scheduleRevision = _scheduleRevision;
        _submittedValues = values ?? CaptureValues();
        Show(AppStrings.Text("SettingAutoApplyApplying"), retry: false);
        _queue.Enqueue(this, async () =>
        {
            if (revision != _revision) return;
            if (!Equals(context, _getContext()))
            {
                if (revision == _revision) Reset();
                return;
            }
            _applying = true;
            string? error;
            try { error = await apply(); }
            catch (OperationCanceledException) { error = AppStrings.Text("SettingAutoApplyCancelled"); }
            catch (Exception exception) { error = exception.Message; }
            finally { _applying = false; }
            if (revision != _revision) return;
            if (!Equals(context, _getContext())) { Reset(); return; }
            _submittedValues = null;
            // A newer draft can still be in its debounce window when this write completes.
            if (scheduleRevision != _scheduleRevision) return;
            // Committed writes still finish off-page; their UI feedback must not restart a timer there.
            if (!_group.IsLoaded) return;
            if (!string.IsNullOrEmpty(error) && FailureHandledByPanel?.Invoke() == true) { Reset(); return; }
            _retryContext = string.IsNullOrEmpty(error) ? null : context;
            _retryApply = string.IsNullOrEmpty(error) ? null : apply;
            Show(string.IsNullOrEmpty(error) ? AppStrings.Text("SettingAutoApplyApplied") : error,
                retry: !string.IsNullOrEmpty(error));
            if (string.IsNullOrEmpty(error)) _dismiss.Start();
        });
    }

    private void Show(string text, bool retry)
    {
        _dismiss.Stop();
        _status.Text = text;
        _feedback.Visibility = string.IsNullOrEmpty(text) && !retry ? Visibility.Collapsed : Visibility.Visible;
        _status.Foreground = (Brush)Application.Current.Resources[retry ? "DangerBrush" : "MutedBrush"];
        _retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
    }
}
