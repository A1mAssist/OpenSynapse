using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage
{
    private bool _appVisible;
    internal bool ComponentsVisible { get; private set; }
    internal bool InstallingComponents => Components?.IsInstalling == true;

    internal void RefreshComponentsIfIdle()
    {
        if (Components is { IsInstalling: false, InstallLabel: null }) _ = Components.RefreshAsync();
    }

    internal void ShowComponents()
    {
        Sections.Select(nameof(SettingsGroupComponents));
        PageScrollViewer.ChangeView(null, 0, null);
    }

    private PageSections Sections
    {
        get
        {
            if (_sections is not null) return _sections;
            DeviceSupportHost.Visibility = DataContext is ViewModels.MainViewModel { DevicePacks.Available: true }
                ? Visibility.Visible : Visibility.Collapsed;
            _sections = new PageSections((StackPanel)PageScrollViewer.Content, nameof(SettingsGroupGeneral));
            _sections.SelectionChanged += SectionSelected;
            return _sections;
        }
    }

    private void EnsureVisibleSection()
    {
        if (_sections is null && Visibility == Visibility.Visible && (Host is null || _appVisible))
            SectionSelected(Sections.Selected!);
    }

    // PageSections only sees the lightweight hosts. FindName loads the selected tree once,
    // then its controls (including open expanders and pending edits) stay on the cached page.
    private StackPanel LoadSettingsContent(string name)
    {
        if (FindName(name) is not StackPanel panel)
            throw new InvalidOperationException($"Settings panel '{name}' was not found.");
        if (name == nameof(SettingsGroupGeneral) && ThemeModePicker.ItemsSource is null)
        {
            ThemeModePicker.SetOptions(new("ThemeModeSystem/Content", Glyph: "\uE770"),
                new("ThemeModeLight/Content", Glyph: "\uE706"), new("ThemeModeDark/Content", Glyph: "\uE708"));
            ThemeModePicker.SelectionCommitted += ThemeModeSelectionChanged;
        }
        Localized.RefreshTree(panel);
        return panel;
    }

    private void SectionSelected(string key)
    {
        ((StackPanel)PageScrollViewer.Content).MinWidth = key == nameof(SettingsGroupDeviceSupport) ? 0 : 640;
        if (Host is null)
        {
            if (key == nameof(SettingsGroupDeviceSupport)) LoadDeviceSupport();
            else LoadSettingsContent(key);
            SetLiteMode(_liteMode);
            return;
        }

        var settings = Host.BehaviorSettings;
        var ready = _behaviorUiReady;
        _behaviorUiReady = false;
        try
        {
            switch (key)
            {
                case nameof(SettingsGroupComponents) when SettingsGroupComponents is null:
                    LoadSettingsContent(key);
                    Components.Initialize(ViewModel, Lifetime);
                    break;
                case nameof(SettingsGroupDeviceSupport):
                    LoadDeviceSupport();
                    break;
                case nameof(SettingsGroupGeneral) when SettingsGroupGeneral is null:
                    LoadSettingsContent(key);
                    SelectLanguage(AppLanguageSettings.Current);
                    _languageSelectionReady = true;
                    InitializeUiFontUi();
                    LiteModeToggle.IsOn = settings.LiteModeEnabled;
                    ThemeModePicker.SelectedIndex = (int)settings.GetThemeMode();
                    _ = RefreshKeyboardGamepadUiAsync();
                    break;
                case nameof(SettingsGroupDisplay) when SettingsGroupDisplay is null:
                    LoadSettingsContent(key);
                    SetLiteMode(_liteMode);
                    ModeNotificationToggle.IsOn = settings.ModeChangeNotificationsEnabled;
                    MacroPlaybackNotificationToggle.IsOn = settings.MacroPlaybackNotificationsEnabled;
                    LowBatteryNotificationToggle.IsOn = settings.LowBatteryNotificationsEnabled;
                    InitializeTrayMenuUi();
                    TaskbarStatusToggle.IsOn = settings.TaskbarStatusEnabled;
                    TaskbarStatusClickToggle.IsOn = settings.TaskbarStatusClickOpensApp;
                    TaskbarStatusClickToggle.IsEnabled = settings.TaskbarStatusEnabled;
                    InitializeBehaviorSettingsUi();
                    break;
                case nameof(SettingsGroupLighting) when SettingsGroupLighting is not null:
                    if (ChromaRestCard.Visibility == Visibility.Visible) RefreshChromaOfficialDllUi();
                    break;
                case nameof(SettingsGroupLighting):
                    LoadSettingsContent(key);
                    SetLiteMode(_liteMode);
                    LightingHardwareControlToggle.IsOn = settings.LightingHardwareControlDisabled;
                    ShutdownLightingToggle.IsOn = settings.TurnOffPeripheralLightingOnShutdown;
                    ShutdownLightingToggle.IsEnabled = !settings.LightingHardwareControlDisabled;
                    DisplayOffLightingToggle.IsOn = settings.TurnOffPeripheralLightingOnDisplayOff;
                    DisplayOffLightingToggle.IsEnabled = !settings.LightingHardwareControlDisabled;
                    ChromaRestToggle.IsOn = settings.ExperimentalChromaRestEnabled;
                    ChromaRestoreToggle.IsOn = settings.RestoreLightingAfterChromaSession;
                    if (ChromaRestCard.Visibility == Visibility.Visible) RefreshChromaOfficialDllUi();
                    break;
                case nameof(SettingsGroupAdvanced) when SettingsGroupAdvanced is null:
                    LoadSettingsContent(key);
                    AdvancedFeaturesToggle.IsOn = settings.AdvancedFeaturesEnabled;
                    BladePerformanceCompatibilityToggle.IsOn = settings.BladePerformanceCompatibilityEnabled;
                    break;
                case nameof(SettingsGroupAbout) when SettingsGroupAbout is null:
                    LoadSettingsContent(key);
                    InitializeUpdateControls();
                    break;
            }
        }
        finally { _behaviorUiReady = ready; }
        UpdateSectionActivity();
    }

    private void LoadDeviceSupport()
    {
        if (SettingsGroupDeviceSupport is not null) return;
        LoadSettingsContent(nameof(SettingsGroupDeviceSupport));
        DeviceSupport.Initialize(ViewModel.DevicePacks, Host is null ? null : Host.InitializePicker);
    }

    internal void UpdateChromaRestStatusTimer(bool appVisible)
    {
        _appVisible = appVisible;
        // Startup can cache a collapsed page. Allow a direct About request in this
        // navigation to select its destination before loading the default section.
        if (appVisible && Parent is not null && Visibility == Visibility.Visible && _sections is null)
            DispatcherQueue.TryEnqueue(EnsureVisibleSection);
        UpdateSectionActivity();
    }

    private bool ChromaStatusVisible => _appVisible && Visibility == Visibility.Visible &&
        _sections?.Selected == nameof(SettingsGroupLighting) && ChromaRestCard?.Visibility == Visibility.Visible;

    private void UpdateSectionActivity()
    {
        var components = _appVisible && Visibility == Visibility.Visible &&
            _sections?.Selected == nameof(SettingsGroupComponents) && Components is not null;
        if (components && !ComponentsVisible && Host is not null)
        {
            Host.DismissComponentNotice();
            RefreshComponentsIfIdle();
        }
        ComponentsVisible = components;
        var display = _appVisible && Visibility == Visibility.Visible &&
            _sections?.Selected == nameof(SettingsGroupDisplay);
        if (display && !_taskbarBatterySourcesHooked) InitializeTaskbarBatteryUi();
        else if (!display && _taskbarBatterySourcesHooked) ShutdownTaskbarBatteryUi();

        if (ChromaStatusVisible) RefreshChromaRestStatus();
        if (!ChromaStatusVisible || Host?.BehaviorSettings.ExperimentalChromaRestEnabled != true)
        {
            _chromaRestStatusTimer?.Stop();
            return;
        }
        if (_chromaRestStatusTimer is null)
        {
            _chromaRestStatusTimer = DispatcherQueue.CreateTimer();
            _chromaRestStatusTimer.Interval = TimeSpan.FromSeconds(1);
            _chromaRestStatusTimer.Tick += OnChromaRestStatusTick;
        }
        _chromaRestStatusTimer.Start();
    }
}
