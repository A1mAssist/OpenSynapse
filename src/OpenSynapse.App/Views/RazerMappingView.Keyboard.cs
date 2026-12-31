using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenSynapse.App.Views;

public sealed partial class RazerMappingView
{
    private FrameworkElement? _triggerEditor;
    private FrameworkElement? _triggerDiagram;
    private INotifyPropertyChanged? _triggerModel;
    private Dictionary<byte, AnalogKeyKeyViewModel> _triggerKeys = [];
    private bool _editingTriggers;

    internal void AttachTriggers(FrameworkElement editor, FrameworkElement? diagram = null)
    {
        _triggerEditor = editor;
        _triggerDiagram = diagram;
        editor.DataContextChanged += (_, _) => BindTriggers();
        RegisterPropertyChangedCallback(VisibilityProperty, (_, _) =>
        {
            BindTriggers();
            if (Visibility != Visibility.Visible || !IsLoaded) return;
            Mapping?.StartVisualLoad();
            RequestLoadIfVisible();
        });
        BindTriggers();
    }

    private void BindTriggers()
    {
        if (_triggerEditor is null || _mapping is null) return;
        var model = _triggerEditor.DataContext as INotifyPropertyChanged;
        if (model is RazerHidDeviceViewModel device &&
            (device.Connection.Definition.Category != DeviceCategory.Keyboard || !ReferenceEquals(device.Mapping, _mapping)))
            model = null;
        if (!ReferenceEquals(model, _triggerModel))
        {
            UnbindTriggers();
            _triggerModel = model;
            if (model is not null) model.PropertyChanged += TriggerModelChanged;
        }
        IReadOnlyList<AnalogKeyRowViewModel> rows = model switch
        {
            RazerHidDeviceViewModel { AnalogKeyVisibility: Visibility.Visible } hid => hid.AnalogKeyRows,
            KeyboardAnalogViewModel keyboard => keyboard.Rows,
            _ => [],
        };
        UnbindTriggerKeys();
        if (Visibility == Visibility.Visible)
            foreach (var key in rows.SelectMany(row => row.Keys))
            {
                _triggerKeys.Add(key.KeyId, key);
                key.PropertyChanged += TriggerKeyChanged;
            }
        ShowKeyMode(_editingTriggers);
    }

    private void UnbindTriggerKeys()
    {
        foreach (var key in _triggerKeys.Values) key.PropertyChanged -= TriggerKeyChanged;
        _triggerKeys.Clear();
    }

    private void UnbindTriggers()
    {
        if (_triggerModel is not null) _triggerModel.PropertyChanged -= TriggerModelChanged;
        _triggerModel = null;
        UnbindTriggerKeys();
        TriggerMultiSelect.IsChecked = false;
        _editingTriggers = false;
        TriggerFallback.ItemsSource = null;
    }

    private void TriggerModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RazerHidDeviceViewModel.AnalogKeyRows) ||
            e.PropertyName == nameof(RazerHidDeviceViewModel.AnalogKeyVisibility) &&
            sender is RazerHidDeviceViewModel { AnalogKeyRows.Count: > 0 } device &&
            (_triggerKeys.Count > 0) != (device.AnalogKeyVisibility == Visibility.Visible && Visibility == Visibility.Visible))
            BindTriggers();
        else if (e.PropertyName is nameof(RazerHidDeviceViewModel.IsAnalogKeyBusy) or nameof(KeyboardAnalogViewModel.IsBusy))
        {
            UpdateKeyboardSelection();
        }
        else if (_editingTriggers && e.PropertyName is nameof(RazerHidDeviceViewModel.SelectedAnalogKeyCount)
            or nameof(RazerHidDeviceViewModel.SelectedAnalogJoystickKeyId) or nameof(RazerHidDeviceViewModel.AnalogJoystickVisibility)
            or nameof(KeyboardAnalogViewModel.SelectedCount))
            UpdateKeyboardSelection();
    }

    private void SwitchKeyMode(bool triggers)
    {
        if (triggers != _editingTriggers && Mapping is { } mapping)
        {
            if (triggers && mapping.SelectedRow is { } row)
            {
                TriggerMultiSelect.IsChecked = false;
                FocusTriggerKey(row.ButtonId);
            }
            else if (!triggers)
            {
                // A trigger batch is never a batch assignment.
                var selected = _triggerKeys.Values.Where(key => key.IsSelected).Take(2).ToArray();
                mapping.SelectedRow = selected.Length == 1
                    ? mapping.Rows.FirstOrDefault(row => row.ButtonId == selected[0].KeyId) : null;
            }
        }
        if (MappingBody.Visibility == Visibility.Collapsed) ExpandEditor();
        ShowKeyMode(triggers);
    }

    private void FocusTriggerKey(byte id)
    {
        if (_triggerModel is RazerHidDeviceViewModel hid)
        {
            hid.FocusAnalogJoystickKey(id);
            if (!_triggerKeys.TryGetValue(id, out var key) || !key.IsSelected || hid.SelectedAnalogKeyCount != 1)
                hid.SetAnalogKeySelection(true, id);
        }
        else if (_triggerModel is KeyboardAnalogViewModel keyboard)
        {
            foreach (var key in _triggerKeys.Values) key.IsSelected = key.KeyId == id;
            keyboard.SynchronizeSelection();
        }
    }

    private void ShowKeyMode(bool triggers)
    {
        var shared = _triggerKeys.Count > 0;
        var canMap = MappingAvailability == Visibility.Visible;
        _editingTriggers = shared && (triggers || !canMap);
        KeyModes.Visibility = shared && canMap ? Visibility.Visible : Visibility.Collapsed;
        TriggerOnlyTitle.Visibility = shared && !canMap ? Visibility.Visible : Visibility.Collapsed;
        CollapseButton.VerticalAlignment = shared ? VerticalAlignment.Top : VerticalAlignment.Bottom;
        MappingTitle.Visibility = MappingHint.Visibility = shared ? Visibility.Collapsed : Visibility.Visible;
        // Only the dual-mode editor puts mapping feedback and commands below the shared diagram.
        Grid.SetRow(MappingBar, shared ? 3 : 0);
        Grid.SetRow(MappingNotes, shared ? 4 : 1);
        Grid.SetColumnSpan(MappingBar, shared ? 2 : 1);
        MappingBar.Margin = shared ? new Thickness(0, 10, 0, 0) : default;
        KeyModes.SelectedIndex = _editingTriggers ? 1 : 0;
        MappingBar.Visibility = MappingNotes.Visibility = MappingLayers.Visibility = _editingTriggers ? Visibility.Collapsed : Visibility.Visible;
        UpdateTriggerPanel();
        UpdateKeyboardSelection();
    }

    private void UpdateTriggerPanel()
    {
        MappingDetails.Visibility = _editingTriggers ? Visibility.Collapsed : MappingBody.Visibility;
        if (_triggerEditor is null) return;
        var shared = _triggerKeys.Count > 0;
        _triggerEditor.Visibility = !shared || (_editingTriggers && MappingBody.Visibility == Visibility.Visible)
            ? Visibility.Visible : Visibility.Collapsed;
        var missing = _editingTriggers ? _triggerKeys.Values.Where(key => !_keyboardPathsByButton.ContainsKey(key.KeyId)).ToArray() : [];
        var useGrid = _triggerDiagram is not null && (!shared || missing.Length == _triggerKeys.Count);
        if (_triggerDiagram is { } diagram) diagram.Visibility = useGrid ? Visibility.Visible : Visibility.Collapsed;
        KeyboardSurface.Visibility = _editingTriggers && useGrid ? Visibility.Collapsed : Visibility.Visible;
        TriggerHint.Visibility = _editingTriggers && !useGrid ? Visibility.Visible : Visibility.Collapsed;
        var useList = missing.Length > 0 && !useGrid;
        MissingTriggerKeys.Visibility = useList ? Visibility.Visible : Visibility.Collapsed;
        TriggerFallback.ItemsSource = useList ? missing : null;
        foreach (var media in KeyboardCanvas.Children.OfType<Button>()) media.IsEnabled = !_editingTriggers;
        UpdateTriggerTooltips();
    }

    private void UpdateTriggerTooltips()
    {
        foreach (var key in _triggerKeys.Values) UpdateTriggerTooltip(key);
    }

    private void TriggerKeyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_editingTriggers && e.PropertyName == nameof(AnalogKeyKeyViewModel.AnalogKeyTooltipText) &&
            sender is AnalogKeyKeyViewModel key) UpdateTriggerTooltip(key);
    }

    private void UpdateTriggerTooltip(AnalogKeyKeyViewModel key)
    {
        if (!_keyboardPathsByButton.TryGetValue(key.KeyId, out var path) || path.Tag is not string name) return;
        AutomationProperties.SetAutomationId(path, _editingTriggers ? $"AnalogKey{key.KeyId}" : $"MappingKey{key.KeyId}");
        if (_editingTriggers) SetKeyTooltip(path, name, key.AnalogKeyTooltipText);
    }

    private static void SetKeyTooltip(FrameworkElement key, string name, string? action)
    {
        var tooltip = string.IsNullOrWhiteSpace(action) || action == name ? name : $"{name} · {action}";
        if (AutomationProperties.GetHelpText(key) == tooltip) return;
        AutomationProperties.SetHelpText(key, tooltip);
        ToolTipService.SetToolTip(key, tooltip);
    }

    private void TriggerFallbackClick(object sender, RoutedEventArgs e)
    {
        if (sender is Microsoft.UI.Xaml.Controls.Primitives.ToggleButton { DataContext: AnalogKeyKeyViewModel key } button)
        {
            SelectTriggerKey(key.KeyId);
            button.IsChecked = key.IsSelected;
        }
    }

    private void SelectTriggerKey(byte id, bool extend = false)
    {
        if (!_triggerKeys.TryGetValue(id, out var key) || _triggerModel is KeyboardAnalogViewModel { CanEdit: false }) return;
        if (!extend && TriggerMultiSelect.IsChecked != true)
        {
            FocusTriggerKey(id);
            return;
        }
        if (_triggerModel is RazerHidDeviceViewModel hid) hid.SelectAnalogJoystickKey(id);
        key.IsSelected = !key.IsSelected;
        if (_triggerModel is KeyboardAnalogViewModel keyboard) keyboard.SynchronizeSelection();
    }

    private void KeyboardKeyPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is Path { Tag: string name })
            e.Handled = SelectKeyboardKey(name, e.KeyModifiers.HasFlag(global::Windows.System.VirtualKeyModifiers.Control));
    }

    private bool SelectKeyboardKey(string name, bool extend = false)
    {
        if (Mapping is not { KeyboardLayout: { } layout } mapping ||
            !layout.ButtonIdsByKeyName.TryGetValue(name, out var id)) return false;
        if (_editingTriggers) SelectTriggerKey(id, extend);
        else if (mapping.Rows.FirstOrDefault(item => item.ButtonId == id) is { } row) mapping.SelectedRow = row;
        else return false;
        return true;
    }

    private bool UsesTriggerEditor(byte keyId) => _triggerKeys.ContainsKey(keyId) && _triggerModel switch
    {
        RazerHidDeviceViewModel hid => hid.CanAutoApplyAnalogKey(keyId),
        KeyboardAnalogViewModel keyboard => keyboard.HasActuation,
        _ => false,
    };

    private string TriggerLabel(AnalogKeyKeyViewModel key) =>
        key.Label is "Shift" or "Ctrl" or "Alt" && _keyboardPathsByButton.TryGetValue(key.KeyId, out var path)
            ? (string)path.Tag : key.Label;

    private void UpdateKeyboardSelection()
    {
        var mapping = Mapping;
        // Per-key actuation writes layer 0 only. Keep the layer editor for HyperShift and partial reads.
        InlineActuation.Visibility = mapping?.SelectedRow is { ActuationVisibility: Visibility.Visible } row &&
            (mapping.LayerIndex != 0 || !UsesTriggerEditor(row.ButtonId)) ? Visibility.Visible : Visibility.Collapsed;
        if (_editingTriggers)
        {
            var keys = _triggerKeys.Values.Where(key => key.IsSelected).ToArray();
            TriggerSelection.Text = keys.Length switch
            {
                0 => AppStrings.Text("AnalogKeyNoneSelected"),
                <= 5 => string.Join("  ·  ", keys.Select(TriggerLabel)),
                _ => AppStrings.FormatText("AnalogKeySelectedCount", keys.Length),
            };
            TriggerFallback.IsEnabled = _triggerModel is not KeyboardAnalogViewModel { CanEdit: false };
        }
        if (mapping?.KeyboardLayout is not { } layout) return;

        var accent = Application.Current.Resources["AccentBrush"] as Brush ??
            new SolidColorBrush(Color.FromArgb(255, 0x44, 0xD6, 0x2C));
        var accentColor = accent is SolidColorBrush solid
            ? solid.Color
            : Color.FromArgb(255, 0x44, 0xD6, 0x2C);
        var selected = mapping.SelectedRow?.ButtonId;
        var joystick = _editingTriggers && _triggerModel is RazerHidDeviceViewModel { AnalogJoystickVisibility: Visibility.Visible } hid
            ? hid.SelectedAnalogJoystickKeyId : null;
        var assignments = _editingTriggers ? null : mapping.Rows.ToDictionary(item => item.ButtonId);
        var mappedColor = mapping.LayerIndex == 0 ? accentColor : Color.FromArgb(255, 253, 134, 17);
        var mappedFill = new SolidColorBrush(Color.FromArgb(96, mappedColor.R, mappedColor.G, mappedColor.B));
        var mappedStroke = new SolidColorBrush(mappedColor);
        var neutral = Application.Current.Resources["LineStrongBrush"] as Brush;
        var selectedFill = new SolidColorBrush(Color.FromArgb(72, accentColor.R, accentColor.G, accentColor.B));
        var emptyFill = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
        foreach (var (keyName, (element, opacity)) in _keyboardKeyPaths)
        {
            var hasButton = layout.ButtonIdsByKeyName.TryGetValue(keyName, out var mapped);
            var key = hasButton && _editingTriggers ? _triggerKeys.GetValueOrDefault(mapped) : null;
            var assignment = hasButton ? assignments?.GetValueOrDefault(mapped) : null;
            var custom = assignment?.IsMapped == true;
            if (!_editingTriggers) SetKeyTooltip(element, keyName, assignment?.KeyActionText);
            var isSelected = _editingTriggers ? key?.IsSelected == true : hasButton && selected == mapped;
            var isJoystick = hasButton && joystick == mapped;
            element.Opacity = custom || isSelected || isJoystick ? 1 : opacity;
            element.IsHitTestVisible = !_editingTriggers || key is not null;
            element.Fill = custom ? mappedFill : isSelected ? selectedFill : emptyFill;
            element.Stroke = isSelected || isJoystick ? accent : custom ? mappedStroke : neutral;
            element.StrokeThickness = isJoystick ? 2.8 : isSelected ? 2 : custom ? 1.2 : 0.6;
        }
        foreach (var media in KeyboardCanvas.Children.OfType<Button>())
        {
            if (media.Tag is not byte id) continue;
            var assignment = assignments?.GetValueOrDefault(id);
            SetKeyTooltip(media, AutomationProperties.GetName(media), assignment?.KeyActionText);
            media.Background = !_editingTriggers && selected == id ? selectedFill :
                assignment?.IsMapped == true ? mappedFill : emptyFill;
        }
    }

#if DEBUG
    internal void VerifyTriggerOnlyDiagram()
    {
        if (!IsLoaded || Visibility != Visibility.Visible || KeyModes.Visibility != Visibility.Collapsed ||
            !_editingTriggers || _triggerDiagram is not null || _triggerEditor?.Visibility != Visibility.Visible ||
            !_keyboardPathsByButton.ContainsKey(18) || !SelectKeyboardKey("W") || !_triggerKeys[18].IsSelected)
            throw new InvalidOperationException("The trigger-only editor did not use the shared SVG or select W.");
    }

    internal void VerifyRapidTriggerPreview()
    {
        var key = _triggerKeys[18];
        var path = _keyboardPathsByButton[18];
        var before = AutomationProperties.GetHelpText(path);
        var enabled = key.RapidTriggerEnabled;
        void Toggle(bool value)
        {
            if (_triggerModel is KeyboardAnalogViewModel manual) manual.RapidTriggerEnabled = value;
            else ((RazerHidDeviceViewModel)_triggerModel!).AnalogKeyRapidTriggerEnabled = value;
        }
        Toggle(!enabled);
        var preview = AutomationProperties.GetHelpText(path);
        if (preview == before || preview != ToolTipService.GetToolTip(path) as string ||
            !preview.Contains(key.AnalogKeyTooltipText) || key.RapidTriggerEnabled != enabled)
            throw new InvalidOperationException("RT preview was stale or replaced the confirmed key.");
        Toggle(enabled);
        if (before != AutomationProperties.GetHelpText(path))
            throw new InvalidOperationException("RT preview did not revert with the draft.");
    }

    internal void VerifySharedKeys()
    {
        static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }
        Require(Visibility == Visibility.Visible && KeyModes.Visibility == Visibility.Visible &&
            _triggerEditor?.Visibility == Visibility.Collapsed && _keyboardKeyPaths.ContainsKey("W"), "Missing unified map.");
        var mapping = Mapping!;
        var w = mapping.Rows.Single(row => row.ButtonId == 18);
        SelectKeyboardKey("W");
        Require(mapping.SelectedRow == w && w.ActuationVisibility == Visibility.Visible, "Missing mapping actuation.");
        // The manual preview has no loaded onboard profile; its independent mapping actuation must survive.
        Require(InlineActuation.Visibility == (_triggerModel is KeyboardAnalogViewModel ? Visibility.Visible : Visibility.Collapsed),
            "Incorrect fallback for a partial analog read.");
        var layer = mapping.LayerIndex;
        w.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
        var draft = w.GroupIndex;
        global::Windows.Foundation.Rect DiagramBounds()
        {
            UpdateLayout();
            return KeyboardSurface.TransformToVisual(this).TransformBounds(new(0, 0, KeyboardSurface.ActualWidth, KeyboardSurface.ActualHeight));
        }
        var bounds = DiagramBounds();
        var layerHeight = MappingLayers.ActualHeight;
        var actions = MappingActions.TransformToVisual(this).TransformPoint(new(0, 0));
        Require(bounds.Width > 0 && actions.Y >= bounds.Bottom - 1 &&
            Math.Abs(actions.X + MappingActions.ActualWidth - ActualWidth) < 1, "Mapping actions must follow the diagram on the right.");
        Require(KeyModes.NavigateTo(global::Windows.System.VirtualKey.End) && KeyModes.SelectedIndex == 1,
            "Trigger mode selector did not follow the editor.");
        var after = DiagramBounds();
        Require(MappingBar.Visibility == Visibility.Collapsed && after == bounds,
            $"Switching editors moved the keyboard: {bounds} -> {after}, layers={layerHeight}, trigger={TriggerHint.ActualHeight}.");
        Require(_triggerEditor?.Visibility == Visibility.Visible && _triggerDiagram?.Visibility != Visibility.Visible &&
            MappingDetails.Visibility == Visibility.Collapsed && _triggerKeys[18].IsSelected, "Trigger target did not follow W.");
        SelectKeyboardKey("A");
        Require(_triggerKeys[31].IsSelected && !_triggerKeys[18].IsSelected, "Single selection kept the previous key.");
        if (_triggerModel is RazerHidDeviceViewModel hid)
            Require(hid.SelectedAnalogJoystickKeyId == 31 && hid.PrepareAnalogKeySelectionAutoApply(default) is null, "Unexpected apply target.");
        SelectKeyboardKey("W", extend: true);
        Require(KeyModes.NavigateTo(global::Windows.System.VirtualKey.Home) && KeyModes.SelectedIndex == 0,
            "Mapping mode selector did not follow the editor.");
        Require(mapping.SelectedRow is null && mapping.LayerIndex == layer && w.GroupIndex == draft, "Batch selection changed the mapping draft.");
        SwitchKeyMode(true);
        Require(_triggerKeys.Values.Count(key => key.IsSelected) == 2, "Lost the trigger batch.");
        if (mapping.Rows.FirstOrDefault(row => row.ButtonId == 200) is { } media)
        {
            SwitchKeyMode(false);
            mapping.SelectedRow = media;
            SwitchKeyMode(true);
            Require(!_triggerKeys.Values.Any(key => key.IsSelected) &&
                _triggerModel is not RazerHidDeviceViewModel { SelectedAnalogJoystickKeyId: not null }, "Media key kept an old trigger target.");
        }
        SelectKeyboardKey("W");
        if (_triggerModel is KeyboardAnalogViewModel manual) manual.ActuationMillimeters = 1.3;
        SwitchKeyMode(false);
        Require(mapping.SelectedRow == w && MappingDetails.Visibility == Visibility.Visible, "Single trigger did not follow back to mapping.");
        SwitchKeyMode(true);
        Require(_triggerModel is not KeyboardAnalogViewModel keyboard || keyboard.ActuationMillimeters == 1.3, "Lost the manual draft.");
    }
#endif
}
