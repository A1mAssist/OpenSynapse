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

    internal bool HasDraft => _host?.BehaviorSettings.BladePowerModes is { } saved &&
        (LinkToggle.IsOn != (saved.Enabled && WindowsPowerModes.IsSupported) ||
         !_draft.Hotkeys.SequenceEqual(saved.Hotkeys) ||
         _modes.Any(mode => _draft.Forward.GetValueOrDefault(mode) != saved.Forward.GetValueOrDefault(mode)) ||
         Enum.GetValues<WindowsPowerMode>().Any(mode => _draft.ReverseTarget(mode, _modes) != saved.ReverseTarget(mode, _modes)));

    public BladePowerModesPanel()
    {
        InitializeComponent();
        BindingsExpander.Expanding += (_, _) => EnsureBindings();
        HotkeysExpander.Expanding += (_, _) => EnsureHotkeys();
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
        var modes = host.ViewModel.Blade.PerformanceModes;
        if (_host == host && _modes.SequenceEqual(modes))
        {
            if (force) RefreshRows();
            return;
        }
        _host = host;
        Subscribe();
        Build(host.BehaviorSettings.BladePowerModes, modes.ToArray());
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

    private string ModeName(BladePerformanceMode mode) =>
        AppStrings.Text(BladeWorkspace.BladePerformanceModeTextKey(mode, _host?.ViewModel.Blade.BladeProductId ?? 0));

    private void Build(BladePowerModeSettings settings, BladePerformanceMode[] modes)
    {
        _draft = settings.Clone();
        _modes = modes;
        // Enabling the link and saving must work without opening the mapping editor.
        foreach (var windows in Enum.GetValues<WindowsPowerMode>())
            if (_draft.ReverseTarget(windows, modes) is { } target) _draft.Reverse[windows] = target;
        LinkToggle.IsOn = settings.Enabled && WindowsPowerModes.IsSupported;
        LinkToggle.IsEnabled = BindingsExpander.IsEnabled = WindowsPowerModes.IsSupported;
        UnsupportedText.Visibility = WindowsPowerModes.IsSupported ? Visibility.Collapsed : Visibility.Visible;
        RefreshRows();
    }

    private void RefreshRows()
    {
        ForwardRows?.Children.Clear();
        ReverseRows?.Children.Clear();
        HotkeyRows?.Children.Clear();
        if (BindingsExpander.IsExpanded) EnsureBindings();
        if (HotkeysExpander.IsExpanded) EnsureHotkeys();
    }

    private void EnsureBindings()
    {
        if (BindingControls is null) FindName(nameof(BindingControls));
        if (ReverseRows.Children.Count != 0) return;
        foreach (var mode in _modes)
        {
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            combo.Items.Add(new ComboBoxItem { Content = AppStrings.Text("BladePowerLinkUnchanged") });
            foreach (var windows in Enum.GetValues<WindowsPowerMode>())
                combo.Items.Add(new ComboBoxItem { Content = WindowsModeName(windows), Tag = windows });
            combo.SelectedIndex = _draft.Forward.GetValueOrDefault(mode) is { } selected ? (int)selected + 1 : 0;
            combo.SelectionChanged += (_, _) =>
            {
                if (combo.SelectedItem is ComboBoxItem item) _draft.Forward[mode] = item.Tag as WindowsPowerMode?;
            };
            AddLabeledControl(ForwardRows, ModeName(mode), combo, $"BladePowerForward{mode}");
        }
        foreach (var windows in Enum.GetValues<WindowsPowerMode>())
        {
            var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
            foreach (var mode in _modes) combo.Items.Add(new ComboBoxItem { Content = ModeName(mode), Tag = mode });
            if (_draft.Reverse.TryGetValue(windows, out var target)) combo.SelectedIndex = Array.IndexOf(_modes, target);
            combo.SelectionChanged += (_, _) =>
            {
                if ((combo.SelectedItem as ComboBoxItem)?.Tag is BladePerformanceMode selected) _draft.Reverse[windows] = selected;
            };
            AddLabeledControl(ReverseRows, WindowsModeName(windows), combo, $"BladePowerReverse{windows}");
        }
    }

    private void EnsureHotkeys()
    {
        if (HotkeyControls is null) FindName(nameof(HotkeyControls));
        if (HotkeyRows.Children.Count != 0) return;
        AddHotkey(null, AppStrings.Text("BladePowerLinkCycle"));
        foreach (var mode in _modes) AddHotkey(mode, ModeName(mode));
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
        => key?.Format() ?? string.Empty;

    private BladePowerModeSettings SettingsToSave()
    {
        if (LinkToggle.IsOn && Enum.GetValues<WindowsPowerMode>().Any(mode =>
            !_draft.Reverse.TryGetValue(mode, out var target) || !_modes.Contains(target)))
            throw new InvalidOperationException(AppStrings.Text("BladePowerLinkChooseReverse"));
        var settings = _draft.Clone();
        settings.Enabled = LinkToggle.IsOn;
        return settings;
    }

    private void SaveClick(object sender, RoutedEventArgs e)
    {
        if (_host is null) return;
        try
        {
            _host.SaveBladePowerModes(SettingsToSave());
            RefreshStatus();
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) || exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            StatusText.Text = AppStrings.FormatText("BladePowerLinkSaveError", exception.Message);
        }
    }

    private void RefreshStatus() => StatusText.Text = _host?.PowerModeStatus ?? string.Empty;

#if DEBUG
    internal void VerifyDeferredRows()
    {
        if (BindingControls is not null || HotkeyControls is not null)
            throw new InvalidOperationException("Blade power editors were created before expansion.");
        var original = _draft.Clone();
        var enabled = LinkToggle.IsOn;
        try
        {
            LinkToggle.IsOn = LinkToggle.IsEnabled;
            var initial = SettingsToSave();
            if (initial.Enabled != LinkToggle.IsEnabled || !initial.Hotkeys.SequenceEqual(original.Hotkeys))
                throw new InvalidOperationException("Collapsed power settings cannot be saved intact.");
            BindingsExpander.IsExpanded = true;
            UpdateLayout();
            if (ForwardRows.Children.Count != _modes.Length || ReverseRows.Children.Count != Enum.GetValues<WindowsPowerMode>().Length ||
                HotkeyControls is not null) throw new InvalidOperationException("Blade power mappings were not loaded independently.");
            var combo = ((StackPanel)ForwardRows.Children[0]).Children.OfType<ComboBox>().Single();
            combo.SelectedIndex = combo.SelectedIndex == 0 ? 1 : 0;
            if (!HasDraft) throw new InvalidOperationException("The idle cache could discard a local power mapping.");
            var index = combo.SelectedIndex;
            var expected = index == 0 ? (WindowsPowerMode?)null : WindowsPowerMode.BestEfficiency;
            BindingsExpander.IsExpanded = false;
            HotkeysExpander.IsExpanded = true;
            UpdateLayout();
            if (HotkeyRows.Children.Count != _modes.Length + 1) throw new InvalidOperationException("Missing Blade hotkey editors.");
            RefreshRows();
            BindingsExpander.IsExpanded = true;
            var reopened = ((StackPanel)ForwardRows.Children[0]).Children.OfType<ComboBox>().Single();
            var saved = SettingsToSave();
            if (reopened.SelectedIndex != index || saved.Forward[_modes[0]] != expected || !saved.Hotkeys.SequenceEqual(original.Hotkeys))
                throw new InvalidOperationException("Localizing power editors lost the draft.");
        }
        finally
        {
            BindingsExpander.IsExpanded = HotkeysExpander.IsExpanded = false;
            LinkToggle.IsOn = enabled;
            _draft = original;
            RefreshRows();
        }
    }

    internal void InitializePreview()
    {
        Build(new(), [BladePerformanceMode.Balanced, BladePerformanceMode.Performance, BladePerformanceMode.Custom, BladePerformanceMode.Silent]);
        SaveButton.IsEnabled = false;
    }
#endif
}
