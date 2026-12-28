using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Macros;
using System.Runtime.InteropServices;
using Windows.Graphics;
using Windows.UI;

namespace OpenSynapse.App;

/// <summary>
/// Hosts the macro editor in its own window, so the on-screen keyboard can be
/// drawn at full size instead of squeezed into a flyout on the macro page.
/// </summary>
public sealed partial class MacroEditorWindow : Window
{
    private const int ShowWindowRestore = 9;

    // The board is drawn in quarter-key units, so one standard key is four
    // columns wide and one row tall.
    private const double MacroKeyUnitWidth = 10.6;
    private const double MacroKeyUnitHeight = 30;
    private const double MacroKeyGap = 3;

    private readonly MainViewModel _viewModel;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly double _scale;
    private MousePathEditorWindow? _mousePathEditorWindow;
    private bool _allowClose;
    private bool _closeSaveInProgress;
    private Task<bool>? _draftResolutionTask;

    public MacroEditorWindow(MainViewModel viewModel, double scale)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _viewModel.Macros.ResolveMacroDraftChangesAsync = ResolveDraftChangesAsync;
        _scale = scale;
        RootLayout.DataContext = viewModel;
        if (!WindowAppearance.Apply(this))
        {
            RootLayout.Background = (Brush)Application.Current.Resources["CanvasBrush"];
        }
        RefreshTheme();

        var appIconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "OpenSynapse.ico");
        if (File.Exists(appIconPath))
        {
            AppWindow.SetIcon(appIconPath);
        }

        AppWindow.Closing += OnMacroEditorClosing;
        Closed += (_, _) =>
        {
            _viewModel.Macros.ResolveMacroDraftChangesAsync = null;
            _viewModel.Macros.DiscardMacroDrafts();
            _mousePathEditorWindow?.Close();
            _mousePathEditorWindow = null;
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        // The owner can sit on a virtual display whose work area is larger than
        // the screen the user is looking at, so the editor is sized against the
        // primary display instead.
        var workArea = DisplayArea.Primary.WorkArea;
        ConfigurePresenter(scale, workArea);
        PositionOnOwnerDisplay(workArea, scale);
        BuildMacroKeyboard();
        BuildMacroExtendedFunctionKeys();
        BuildMacroMediaKeys();
        InitializeMacroMouse();
        RefreshLocalization();
    }

    internal void RefreshTheme()
    {
        RootLayout.RequestedTheme = AppThemeService.IsLightTheme
            ? ElementTheme.Light
            : ElementTheme.Dark;
        ApplyTitleBarColors();
        WindowAppearance.Refresh(this);
        _mousePathEditorWindow?.RefreshTheme();
    }

    internal nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    internal bool OwnsWindow(nint handle) =>
        handle != 0 &&
        (handle == Handle || (_mousePathEditorWindow is not null && handle == _mousePathEditorWindow.Handle));

    internal void BringToFront()
    {
        var windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (IsIconic(windowHandle))
        {
            ShowWindow(windowHandle, ShowWindowRestore);
        }

        Activate();
        SetForegroundWindow(windowHandle);
    }

    /// <summary>
    /// A recording, a capture or a held macro outlives the window unless it is
    /// stopped, so the window stops all of them when it closes. The take is
    /// discarded rather than committed: closing without pressing save must not
    /// write it.
    /// </summary>
    internal void CancelPendingCapture()
    {
        if (_viewModel.Macros.IsMacroHolding)
        {
            // Closing the editor must not leave the held key down.
            _viewModel.Macros.StopMacroPlayback();
        }

        _viewModel.Macros.CancelMacroStepCapture();
        _viewModel.Macros.CancelMacroPlaybackShortcutCapture();
        _viewModel.Macros.CancelMacroPlaybackCountdown();
        _viewModel.Macros.DiscardMacroRecording();
    }

    private void ConfigurePresenter(double scale, RectInt32 workArea)
    {
        if (AppWindow.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        // The left inspector and the action list share the width, so about 1080
        // logical pixels keeps both usable. Cap both dimensions so the status bar
        // and keyboard stay reachable on small displays.
        presenter.PreferredMinimumWidth = Math.Min(
            (int)Math.Round(1080 * scale),
            Math.Max(1, workArea.Width));
        presenter.PreferredMinimumHeight = Math.Min(
            (int)Math.Round(680 * scale),
            Math.Max(1, workArea.Height));
    }

    private void ApplyTitleBarColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var titleBar = AppWindow.TitleBar;
        var background = AppThemeService.GetSurfaceColor();
        var foreground = AppThemeService.GetDataColor();
        titleBar.BackgroundColor = background;
        titleBar.ForegroundColor = foreground;
        titleBar.InactiveBackgroundColor = background;
        titleBar.InactiveForegroundColor = foreground;
        titleBar.ButtonBackgroundColor = background;
        titleBar.ButtonForegroundColor = foreground;
        titleBar.ButtonHoverBackgroundColor = AppThemeService.GetHoverColor();
        titleBar.ButtonHoverForegroundColor = foreground;
        titleBar.ButtonPressedBackgroundColor = AppThemeService.GetPressedColor();
        titleBar.ButtonPressedForegroundColor = foreground;
    }

    private void PositionOnOwnerDisplay(RectInt32 workArea, double scale)
    {
        // The editor shows the property inspector, the action list and the whole
        // keyboard at once. It opens at a size that fits all of them without
        // covering the whole display, and the columns shrink together when the
        // user resizes it narrower. The work area is in physical pixels, so the
        // requested logical size is clamped against the logical work area.
        var logicalWorkAreaWidth = workArea.Width / scale;
        var logicalWorkAreaHeight = workArea.Height / scale;
        var width = (int)Math.Round(Math.Min(1180, logicalWorkAreaWidth) * scale);
        // The left column stacks two setting cards above the step inspector, so
        // the editor wants the full work area height instead of a 960 cap.
        var height = (int)Math.Round(Math.Min(1080, logicalWorkAreaHeight) * scale);
        AppWindow.MoveAndResize(new RectInt32(
            workArea.X + Math.Max(0, (workArea.Width - width) / 2),
            workArea.Y + Math.Max(0, (workArea.Height - height) / 2),
            width,
            height));
    }

    /// <summary>
    /// Draws the whole board as one grid, so the function row, the typing
    /// area, the navigation cluster and the number pad line up the way they
    /// sit on the desk.
    /// </summary>
    private void BuildMacroKeyboard()
    {
        var picker = _viewModel.Macros.KeyPicker;
        var grid = new Grid();
        for (var column = 0; column < picker.Columns; column++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(MacroKeyUnitWidth),
            });
        }

        for (var row = 0; row < picker.Rows; row++)
        {
            grid.RowDefinitions.Add(new RowDefinition
            {
                Height = new GridLength(MacroKeyUnitHeight),
            });
        }

        foreach (var slot in picker.Slots)
        {
            var button = CreateMacroKeyButton(slot.Key);
            Grid.SetColumn(button, slot.Column);
            Grid.SetRow(button, slot.Row);
            Grid.SetColumnSpan(button, slot.ColumnSpan);
            Grid.SetRowSpan(button, slot.RowSpan);
            grid.Children.Add(button);
        }

        MacroKeyboardHost.Children.Clear();
        MacroKeyboardHost.Children.Add(grid);
        MacroKeyboardScroll.SizeChanged += (_, _) =>
            MacroKeyboardScroll.DispatcherQueue.TryEnqueue(ResizeMacroKeyboard);
        RootLayout.Loaded += (_, _) => ResizeMacroKeyboard();
    }

    /// <summary>
    /// The board is drawn in quarter-key units, so it is scaled to the width
    /// the window actually has. Without this the number pad falls off the
    /// right edge on a narrow window.
    /// </summary>
    private void ResizeMacroKeyboard()
    {
        if (MacroKeyboardHost.Children.Count == 0)
        {
            return;
        }

        // Leave room for the ScrollViewer's own padding and the key margin on the right.
        var available = Math.Max(0, MacroKeyboardScroll.ActualWidth - 24);
        if (available <= 0)
        {
            return;
        }

        var picker = _viewModel.Macros.KeyPicker;
        var boardWidth = picker.Columns * MacroKeyUnitWidth;
        // The board is capped so the editor chrome above it keeps its room; a
        // taller keyboard would push the property column into a scrollbar.
        var scale = Math.Clamp(available / boardWidth, 0.6, 0.92);
        var unit = MacroKeyUnitWidth * scale;
        var row = MacroKeyUnitHeight * scale;

        var grid = (Grid)MacroKeyboardHost.Children[0];
        grid.Width = boardWidth * scale;
        for (var column = 0; column < grid.ColumnDefinitions.Count; column++)
        {
            grid.ColumnDefinitions[column].Width = new GridLength(unit);
        }

        for (var index = 0; index < grid.RowDefinitions.Count; index++)
        {
            grid.RowDefinitions[index].Height = new GridLength(row);
        }

        foreach (var child in grid.Children)
        {
            if (child is Button button)
            {
                button.FontSize = Math.Round(12 * scale, 1);
            }
        }
    }

    private void BuildMacroExtendedFunctionKeys()
    {
        foreach (var key in MacroKeyCatalog.ExtendedFunctionKeys)
        {
            var column = MacroExtendedFunctionKeyHost.ColumnDefinitions.Count;
            MacroExtendedFunctionKeyHost.ColumnDefinitions.Add(new ColumnDefinition());
            var button = CreateMacroKeyButton(new MacroKeyOptionViewModel(key));
            AutomationProperties.SetAutomationId(button, "MacroPicker" + key.Label);
            Grid.SetColumn(button, column);
            MacroExtendedFunctionKeyHost.Children.Add(button);
        }
    }

    private static readonly SolidColorBrush MouseWheelFill = new(Color.FromArgb(0xFF, 0x24, 0x24, 0x24));
    private static readonly SolidColorBrush MouseWheelHoverFill = new(Color.FromArgb(0xFF, 0x32, 0x45, 0x2F));
    private static readonly SolidColorBrush MouseWheelStroke = new(Color.FromArgb(0xFF, 0x5C, 0x5C, 0x5C));
    private static readonly SolidColorBrush MouseWheelHoverStroke = new(Color.FromArgb(0xFF, 0x44, 0xD6, 0x2C));

    /// <summary>
    /// Binds the drawn mouse to the picker. The art is static, so each region
    /// carries its option index in XAML; swapping that for the option here lets
    /// the shared click handler and the hover caption work off the real data.
    /// </summary>
    private void BuildMacroMediaKeys()
    {
        MacroMediaKeyHost.Children.Clear();
        foreach (var option in _viewModel.Macros.KeyPicker.MediaKeys)
        {
            var button = new Button
            {
                Content = option.Label,
                Tag = option,
                Style = (Style)Application.Current.Resources["SecondaryButtonStyle"],
                Height = 30,
                MinWidth = 54,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 12,
            };
            AutomationProperties.SetName(button, option.Label);
            ToolTipService.SetToolTip(button, option.Label);
            button.Click += MacroKeyOptionClick;
            MacroMediaKeyHost.Children.Add(button);
        }
    }

    private void InitializeMacroMouse()
    {
        var picker = _viewModel.Macros.KeyPicker;
        foreach (var button in MacroMouseHost.Children.OfType<Button>()
            .Concat(MacroMouseExtraHost.Children.OfType<Button>()))
        {
            if (button.Tag is not string rawIndex || !int.TryParse(rawIndex, out var index))
            {
                continue;
            }

            var option = index < picker.MouseButtons.Count
                ? picker.MouseButtons[index]
                : picker.Wheels[index - picker.MouseButtons.Count];
            button.Tag = option;
            var description = MacroRowViewModel.DescribeInput(option.Input);
            AutomationProperties.SetName(button, description);
            ToolTipService.SetToolTip(button, description);
            // Hover and keyboard focus share one cue: the region lights up. That
            // keeps focus visible without the square focus rectangle the shape
            // does not want.
            button.PointerEntered += (_, _) => RefreshMacroMouseHover();
            button.PointerExited += (_, _) => RefreshMacroMouseHover();
            button.GotFocus += (_, _) => RefreshMacroMouseHover();
            button.LostFocus += (_, _) => RefreshMacroMouseHover();
        }

        RefreshMacroMouseHover();
    }

    private void RefreshMacroMouseHover()
    {
        MacroKeyOptionViewModel? activeOption = null;
        var leftActive = false;
        var rightActive = false;
        var wheelActive = false;

        foreach (var button in MacroMouseHost.Children.OfType<Button>())
        {
            var option = button.Tag as MacroKeyOptionViewModel;
            if (option is null ||
                (!button.IsPointerOver && button.FocusState is not (FocusState.Keyboard or FocusState.Programmatic)))
            {
                continue;
            }

            activeOption ??= option;
            switch (option.Input)
            {
                case { Kind: MacroInputKind.MouseWheel }:
                case { Kind: MacroInputKind.MouseButton, MouseButton: 3 }:
                    wheelActive = true;
                    break;
                case { Kind: MacroInputKind.MouseButton, MouseButton: 1 }:
                    leftActive = true;
                    break;
                case { Kind: MacroInputKind.MouseButton, MouseButton: 2 }:
                    rightActive = true;
                    break;
            }
        }

        foreach (var button in MacroMouseExtraHost.Children.OfType<Button>())
        {
            var option = button.Tag as MacroKeyOptionViewModel;
            if (option is not null &&
                (button.IsPointerOver || button.FocusState is FocusState.Keyboard or FocusState.Programmatic))
            {
                activeOption ??= option;
            }
        }

        MacroMouseLeftHighlight.Opacity = leftActive ? 1 : 0;
        MacroMouseRightHighlight.Opacity = rightActive ? 1 : 0;
        MacroMouseWheelShape.Fill = wheelActive ? MouseWheelHoverFill : MouseWheelFill;
        MacroMouseWheelShape.Stroke = wheelActive ? MouseWheelHoverStroke : MouseWheelStroke;
        MacroMouseCaption.Text = activeOption is null
            ? string.Empty
            : MacroRowViewModel.DescribeInput(activeOption.Input);
    }

    private Button CreateMacroKeyButton(MacroKeyOptionViewModel key)
    {
        var button = new Button
        {
            Style = (Style)Application.Current.Resources["SecondaryButtonStyle"],
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = new Thickness(0, 0, MacroKeyGap, MacroKeyGap),
            Padding = new Thickness(2, 0, 2, 0),
            MinHeight = 0,
            MinWidth = 0,
            FontSize = 12,
            Tag = key,
        };
        AutomationProperties.SetName(button, key.Label);
        button.Content = key.Label;
        button.Click += MacroKeyOptionClick;
        return button;
    }

    internal void RefreshLocalization()
    {
        Localized.RefreshTree(RootLayout);
        var time = new MacroTimeFormatter();
        foreach (var box in new[] { MacroRecordFixedDelay, MacroStepDelayInput, MacroStepWaitInput, MacroStepHoldInput })
            box.NumberFormatter = time;
        _viewModel.Macros.RefreshMacroPreview();
        Title = AppStrings.Text("MacroWindowTitle");
        _mousePathEditorWindow?.RefreshLocalization();
    }

    private async void MacroRecordStartClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Macros.IsMacroRecording || _viewModel.Macros.IsMacroCountdown)
        {
            await _viewModel.Macros.ToggleMacroRecordingAsync(_lifetime.Token);
            return;
        }

        if (!_viewModel.Macros.CanStartMacroRecording)
        {
            return;
        }

        var append = false;
        if (_viewModel.Macros.EditableMacro is { } selected &&
            selected.Definition.Steps.Count > 0)
        {
            var dialog = new ContentDialog
            {
                Title = AppStrings.Text("MacroRecordOverwriteTitle"),
                Content = AppStrings.FormatText(
                    "MacroRecordOverwriteMessage",
                    selected.Name,
                    MacroStepTree.CountSteps(selected.Definition.Steps)),
                PrimaryButtonText = AppStrings.Text("MacroRecordReplace"),
                SecondaryButtonText = AppStrings.Text("MacroRecordAppend"),
                CloseButtonText = AppStrings.Text("MacroCancel"),
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = RootLayout.XamlRoot,
            };
            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.None)
            {
                return;
            }

            append = result == ContentDialogResult.Secondary;
        }

        await _viewModel.Macros.StartMacroRecordingAsync(append, _lifetime.Token);
    }

    private async void MacroRecordStopClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Macros.IsMacroRecording)
        {
            await _viewModel.Macros.ToggleMacroRecordingAsync(_lifetime.Token);
        }
    }

    private void MacroRecordDelaysClick(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleMenuFlyoutItem item)
        {
            _viewModel.Macros.IsMacroRecordingDelays = item.IsChecked;
        }
    }

    private async void MacroInsertCaptureClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.AddMacroInputStepAsync(_lifetime.Token);

    private async void AddMacroDelayClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.AddMacroDelayAsync(_lifetime.Token);

    private async void MacroKeyOptionClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MacroKeyOptionViewModel option })
        {
            return;
        }

        _viewModel.Macros.KeyPicker.Selected = option;
        await _viewModel.Macros.AddMacroStepFromPickerAsync(_lifetime.Token);
    }

    private async void CaptureMacroPlaybackStartShortcutClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.CaptureMacroPlaybackStartShortcutAsync(_lifetime.Token);

    private async void CaptureMacroPlaybackStopShortcutClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.CaptureMacroPlaybackStopShortcutAsync(_lifetime.Token);

    private async void ClearMacroPlaybackStartShortcutClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.ClearMacroPlaybackStartShortcutAsync(_lifetime.Token);

    private async void ClearMacroPlaybackStopShortcutClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.ClearMacroPlaybackStopShortcutAsync(_lifetime.Token);

    private async void PlayMacroClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.PlaySelectedMacroAsync(_lifetime.Token);

    private void OpenMousePathEditorClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Macros.SelectedStep is not { IsMouseMove: true } row)
        {
            return;
        }

        if (_mousePathEditorWindow is not null)
        {
            _mousePathEditorWindow.BringToFront();
            return;
        }

        var owner = _viewModel.Macros.EditableMacro!.Definition;
        var editor = new MousePathEditorViewModel(row.Step.MouseMoveMode, row.Step.MousePath);
        var window = new MousePathEditorWindow(
            AppWindow,
            editor,
            _scale,
            points => _viewModel.Macros.TryApplyMousePath(owner, row, points));
        System.ComponentModel.PropertyChangedEventHandler invalidate = (_, _) =>
        {
            if (!ReferenceEquals(_viewModel.Macros.EditableMacro?.Definition, owner) ||
                !_viewModel.Macros.CanEditMacro || !_viewModel.Macros.Steps.Contains(row)) window.Close();
        };
        _viewModel.Macros.PropertyChanged += invalidate;
        window.Closed += (_, _) =>
        {
            _viewModel.Macros.PropertyChanged -= invalidate;
            if (ReferenceEquals(_mousePathEditorWindow, window))
            {
                _mousePathEditorWindow = null;
            }
        };
        _mousePathEditorWindow = window;
        window.Activate();
        window.BringToFront();
    }

    private async void SaveMacroClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.SaveSelectedMacroAsync(_lifetime.Token);

    private async void RecaptureMacroStepClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.RecaptureMacroStepInputAsync(_lifetime.Token);

    private async void MoveMacroStepUpClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.MoveSelectedMacroStepAsync(-1, _lifetime.Token);

    private async void MoveMacroStepDownClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.MoveSelectedMacroStepAsync(1, _lifetime.Token);

    private async void DeleteMacroStepClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.DeleteSelectedMacroStepAsync(_lifetime.Token);

    private void MacroPreviewItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not MacroPreviewItemViewModel item) return;
        _viewModel.Macros.SelectedPreviewStep = item;
        DispatcherQueue.TryEnqueue(() => RevealMacroPreviewField(item));
    }

    private void RevealMacroPreviewField(MacroPreviewItemViewModel item)
    {
        FrameworkElement field = item.Part switch
        {
            MacroPreviewPart.Hold => MacroStepHoldInput,
            MacroPreviewPart.Delay => item.Row.IsDelay ? MacroStepWaitInput : MacroStepDelayInput,
            _ => MacroStepInspectorCard,
        };
        field.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
    }

    private void MacroPreviewSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (MacroStepList.SelectedItem is MacroPreviewItemViewModel selected)
            {
                MacroStepList.ScrollIntoView(selected);
                RevealMacroPreviewField(selected);
            }
        });
    }

    private void MacroPreviewContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            args.ItemContainer.ClearValue(AutomationProperties.NameProperty);
            args.ItemContainer.ClearValue(AutomationProperties.AutomationIdProperty);
        }
        else if (args.Item is MacroPreviewItemViewModel item)
        {
            args.ItemContainer.SetBinding(AutomationProperties.NameProperty, new Binding
            {
                Source = item, Path = new PropertyPath(nameof(item.AutomationName)), Mode = BindingMode.OneWay,
            });
            AutomationProperties.SetAutomationId(args.ItemContainer, item.AutomationId);
        }
    }

    private async void MacroStepListKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != global::Windows.System.VirtualKey.Delete ||
            _viewModel.Macros.SelectedStep is null)
        {
            return;
        }

        e.Handled = true;
        await _viewModel.Macros.DeleteSelectedMacroStepAsync(_lifetime.Token);
    }

    private async void AddMacroTextClick(object sender, RoutedEventArgs e)
    {
        var text = new TextBox
        {
            Header = AppStrings.Text("MacroTextDialogLabel"),
            PlaceholderText = AppStrings.Text("MacroTextDialogPlaceholder"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 120,
            MaxLength = MacroStep.MaxTextLength,
        };
        AutomationProperties.SetName(text, AppStrings.Text("MacroTextDialogLabel"));
        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("MacroTextDialogTitle"),
            Content = text,
            PrimaryButtonText = AppStrings.Text("MacroAdd"),
            CloseButtonText = AppStrings.Text("MacroCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootLayout.XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.Macros.AddMacroTextStepAsync(text.Text, _lifetime.Token);
        }
    }

    private async void AddMacroCommandClick(object sender, RoutedEventArgs e)
    {
        var command = CreateCommandTextBox("MacroStepCommandLabel/Text", MacroStep.MaxCommandLength);
        var arguments = CreateCommandTextBox("MacroStepArgumentsLabel/Text", MacroStep.MaxArgumentsLength);
        var workingDirectory = CreateCommandTextBox(
            "MacroStepWorkingDirectoryLabel/Text",
            MacroStep.MaxWorkingDirectoryLength);
        var content = new StackPanel { Spacing = 8 };
        content.Children.Add(command);
        content.Children.Add(arguments);
        content.Children.Add(workingDirectory);

        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("MacroCommandDialogTitle"),
            Content = content,
            PrimaryButtonText = AppStrings.Text("MacroAdd"),
            CloseButtonText = AppStrings.Text("MacroCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootLayout.XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _viewModel.Macros.AddMacroRunCommandStepAsync(
                command.Text,
                arguments.Text,
                workingDirectory.Text,
                _lifetime.Token);
        }
    }

    private static TextBox CreateCommandTextBox(string labelKey, int maxLength)
    {
        var textBox = new TextBox
        {
            Header = AppStrings.Text(labelKey),
            MaxLength = maxLength,
        };
        AutomationProperties.SetName(textBox, AppStrings.Text(labelKey));
        return textBox;
    }

    private async void AddMacroReferenceClick(object sender, RoutedEventArgs e)
    {
        var options = _viewModel.Macros.MacroReferenceCandidates;
        if (options.Count == 0)
        {
            var emptyDialog = new ContentDialog
            {
                Title = AppStrings.Text("MacroReferenceDialogTitle"),
                Content = AppStrings.Text("MacroReferenceEmpty"),
                CloseButtonText = AppStrings.Text("MacroCancel"),
                XamlRoot = RootLayout.XamlRoot,
            };
            await emptyDialog.ShowAsync();
            return;
        }

        var picker = new ComboBox
        {
            Header = AppStrings.Text("MacroReferenceLabel"),
            ItemsSource = options,
            DisplayMemberPath = nameof(MacroReferenceOption.Name),
            SelectedValuePath = nameof(MacroReferenceOption.Id),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(picker, AppStrings.Text("MacroReferenceLabel"));
        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("MacroReferenceDialogTitle"),
            Content = picker,
            PrimaryButtonText = AppStrings.Text("MacroAdd"),
            CloseButtonText = AppStrings.Text("MacroCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootLayout.XamlRoot,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary &&
            picker.SelectedItem is MacroReferenceOption option)
        {
            await _viewModel.Macros.AddMacroReferenceStepAsync(option.Id, _lifetime.Token);
        }
    }

    private async void AddMacroComboClick(object sender, RoutedEventArgs e)
    {
        var control = CreateModifierCheckBox("MacroModifierControl");
        var shift = CreateModifierCheckBox("MacroModifierShift");
        var alt = CreateModifierCheckBox("MacroModifierAlt");
        var windows = CreateModifierCheckBox("MacroModifierWindows");
        var modifiersPanel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        modifiersPanel.Children.Add(control);
        modifiersPanel.Children.Add(shift);
        modifiersPanel.Children.Add(alt);
        modifiersPanel.Children.Add(windows);

        var keyPicker = new ComboBox
        {
            Header = AppStrings.Text("MacroComboKeyLabel"),
            ItemsSource = _viewModel.Macros.KeyPicker.KeyboardKeys,
            DisplayMemberPath = nameof(MacroKeyOptionViewModel.Label),
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(keyPicker, AppStrings.Text("MacroComboKeyLabel"));

        var content = new StackPanel { Spacing = 10 };
        content.Children.Add(new TextBlock
        {
            Text = AppStrings.Text("MacroComboModifiersLabel"),
        });
        content.Children.Add(modifiersPanel);
        content.Children.Add(keyPicker);

        var dialog = new ContentDialog
        {
            Title = AppStrings.Text("MacroComboDialogTitle"),
            Content = content,
            PrimaryButtonText = AppStrings.Text("MacroAdd"),
            CloseButtonText = AppStrings.Text("MacroCancel"),
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = RootLayout.XamlRoot,
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary ||
            keyPicker.SelectedItem is not MacroKeyOptionViewModel key)
        {
            return;
        }

        var modifiers = MacroModifierKeys.None;
        if (control.IsChecked == true) modifiers |= MacroModifierKeys.Control;
        if (shift.IsChecked == true) modifiers |= MacroModifierKeys.Shift;
        if (alt.IsChecked == true) modifiers |= MacroModifierKeys.Alt;
        if (windows.IsChecked == true) modifiers |= MacroModifierKeys.Windows;
        await _viewModel.Macros.AddMacroComboStepAsync(modifiers, key.Input, _lifetime.Token);
    }

    private static CheckBox CreateModifierCheckBox(string labelKey)
    {
        var checkBox = new CheckBox { Content = AppStrings.Text(labelKey) };
        AutomationProperties.SetName(checkBox, AppStrings.Text(labelKey));
        return checkBox;
    }

    private void MacroRecordFlyoutOpening(object sender, object e)
    {
        MacroRecordStartItem.Text = AppStrings.Text(
            _viewModel.Macros.IsMacroCountdown ? "MacroCancelCountdown" : "MacroRecordStart/Text");
        MacroRecordStartItem.IsEnabled =
            _viewModel.Macros.CanStartMacroRecording || _viewModel.Macros.IsMacroCountdown;
        MacroRecordStopItem.IsEnabled = _viewModel.Macros.CanStopMacroRecording;
    }

    private void MacroRecordDelayModeFlyoutOpening(object sender, object e)
    {
        var index = _viewModel.Macros.MacroRecordingDelayModeIndex;
        MacroRecordDelayRecordedItem.IsChecked = index == 0;
        MacroRecordDelayFixedItem.IsChecked = index == 1;
        MacroRecordDelayNoneItem.IsChecked = index == 2;
    }

    private void MacroRecordMouseModeFlyoutOpening(object sender, object e)
    {
        var index = _viewModel.Macros.MacroRecordingMouseTrackingModeIndex;
        MacroRecordMouseNoneItem.IsChecked = index == 0;
        MacroRecordMouseAbsoluteItem.IsChecked = index == 1;
        MacroRecordMouseRelativeItem.IsChecked = index == 2;
        MacroRecordMouseStartItem.IsChecked = index == 3;
        MacroRecordMouseForegroundItem.IsChecked = index == 4;
    }

    private void MacroRecordDelayModeClick(object sender, RoutedEventArgs e)
    {
        var index = sender switch
        {
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordDelayRecordedItem) => 0,
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordDelayFixedItem) => 1,
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordDelayNoneItem) => 2,
            _ => -1,
        };
        if (index >= 0)
        {
            _viewModel.Macros.MacroRecordingDelayModeIndex = index;
        }
    }

    private void MacroRecordMouseModeClick(object sender, RoutedEventArgs e)
    {
        var index = sender switch
        {
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordMouseNoneItem) => 0,
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordMouseAbsoluteItem) => 1,
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordMouseRelativeItem) => 2,
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordMouseStartItem) => 3,
            ToggleMenuFlyoutItem item when ReferenceEquals(item, MacroRecordMouseForegroundItem) => 4,
            _ => -1,
        };
        if (index >= 0)
        {
            _viewModel.Macros.MacroRecordingMouseTrackingModeIndex = index;
        }
    }

    private void TogglePauseMacroClick(object sender, RoutedEventArgs e) =>
        _viewModel.Macros.ToggleMacroPlaybackPause();

    private void StopMacroClick(object sender, RoutedEventArgs e) =>
        _viewModel.Macros.StopMacroPlayback();

    private async void AddMacroLoopClick(object sender, RoutedEventArgs e) =>
        await _viewModel.Macros.AddMacroLoopStepAsync(_lifetime.Token);
    private void OnMacroEditorClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_allowClose)
        {
            return;
        }
        if (!_viewModel.Macros.CanManageMacros)
        {
            args.Cancel = true;
            return;
        }

        if (_viewModel.Macros.IsMacroHolding)
        {
            // Closing is a release path even when nothing else is pending;
            // otherwise the held key would outlive the window.
            _viewModel.Macros.StopMacroPlayback();
        }

        var hasPendingWork = _viewModel.Macros.HasUnsavedMacroChanges ||
            _viewModel.Macros.IsMacroRecording ||
            _viewModel.Macros.IsMacroCountdown ||
            _viewModel.Macros.IsMacroStepCapturing;
        if (!hasPendingWork)
        {
            return;
        }

        args.Cancel = true;
        if (_closeSaveInProgress)
        {
            return;
        }

        _closeSaveInProgress = true;
        // Completing the close inside the closing callback re-enters WinUI's
        // window teardown and can surface a native 0xc0000005. Let the event
        // return, then resolve pending edits and close from the dispatcher.
        DispatcherQueue.TryEnqueue(CompleteMacroEditorClose);
    }

    private async void CompleteMacroEditorClose()
    {
        try
        {
            if (!await PrepareCloseAsync()) return;

            _allowClose = true;
            Close();
        }
        finally
        {
            _closeSaveInProgress = false;
        }
    }

    internal async Task<bool> PrepareCloseAsync()
    {
        if (!_viewModel.Macros.CanManageMacros) return false;
        CancelPendingCapture();
        return await ResolveDraftChangesAsync();
    }

    private async Task<bool> ResolveDraftChangesAsync()
    {
        if (_draftResolutionTask is not null) return await _draftResolutionTask;
        try
        {
            _draftResolutionTask = ResolveDraftChangesCoreAsync();
            return await _draftResolutionTask;
        }
        finally { _draftResolutionTask = null; }
    }

    private async Task<bool> ResolveDraftChangesCoreAsync()
    {
        if (!_viewModel.Macros.HasMacroDraftChanges) return true;
        var dialog = new ContentDialog
        {
            XamlRoot = RootLayout.XamlRoot,
            Title = AppStrings.Text("MacroDraftCloseTitle"),
            Content = AppStrings.Text("MacroDraftCloseMessage"),
            PrimaryButtonText = AppStrings.Text("MacroSaveButton/Content"),
            SecondaryButtonText = AppStrings.Text("MacroDraftDiscard"),
            CloseButtonText = AppStrings.Text("MacroDraftKeepEditing"),
            DefaultButton = ContentDialogButton.Primary,
        };
        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.None) return false;
        if (result == ContentDialogResult.Primary)
            return await _viewModel.Macros.SaveMacroChangesOnCloseAsync(CancellationToken.None);
        _viewModel.Macros.DiscardMacroDrafts();
        return true;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint windowHandle, int command);


    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint windowHandle);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint windowHandle);
}


