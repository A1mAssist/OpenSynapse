using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using Windows.System;
using Windows.UI.Core;

namespace OpenSynapse.App.Views;

public sealed partial class BladePowerModesPanel : UserControl
{
    private MainWindow? _host;
    private BladePowerModeSettings _draft = new();
    private BladePerformanceMode[] _modes = [];
    private bool _subscribed;

    public BladePowerModesPanel()
    {
        InitializeComponent();
        Loaded += (_, _) => Subscribe();
        Unloaded += (_, _) =>
        {
            if (_subscribed && _host is not null) _host.PowerModeStatusChanged -= RefreshStatus;
            _subscribed = false;
            _host?.SuspendPowerModeHotkeys(false);
        };
    }

    internal void Initialize(MainWindow host, bool force = false)
    {
        _host = host;
        Subscribe();
        var modes = host.ViewModel.Blade.PerformanceModes.ToArray();
        if (!force && _modes.SequenceEqual(modes) && ForwardRows.Children.Count > 0) return;
        Build(host.BehaviorSettings.BladePowerModes, modes,
            mode => host.ViewModel.Blade.PerformanceModeCards.First(card => card.Mode == mode).Name);
        RefreshStatus();
    }

    private void Subscribe()
    {
        if (!IsLoaded || _subscribed || _host is null) return;
        _host.PowerModeStatusChanged += RefreshStatus;
        _subscribed = true;
    }

    private static string WindowsModeName(WindowsPowerMode mode) => AppStrings.Text(mode switch
    {
        WindowsPowerMode.BestEfficiency => "BladePowerLinkEfficiency",
        WindowsPowerMode.Balanced => "BladePowerLinkBalanced",
        _ => "BladePowerLinkPerformance",
    });

    private void Build(BladePowerModeSettings settings, BladePerformanceMode[] modes, Func<BladePerformanceMode, string> name)
    {
        _draft = settings.Clone();
        _modes = modes;
        LinkToggle.IsOn = settings.Enabled && WindowsPowerModes.IsSupported;
        LinkToggle.IsEnabled = BindingsExpander.IsEnabled = WindowsPowerModes.IsSupported;
        UnsupportedText.Visibility = WindowsPowerModes.IsSupported ? Visibility.Collapsed : Visibility.Visible;
        ForwardRows.Children.Clear(); ReverseRows.Children.Clear(); HotkeyRows.Children.Clear();
        foreach (var mode in modes)
        {
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Items.Add(new ComboBoxItem { Content = AppStrings.Text("BladePowerLinkUnchanged") });
            foreach (var windows in Enum.GetValues<WindowsPowerMode>())
                combo.Items.Add(new ComboBoxItem { Content = WindowsModeName(windows), Tag = windows });
            combo.SelectedIndex = _draft.Forward.GetValueOrDefault(mode) is { } selected ? (int)selected + 1 : 0;
            combo.SelectionChanged += (_, _) => _draft.Forward[mode] = (combo.SelectedItem as ComboBoxItem)?.Tag as WindowsPowerMode?;
            AddLabeledControl(ForwardRows, name(mode), combo, $"BladePowerForward{mode}");
        }
        foreach (var windows in Enum.GetValues<WindowsPowerMode>())
        {
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var mode in modes) combo.Items.Add(new ComboBoxItem { Content = name(mode), Tag = mode });
            if (_draft.ReverseTarget(windows, modes) is { } selected)
            {
                combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().First(item => Equals(item.Tag, selected));
                _draft.Reverse[windows] = selected;
            }
            combo.SelectionChanged += (_, _) =>
            {
                if ((combo.SelectedItem as ComboBoxItem)?.Tag is BladePerformanceMode selected) _draft.Reverse[windows] = selected;
            };
            AddLabeledControl(ReverseRows, WindowsModeName(windows), combo, $"BladePowerReverse{windows}");
        }
        AddHotkey(null, AppStrings.Text("BladePowerLinkCycle"));
        foreach (var mode in modes) AddHotkey(mode, name(mode));
    }

    private static void AddLabeledControl(StackPanel panel, string label, FrameworkElement control, string id)
    {
        AutomationProperties.SetName(control, label);
        AutomationProperties.SetAutomationId(control, id);
        var row = new StackPanel { Spacing = 4 };
        row.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
        row.Children.Add(control);
        panel.Children.Add(row);
    }

    private void AddHotkey(BladePerformanceMode? mode, string label)
    {
        var text = new TextBox { IsReadOnly = true, HorizontalAlignment = HorizontalAlignment.Stretch,
            PlaceholderText = AppStrings.Text("BladePowerLinkRecord"),
            Text = FormatHotkey(_draft.Hotkeys.FirstOrDefault(key => key.Mode == mode)) };
        text.GotFocus += (_, _) => _host?.SuspendPowerModeHotkeys(true);
        text.LostFocus += (_, _) => _host?.SuspendPowerModeHotkeys(false);
        text.AddHandler(KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key == VirtualKey.Tab) return;
            e.Handled = true;
            if (e.Key == VirtualKey.Escape) { SaveButton.Focus(FocusState.Programmatic); return; }
            if (e.Key is VirtualKey.Control or VirtualKey.Shift or VirtualKey.Menu or VirtualKey.LeftWindows or VirtualKey.RightWindows) return;
            static bool Down(VirtualKey key) => (InputKeyboardSource.GetKeyStateForCurrentThread(key) & CoreVirtualKeyStates.Down) != 0;
            var modifiers = (Down(VirtualKey.Menu) ? 1u : 0) | (Down(VirtualKey.Control) ? 2u : 0) |
                (Down(VirtualKey.Shift) ? 4u : 0) | (Down(VirtualKey.LeftWindows) || Down(VirtualKey.RightWindows) ? 8u : 0);
            var key = new BladeModeHotkey(modifiers, (uint)e.Key, mode);
            if (!BladePowerModeSettings.IsValidHotkey(key)) { StatusText.Text = AppStrings.Text("BladePowerLinkHotkeyHint"); return; }
            _draft.Hotkeys.RemoveAll(item => item.Mode == mode);
            _draft.Hotkeys.Add(key);
            text.Text = FormatHotkey(key);
        }), true);
        var clear = new Button { Content = AppStrings.Text("BladePowerLinkClear") };
        AutomationProperties.SetName(clear, label + " · " + AppStrings.Text("BladePowerLinkClear"));
        clear.Click += (_, _) => { _draft.Hotkeys.RemoveAll(item => item.Mode == mode); text.Text = string.Empty; };
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(text); Grid.SetColumn(clear, 1); grid.Children.Add(clear);
        AutomationProperties.SetName(text, label);
        AutomationProperties.SetAutomationId(text, $"BladeModeHotkey{mode?.ToString() ?? "Cycle"}");
        AddLabeledControl(HotkeyRows, label, grid, $"BladeModeHotkeyRow{mode?.ToString() ?? "Cycle"}");
    }

    internal static string FormatHotkey(BladeModeHotkey? key)
    {
        if (key is null) return string.Empty;
        var parts = new List<string>();
        if ((key.Modifiers & 2) != 0) parts.Add("Ctrl");
        if ((key.Modifiers & 1) != 0) parts.Add("Alt");
        if ((key.Modifiers & 4) != 0) parts.Add("Shift");
        if ((key.Modifiers & 8) != 0) parts.Add("Win");
        parts.Add(key.VirtualKey is >= 0x70 and <= 0x87 ? $"F{key.VirtualKey - 0x6F}" : ((char)key.VirtualKey).ToString());
        return string.Join(" + ", parts);
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_host is null) return;
        try
        {
            _draft.Enabled = LinkToggle.IsOn;
            if (_draft.Enabled && Enum.GetValues<WindowsPowerMode>().Any(mode =>
                !_draft.Reverse.TryGetValue(mode, out var target) || !_modes.Contains(target)))
                throw new InvalidOperationException(AppStrings.Text("BladePowerLinkChooseReverse"));
            _host.SaveBladePowerModes(_draft.Clone());
            RefreshStatus();
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) || exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            StatusText.Text = AppStrings.FormatText("BladePowerLinkSaveError", exception.Message);
        }
    }

    private void RefreshStatus() => StatusText.Text = _host?.PowerModeStatus ?? string.Empty;

#if DEBUG
    internal void InitializePreview()
    {
        Build(new(), [BladePerformanceMode.Balanced, BladePerformanceMode.Performance, BladePerformanceMode.Custom, BladePerformanceMode.Silent],
            mode => AppStrings.Text(mode switch { BladePerformanceMode.Balanced => "Text_9753B259",
                BladePerformanceMode.Performance => "Text_C1DB7AE1", BladePerformanceMode.Custom => "Text_598C5804", _ => "Text_60E54E25" }));
        SaveButton.IsEnabled = false;
    }
#endif
}
