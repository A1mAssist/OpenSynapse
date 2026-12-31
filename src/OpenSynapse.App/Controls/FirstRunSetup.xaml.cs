using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Controls;

public sealed partial class FirstRunSetup : ContentDialog
{
    private enum Step { Welcome, Devices, Components, Preferences, Complete }
    private readonly MainWindow _window;
    private readonly CancellationToken _token;
    private MainViewModel Model => _window.ViewModel;
    private Step _step;
    private bool _saving;
    private bool _checkingDevices;
    private HashSet<string>? _scannedDevices;
    internal bool StartTour => Guide.IsChecked == true;
#if DEBUG
    internal static FirstRunSetup? Active { get; private set; }
#endif

    internal FirstRunSetup(MainWindow window, CancellationToken token)
    {
        _window = window;
        _token = token;
        InitializeComponent();
        XamlRoot = window.RootLayoutElement.XamlRoot;
        RequestedTheme = AppThemeService.IsLightTheme ? ElementTheme.Light : ElementTheme.Dark;
        Resources["ContentDialogMaxWidth"] = 608d;
        Body.Width = Math.Clamp(XamlRoot.Size.Width - 100, 260, 552);
        Picker.Initialize(Model, token, UpdateButtons, Math.Clamp(XamlRoot.Size.Height - 380, 120, 330));
        AppThemeService.ConfigurePicker(Theme, window.BehaviorSettings);
        Startup.IsEnabled = Model.Profiles.CanSetStartup;
        Startup.IsOn = Model.Profiles.IsStartupEnabled;
        Silent.IsEnabled = Model.Profiles.CanSetSilentStartup;
        Silent.IsOn = Model.Profiles.IsSilentStartupEnabled;
        Opened += (_, _) => Model.PropertyChanged += OnDevicesChanged;
        Closed += (_, _) => Model.PropertyChanged -= OnDevicesChanged;
#if DEBUG
        Opened += (_, _) => Active = this;
        Closed += (_, _) => Active = null;
#endif
        Closing += (_, args) => args.Cancel = !_token.IsCancellationRequested && (_saving || Picker.IsInstalling);
        ShowStep(Step.Welcome);
    }

    private void ShowStep(Step step)
    {
        _step = step;
        Title = AppStrings.Text("Setup" + step);
        Progress.Value = (int)step + 1;
        StepNumber.Text = $"{Progress.Value} / {Progress.Maximum}";
        Error.Visibility = Visibility.Collapsed;
        Welcome.Visibility = Visible(Step.Welcome);
        Devices.Visibility = Visible(Step.Devices);
        Waiting.Visibility = Picker.Visibility = Visibility.Collapsed;
        Preferences.Visibility = Visible(Step.Preferences);
        Complete.Visibility = Visible(Step.Complete);
        if (step == Step.Devices) ShowDevices();
        if (step == Step.Components) ShowComponents();
        UpdateButtons();
        Visibility Visible(Step current) => current == step ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateButtons()
    {
        var install = _step == Step.Components ? Picker.InstallLabel : null;
        PrimaryButtonText = install ?? AppStrings.Text(_step switch
        {
            Step.Preferences => "SetupSave",
            Step.Complete => "Text_1E13BD21",
            _ => "Text_10C83C81",
        });
        SecondaryButtonText = _step is Step.Welcome or Step.Complete ? "" : AppStrings.Text("Loc_870B386A8A/Content");
        CloseButtonText = _step switch
        {
            Step.Welcome => AppStrings.Text("SetupSkipAll"),
            Step.Preferences => AppStrings.Text("SetupSkip"),
            Step.Components when install is not null => AppStrings.Text("SetupSkip"),
            _ => "",
        };
        IsPrimaryButtonEnabled = IsSecondaryButtonEnabled = !Picker.IsInstalling && !_saving;
    }

    private async void ContinueClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_step == Step.Complete) return;
        args.Cancel = true;
        if (_saving || Picker.IsInstalling) return;
        try
        {
            if (_step == Step.Components && Picker.InstallLabel is not null)
            {
                await Picker.InstallSelectedAsync();
                return;
            }
            if (_step == Step.Preferences && !await SavePreferencesAsync()) return;
            if (!_token.IsCancellationRequested) ShowStep(_step + 1);
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error) { ShowError(error.Message); }
    }

    private void BackClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        args.Cancel = true;
        if (_step > Step.Welcome && !_saving && !Picker.IsInstalling) ShowStep(_step - 1);
    }

    private void SkipClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_step is Step.Welcome or Step.Complete) return;
        args.Cancel = true;
        if (!_saving && !Picker.IsInstalling) ShowStep(_step + 1);
    }

    private void OnDevicesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is not (nameof(Model.ConnectedDevices) or nameof(Model.CanRefresh))) return;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_token.IsCancellationRequested) return;
            if (_step == Step.Devices) ShowDevices();
            if (_step == Step.Components) ShowComponents();
        });
    }

    private void ShowComponents()
    {
        if (_scannedDevices is null && (!Model.CanRefresh || _checkingDevices))
        {
            Waiting.Visibility = Visibility.Visible;
            return;
        }
        Waiting.Visibility = Visibility.Collapsed;
        Picker.Visibility = Visibility.Visible;
        if (!Model.CanRefresh || Picker.HasSelectionOrResults) return;
        var devices = Model.ConnectedDevices.Select(d => MainViewModel.DeviceSourceIdentity(d.Source, d.Name));
        if (_scannedDevices?.SetEquals(devices) == true) return;
        _scannedDevices = devices.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _ = Picker.RefreshAsync();
    }

    private void ShowDevices()
    {
        var devices = Model.ConnectedDevices;
        var scanning = !Model.CanRefresh || _checkingDevices;
        DeviceList.ItemsSource = devices;
        RefreshDevices.IsEnabled = !scanning;
        DiscoveryStatus.Text = scanning ? AppStrings.Text("LaunchScanningDevices") : devices.Count == 0
            ? AppStrings.Text("SetupNoDevices") : AppStrings.FormatText("SetupDeviceCount", devices.Count);
    }

    private async void RefreshClick(object sender, RoutedEventArgs args)
    {
        _checkingDevices = true;
        ShowDevices();
        try { await Model.Refresh.RefreshDevicesAsync(_token); }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception error) { ShowError(error.Message); }
        finally
        {
            _checkingDevices = false;
            if (!_token.IsCancellationRequested && _step == Step.Devices) ShowDevices();
            if (!_token.IsCancellationRequested && _step == Step.Components) ShowComponents();
        }
    }

    private void StartupToggled(object sender, RoutedEventArgs args)
    {
        if (Silent is null) return;
        Silent.IsEnabled = Startup.IsEnabled && Startup.IsOn;
        if (!Startup.IsOn) Silent.IsOn = false;
    }

    private async Task<bool> SavePreferencesAsync()
    {
        _saving = true;
        Theme.IsEnabled = Startup.IsEnabled = Silent.IsEnabled = false;
        UpdateButtons();
        try
        {
            var profiles = Model.Profiles;
            if (profiles.CanSetStartup && (profiles.IsStartupEnabled != Startup.IsOn || profiles.IsSilentStartupEnabled != Silent.IsOn))
            {
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(_token);
                budget.CancelAfter(TimeSpan.FromSeconds(4));
                if (!await profiles.SetStartupPreferencesAsync(Startup.IsOn, Silent.IsOn, budget.Token))
                {
                    ShowError(budget.IsCancellationRequested ? AppStrings.Text("SetupBusy") : profiles.ProfileStatusText);
                    return false;
                }
            }
            AppThemeService.SaveSelection(Theme, _window.BehaviorSettings);
            RequestedTheme = AppThemeService.IsLightTheme ? ElementTheme.Light : ElementTheme.Dark;
            return true;
        }
        finally
        {
            _saving = false;
            Theme.IsEnabled = true;
            Startup.IsEnabled = Model.Profiles.CanSetStartup;
            Silent.IsEnabled = Startup.IsEnabled && Startup.IsOn;
            UpdateButtons();
        }
    }

    private void ShowError(string message)
    {
        if (_token.IsCancellationRequested) return;
        Error.Text = message;
        Error.Visibility = Visibility.Visible;
    }
}
