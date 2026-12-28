using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Updates;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;
using OpenSynapse.Windows.Lighting;
using System.Net.Sockets;
using System.Reflection;
using Velopack;

namespace OpenSynapse.App.Views;

public sealed partial class SettingsPage : UserControl
{
    private UpdateManager _updateManager;
    private readonly DispatcherQueueTimer _chromaRestStatusTimer;
    private ChromaSourceSnapshot[]? _lastChromaSources;
    private bool _chromaSourceChangePending;
    private bool _languageSelectionReady;
    private bool _behaviorUiReady;
    private long _lastChromaFrames;
    private DateTimeOffset _lastChromaSample = DateTimeOffset.UtcNow;
    private bool _updateUiReady;
    private bool _updateBusy;
    private PageSections? _sections;
    private UpdateInfo? _availableUpdate;
    private VelopackAsset? _downloadedUpdate;

    internal MainWindow Host { get; set; } = null!;

    internal bool AutomaticUpdatesEnabled => AutomaticUpdatesToggle.IsOn;

    private static bool IsMachineWideInstall =>
        OpenSynapseServiceInstaller.IsMachineInstallPath(Environment.ProcessPath);

    private MainViewModel ViewModel => (MainViewModel)DataContext;
    private CancellationToken Lifetime => Host.LifetimeToken;

    private void CustomizeHomeClick(object sender, RoutedEventArgs e)
    {
        ViewModel.Home.BeginEdit();
        Host.RequestNavigation("overview");
    }

    public SettingsPage()
    {
        InitializeComponent();
        ThemeModePicker.SetOptions(new("ThemeModeSystem/Content", Glyph: "\uE770"),
            new("ThemeModeLight/Content", Glyph: "\uE706"), new("ThemeModeDark/Content", Glyph: "\uE708"));
        ThemeModePicker.SelectionCommitted += ThemeModeSelectionChanged;
        Loading += (_, _) => _sections ??= new PageSections((StackPanel)PageScrollViewer.Content, "SettingsGroupGeneral");
        _updateManager = new UpdateManager(
            UpdateSourceFactory.Create(AppUpdateSettings.UpdateSource));
        _chromaRestStatusTimer = DispatcherQueue.CreateTimer();
        _chromaRestStatusTimer.Interval = TimeSpan.FromSeconds(1);
        _chromaRestStatusTimer.Tick += OnChromaRestStatusTick;
    }

    internal void Initialize()
    {
        SelectLanguage(AppLanguageSettings.Current);
        _languageSelectionReady = true;
    }

    internal void InitializeBehaviorSettingsUi()
    {
        var settings = Host.BehaviorSettings;
        _behaviorUiReady = false;
        LiteModeToggle.IsOn = settings.LiteModeEnabled;
        ThemeModePicker.SelectedIndex = (int)settings.GetThemeMode();
        AdvancedFeaturesToggle.IsOn = settings.AdvancedFeaturesEnabled;
        BladePerformanceCompatibilityToggle.IsOn = settings.BladePerformanceCompatibilityEnabled;
        ModeNotificationToggle.IsOn = settings.ModeChangeNotificationsEnabled;
        MacroPlaybackNotificationToggle.IsOn = settings.MacroPlaybackNotificationsEnabled;
        LowBatteryNotificationToggle.IsOn = settings.LowBatteryNotificationsEnabled;
        InitializeNotificationOsdUi();
        TrayBatteryToggle.IsOn = settings.TrayBatteryLevelsEnabled;
        TaskbarStatusToggle.IsOn = settings.TaskbarStatusEnabled;
        TaskbarStatusClickToggle.IsOn = settings.TaskbarStatusClickOpensApp;
        TaskbarStatusClickToggle.IsEnabled = settings.TaskbarStatusEnabled;
        LightingHardwareControlToggle.IsOn = settings.LightingHardwareControlDisabled;
        ShutdownLightingToggle.IsOn = settings.TurnOffPeripheralLightingOnShutdown;
        ShutdownLightingToggle.IsEnabled = !settings.LightingHardwareControlDisabled;
        DisplayOffLightingToggle.IsOn = settings.TurnOffPeripheralLightingOnDisplayOff;
        DisplayOffLightingToggle.IsEnabled = !settings.LightingHardwareControlDisabled;
        ChromaRestCard.Visibility = settings.LightingHardwareControlDisabled
            ? Visibility.Collapsed
            : Visibility.Visible;
        PerformanceOverlayToggle.IsOn = settings.PerformanceOverlayEnabled;
        PerformanceOverlayTopmostToggle.IsOn = settings.PerformanceOverlayAlwaysOnTop;
        ChromaRestToggle.IsOn = settings.ExperimentalChromaRestEnabled;
        ViewModel.Lighting.SetChromaIntegrationEnabled(settings.ExperimentalChromaRestEnabled);
        ChromaRestoreToggle.IsOn = settings.RestoreLightingAfterChromaSession;
        RefreshChromaRestStatus();
        RefreshChromaOfficialDllUi();
        _behaviorUiReady = true;
        InitializeTaskbarBatteryUi();
        InitializeTaskbarAppearanceUi();
        _ = RefreshKeyboardGamepadUiAsync();
    }

    internal void InitializeUpdateUi()
    {
        AutomaticUpdatesToggle.IsOn = AppUpdateSettings.AutomaticUpdatesEnabled;
        UpdateSourceComboBox.SelectedIndex = (int)AppUpdateSettings.UpdateSource;
        _downloadedUpdate = _updateManager.UpdatePendingRestart;
        _updateUiReady = true;
        RefreshUpdateUiText();
    }

    internal void RefreshUpdateUiText()
    {
        if (!_updateManager.IsInstalled)
        {
            UpdateStatusText.Text = AppStrings.Text("UpdateInstallerRequired");
            CheckUpdateButton.IsEnabled = false;
            AutomaticUpdatesToggle.IsEnabled = false;
            UpdateSourceComboBox.IsEnabled = false;
            UpdateActionButton.Visibility = Visibility.Collapsed;
            return;
        }

        CheckUpdateButton.IsEnabled = !_updateBusy;
        UpdateSourceComboBox.IsEnabled = !_updateBusy && _downloadedUpdate is null;
        if (_downloadedUpdate is not null)
        {
            UpdateStatusText.Text = IsMachineWideInstall
                ? AppStrings.FormatText("UpdateReadyElevated", _downloadedUpdate.Version)
                : AppStrings.FormatText("UpdateReady", _downloadedUpdate.Version);
            UpdateActionButton.Content = AppStrings.Text("Text_8EA990FD");
            UpdateActionButton.Visibility = Visibility.Visible;
            UpdateActionButton.IsEnabled = !_updateBusy;
            return;
        }

        if (_availableUpdate is not null)
        {
            UpdateStatusText.Text = AppStrings.FormatText("UpdateAvailable",
                _availableUpdate.TargetFullRelease.Version);
            UpdateActionButton.Content = AppStrings.Text("Text_B7E1FDB9");
            UpdateActionButton.Visibility = Visibility.Visible;
            UpdateActionButton.IsEnabled = !_updateBusy;
            return;
        }

        var currentVersion = _updateManager.CurrentVersion?.ToString() ??
            Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "--";
        UpdateStatusText.Text = AppStrings.FormatText("CurrentVersion",
            currentVersion);
        UpdateActionButton.Visibility = Visibility.Collapsed;
    }

    internal void UpdateChromaRestStatusTimer(bool appVisible)
    {
        if (appVisible && Visibility == Visibility.Visible)
        {
            _chromaRestStatusTimer.Start();
        }
        else
        {
            _chromaRestStatusTimer.Stop();
        }
    }

    internal void Shutdown()
    {
        _chromaRestStatusTimer.Stop();
        _chromaRestStatusTimer.Tick -= OnChromaRestStatusTick;
        ShutdownTaskbarBatteryUi();
        ShutdownTaskbarAppearanceUi();
    }

    internal async Task CheckForUpdatesAsync(bool downloadAutomatically)
    {
        if (_updateBusy || !_updateManager.IsInstalled)
        {
            return;
        }

        SetUpdateBusy(true, AppStrings.Text("Text_68AA1281"));
        try
        {
            _availableUpdate = await _updateManager.CheckForUpdatesAsync();
            AppUpdateSettings.MarkCheckCompleted();
            if (_availableUpdate is null)
            {
                UpdateStatusText.Text = AppStrings.Text("Text_98A8DE82");
                UpdateActionButton.Visibility = Visibility.Collapsed;
            }
            else if (downloadAutomatically)
            {
                UpdateStatusText.Text = AppStrings.Text("Text_07BF2232");
                await DownloadUpdateAsync();
            }

            SetUpdateBusy(false);
            if (_availableUpdate is not null || _downloadedUpdate is not null)
            {
                RefreshUpdateUiText();
            }
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            UpdateStatusText.Text = AppStrings.FormatText("UpdateCheckFailed",
                exception.Message);
        }
        finally
        {
            SetUpdateBusy(false);
        }
    }

    private void LanguageSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_languageSelectionReady ||
            sender is not ComboBox { SelectedItem: ComboBoxItem { Tag: string language } } ||
            language == AppLanguageSettings.Current)
        {
            return;
        }

        try
        {
            var comboSelections = CaptureComboBoxSelections();
            _languageSelectionReady = false;
            AppLanguageSettings.Save(language);
            AppStrings.Reset();
            ViewModel.RefreshLocalization();
            Host.RefreshLocalizationAfterLanguageChange();
            _lastChromaSources = null;
            RefreshChromaRestStatus();
            RefreshUpdateUiText();
            SelectLanguage(language);
            RestoreComboBoxSelections(comboSelections);
            RefreshTaskbarAppearanceUi();
            var behaviorReady = _behaviorUiReady;
            _behaviorUiReady = false;
            InitializeNotificationOsdUi();
            _behaviorUiReady = behaviorReady;
            _languageSelectionReady = true;
        }
        catch (Exception exception)
        {
            _languageSelectionReady = false;
            SelectLanguage(AppLanguageSettings.Current);
            _languageSelectionReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("LanguageSettingError",
                exception.Message));
        }
    }

    private void ShowIntroductionClick(object sender, RoutedEventArgs e) => Host.ShowIntroduction();

    internal void ShowAbout()
    {
        _sections ??= new PageSections((StackPanel)PageScrollViewer.Content, "SettingsGroupGeneral");
        _sections.Select("SettingsGroupAbout");
        PageScrollViewer.ChangeView(null, 0, null);
    }

    internal void RefreshAboutLocalization() => AboutContent.RefreshLocalization();

    private List<(ComboBox ComboBox, int SelectedIndex)> CaptureComboBoxSelections()
    {
        var selections = new List<(ComboBox, int)>();
        CaptureComboBoxSelections(Host.RootLayoutElement, selections);
        return selections;
    }

    private void CaptureComboBoxSelections(
        DependencyObject element,
        ICollection<(ComboBox ComboBox, int SelectedIndex)> selections)
    {
        if (element is ComboBox comboBox && comboBox != AppLanguageComboBox && comboBox.SelectedIndex >= 0)
        {
            selections.Add((comboBox, comboBox.SelectedIndex));
        }

        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(element); index++)
        {
            CaptureComboBoxSelections(VisualTreeHelper.GetChild(element, index), selections);
        }
    }

    private static void RestoreComboBoxSelections(
        IEnumerable<(ComboBox ComboBox, int SelectedIndex)> selections)
    {
        foreach (var (comboBox, selectedIndex) in selections)
        {
            if (selectedIndex < comboBox.Items.Count)
            {
                comboBox.SelectedIndex = selectedIndex;
            }
        }
    }

    private void SelectLanguage(string language)
    {
        AppLanguageComboBox.SelectedItem = AppLanguageComboBox.Items
            .OfType<ComboBoxItem>()
            .FirstOrDefault(item => StringComparer.Ordinal.Equals(item.Tag as string, language)) ??
            AppLanguageComboBox.Items[0];
        Host.RefreshLightingPresetOptions();
    }

    private void RefreshChromaRestStatus()
    {
        RefreshChromaSources();
        if (!Host.BehaviorSettings.ExperimentalChromaRestEnabled)
        {
            ChromaRestStatusText.Text = AppStrings.Text("ChromaRestStatusDisabled");
            return;
        }

        var snapshot = Host.GetChromaRestSnapshot?.Invoke() ?? default;
        if (!snapshot.IsRunning)
        {
            ChromaRestStatusText.Text = AppStrings.Text("ChromaRestStatusUnavailable");
            return;
        }

        var endpoint = "127.0.0.1:54235";
        var now = DateTimeOffset.UtcNow;
        var elapsed = Math.Max((now - _lastChromaSample).TotalSeconds, 0.001);
        var framesPerSecond = Math.Max(0, snapshot.FramesAccepted - _lastChromaFrames) / elapsed;
        _lastChromaFrames = snapshot.FramesAccepted;
        _lastChromaSample = now;
        ChromaRestStatusText.Text = snapshot.ActiveSessionTitle is { Length: > 0 } title
            ? AppStrings.FormatText("ChromaRestStatusSession", endpoint, title, framesPerSecond, snapshot.FramesSkipped)
            : AppStrings.FormatText("ChromaRestStatusReady", endpoint);
    }

    private void RefreshChromaOfficialDllUi()
    {
        ChromaOfficialDllSection.Visibility = ChromaBrokerLauncher.IsOfficialDllInstalled
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void ChromaOfficialDllClick(object sender, RoutedEventArgs e)
    {
        ChromaOfficialDllButton.IsEnabled = false;
        ChromaOfficialDllButton.Content = AppStrings.Text("ChromaOfficialDllInstalling");
        ChromaOfficialDllStatusText.Visibility = Visibility.Collapsed;
        try
        {
            var viaService = await OpenSynapseServiceClient
                .TryInstallChromaDllAsync(Lifetime);
            var outcome = viaService switch
            {
                true => ChromaOfficialDllInstallOutcome.Installed,
                false => ChromaOfficialDllInstallOutcome.WriteFailed,
                null => await ChromaOfficialDllInstaller.InstallAsync(Lifetime),
            };
            if (outcome == ChromaOfficialDllInstallOutcome.Installed)
            {
                ChromaOfficialDllSection.Visibility = Visibility.Collapsed;
                return;
            }

            Localized.Refresh(ChromaOfficialDllButton);
            ShowChromaOfficialDllStatus(AppStrings.Text(outcome switch
            {
                ChromaOfficialDllInstallOutcome.Cancelled => "ChromaOfficialDllCancelled",
                ChromaOfficialDllInstallOutcome.DownloadFailed => "ChromaOfficialDllDownloadFailed",
                ChromaOfficialDllInstallOutcome.VerificationFailed =>
                    "ChromaOfficialDllVerificationFailed",
                _ => "ChromaOfficialDllFailed",
            }));
        }
        catch (OperationCanceledException)
        {
            Localized.Refresh(ChromaOfficialDllButton);
        }
        finally
        {
            ChromaOfficialDllButton.IsEnabled = true;
        }
    }

    private void ShowChromaOfficialDllStatus(string text)
    {
        ChromaOfficialDllStatusText.Text = text;
        ChromaOfficialDllStatusText.Visibility = Visibility.Visible;
    }

    private void RefreshChromaSources()
    {
        ChromaSourceSection.Visibility = Host.BehaviorSettings.ExperimentalChromaRestEnabled
            ? Visibility.Visible : Visibility.Collapsed;
        if (_chromaSourceChangePending) return;
        var sources = (Host.GetChromaRestSnapshot?.Invoke().Sources ?? [])
            .Concat(Host.BehaviorSettings.ChromaBlockedSources.Select(title => new ChromaSourceSnapshot(title, false, false, false)))
            .DistinctBy(source => source.Title, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(source => source.Active)
            .ThenBy(source => source.Title, StringComparer.OrdinalIgnoreCase).ToArray();
        if (_lastChromaSources?.SequenceEqual(sources) == true) return;
        _lastChromaSources = sources;
        ChromaSourcesPanel.Children.Clear();
        ChromaSourcesEmptyText.Visibility = sources.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var source in sources)
        {
            var row = new Grid { ColumnSpacing = 16 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = source.Title, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(new TextBlock
            {
                Text = AppStrings.Text(!source.Allowed ? "ChromaSourceBlocked" : source.Active
                    ? "ChromaSourceActive" : source.Connected ? "ChromaSourceConnected" : "ChromaSourceOffline"),
                FontSize = 12,
                Foreground = (Brush)Application.Current.Resources["MutedBrush"],
            });
            row.Children.Add(text);
            var toggle = new ToggleSwitch
            {
                IsOn = source.Allowed, OnContent = string.Empty, OffContent = string.Empty,
                MinWidth = 44, VerticalAlignment = VerticalAlignment.Center,
                IsEnabled = Host.SetChromaSourceAllowed is not null,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle,
                AppStrings.FormatText("ChromaSourceAllowName", source.Title));
            toggle.Toggled += async (_, _) =>
            {
                _chromaSourceChangePending = true;
                ChromaRestToggle.IsEnabled = false;
                foreach (var control in ChromaSourcesPanel.Children.OfType<Grid>()
                    .SelectMany(grid => grid.Children.OfType<ToggleSwitch>())) control.IsEnabled = false;
                try
                {
                    if (Host.SetChromaSourceAllowed is not null)
                        await Host.SetChromaSourceAllowed(source.Title, toggle.IsOn);
                }
                catch (Exception exception)
                {
                    ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
                }
                finally
                {
                    _chromaSourceChangePending = false;
                    ChromaRestToggle.IsEnabled = true;
                    _lastChromaSources = null;
                    RefreshChromaRestStatus();
                }
            };
            Grid.SetColumn(toggle, 1);
            row.Children.Add(toggle);
            ChromaSourcesPanel.Children.Add(row);
        }
    }

    private void LowBatteryNotificationToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.LowBatteryNotificationsEnabled;
        try
        {
            settings.LowBatteryNotificationsEnabled = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.LowBatteryNotificationsEnabled = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void MacroPlaybackNotificationToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle) return;
        var settings = Host.BehaviorSettings;
        var previous = settings.MacroPlaybackNotificationsEnabled;
        try
        {
            settings.MacroPlaybackNotificationsEnabled = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.MacroPlaybackNotificationsEnabled = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void OnChromaRestStatusTick(DispatcherQueueTimer sender, object args) =>
        RefreshChromaRestStatus();

    private async void ChromaRestToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle)
        {
            return;
        }

        var settings = Host.BehaviorSettings;
        var previous = settings.ExperimentalChromaRestEnabled;
        toggle.IsEnabled = false;
        var saved = false;
        try
        {
            settings.ExperimentalChromaRestEnabled = toggle.IsOn;
            settings.Save();
            saved = true;
            ViewModel.Lighting.SetChromaIntegrationEnabled(toggle.IsOn);
            if (Host.SetChromaRestEnabled is not null)
            {
                await Host.SetChromaRestEnabled(toggle.IsOn);
            }
            RefreshChromaRestStatus();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or SocketException or System.Security.SecurityException)
        {
            if (!saved)
            {
                settings.ExperimentalChromaRestEnabled = previous;
                ViewModel.Lighting.SetChromaIntegrationEnabled(previous);
                _behaviorUiReady = false;
                toggle.IsOn = previous;
                _behaviorUiReady = true;
            }
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
        finally
        {
            toggle.IsEnabled = true;
            RefreshChromaRestStatus();
        }
    }

    private void ThemeModeSelectionChanged(object? sender, EventArgs e)
    {
        if (!_behaviorUiReady) return;
        var selected = ThemeModePicker.SelectedIndex switch
        {
            (int)AppThemeMode.Light => AppThemeMode.Light,
            (int)AppThemeMode.Dark => AppThemeMode.Dark,
            _ => AppThemeMode.System,
        };
        var settings = Host.BehaviorSettings;
        var previous = settings.GetThemeMode();
        if (selected == previous)
        {
            return;
        }

        try
        {
            settings.SetThemeMode(selected);
            settings.Save();
            AppThemeService.SetTheme(selected);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.SetThemeMode(previous);
            ThemeModePicker.SelectedIndex = (int)previous;
            AppThemeService.SetTheme(previous);
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError",
                exception.Message));
        }
    }
    private void ChromaRestoreToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle)
        {
            return;
        }

        var settings = Host.BehaviorSettings;
        var previous = settings.RestoreLightingAfterChromaSession;
        try
        {
            settings.RestoreLightingAfterChromaSession = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.RestoreLightingAfterChromaSession = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError", exception.Message));
        }
    }

    private void ModeNotificationToggled(object sender, RoutedEventArgs e)
    {
        if (!_behaviorUiReady || sender is not ToggleSwitch toggle)
        {
            return;
        }

        var settings = Host.BehaviorSettings;
        var previous = settings.ModeChangeNotificationsEnabled;
        try
        {
            settings.ModeChangeNotificationsEnabled = toggle.IsOn;
            settings.Save();
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.Security.SecurityException)
        {
            settings.ModeChangeNotificationsEnabled = previous;
            _behaviorUiReady = false;
            toggle.IsOn = previous;
            _behaviorUiReady = true;
            ViewModel.ReportApplicationError(AppStrings.FormatText("BehaviorSettingError",
                exception.Message));
        }
    }

    private async void StartupToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.IsOn != ViewModel.Profiles.IsStartupEnabled)
        {
            await ViewModel.Profiles.SetStartupEnabledAsync(toggle.IsOn, Lifetime);
        }
    }

    private async void SilentStartupToggled(object sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch toggle && toggle.IsOn != ViewModel.Profiles.IsSilentStartupEnabled)
        {
            await ViewModel.Profiles.SetSilentStartupEnabledAsync(toggle.IsOn, Lifetime);
        }
    }

    private async void AutomaticUpdatesToggled(object sender, RoutedEventArgs e)
    {
        if (!_updateUiReady || sender is not ToggleSwitch toggle)
        {
            return;
        }

        try
        {
            AppUpdateSettings.AutomaticUpdatesEnabled = toggle.IsOn;
            if (toggle.IsOn && _updateManager.IsInstalled && _availableUpdate is null && _downloadedUpdate is null)
            {
                await CheckForUpdatesAsync(downloadAutomatically: false);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            System.Security.SecurityException)
        {
            _updateUiReady = false;
            toggle.IsOn = AppUpdateSettings.AutomaticUpdatesEnabled;
            _updateUiReady = true;
            UpdateStatusText.Text = AppStrings.FormatText("UpdateSettingError",
                exception.Message);
        }
    }

    private async void UpdateSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_updateUiReady ||
            sender is not ComboBox { SelectedIndex: >= 0 } combo)
        {
            return;
        }

        var preference = (UpdateSourcePreference)combo.SelectedIndex;
        if (preference == AppUpdateSettings.UpdateSource)
        {
            return;
        }

        try
        {
            AppUpdateSettings.UpdateSource = preference;
            _updateManager = new UpdateManager(
                UpdateSourceFactory.Create(preference));
            _availableUpdate = null;
            _downloadedUpdate = _updateManager.UpdatePendingRestart;
            RefreshUpdateUiText();
            if (AutomaticUpdatesEnabled && _updateManager.IsInstalled)
            {
                await CheckForUpdatesAsync(downloadAutomatically: false);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or
            System.Security.SecurityException)
        {
            _updateUiReady = false;
            combo.SelectedIndex = (int)AppUpdateSettings.UpdateSource;
            _updateUiReady = true;
            UpdateStatusText.Text = AppStrings.FormatText(
                "UpdateSettingError",
                exception.Message);
        }
    }

    private async void CheckForUpdatesClick(object sender, RoutedEventArgs e) =>
        await CheckForUpdatesAsync(AutomaticUpdatesToggle.IsOn);

    private async void UpdateActionClick(object sender, RoutedEventArgs e)
    {
        if (_updateBusy)
        {
            return;
        }

        if (_downloadedUpdate is null)
        {
            await DownloadUpdateFromUiAsync();
            return;
        }

        await ApplyDownloadedUpdateAsync();
    }

    private async Task DownloadUpdateAsync()
    {
        if (_availableUpdate is null)
        {
            return;
        }

        UpdateProgressBar.Visibility = Visibility.Visible;
        UpdateProgressBar.Value = 0;
        await _updateManager.DownloadUpdatesAsync(
            _availableUpdate,
            progress => DispatcherQueue.TryEnqueue(() => UpdateProgressBar.Value = progress),
            Lifetime);
        _downloadedUpdate = _availableUpdate.TargetFullRelease;
        _availableUpdate = null;
        UpdateProgressBar.Visibility = Visibility.Collapsed;
    }

    private void SetUpdateBusy(bool busy, string? status = null)
    {
        _updateBusy = busy;
        CheckUpdateButton.IsEnabled = !busy && _updateManager.IsInstalled;
        UpdateActionButton.IsEnabled = !busy;
        AutomaticUpdatesToggle.IsEnabled = !busy;
        UpdateSourceComboBox.IsEnabled = !busy && _downloadedUpdate is null;
        if (status is not null)
        {
            UpdateStatusText.Text = status;
        }
        if (!busy)
        {
            UpdateProgressBar.Visibility = Visibility.Collapsed;
        }
    }
}
