using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Owns the host-side button behavior and editable mapping for one Monitor
/// Stand Chroma (0F59/0F5A). It is created for every connected stand so the
/// physical button works even while its Chroma page is not selected.
/// </summary>
public sealed class MonitorStandButtonViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly RazerChromaDeviceConnection _connection;
    private readonly Action<string>? _diagnostic;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly Func<string>? _deviceKeyProvider;
    private readonly Func<IReadOnlyList<MonitorStandMacroOption>>? _getMacros;
    private readonly Func<string, CancellationToken, Task<bool>>? _playMacro;
    private readonly Action<string> _launchApplication;
    private readonly IRazerHeadsetLightingService _lighting;
    private readonly RazerMonitorStandLightingActions _lightingActions;
    private readonly MonitorStandButtonStateMachine _presses;
    private readonly SemaphoreSlim _actionGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Action<Action>? _postToUi;
    private string _deviceKey;
    private bool _identityLoaded;
    private bool _identityLogged;
    private bool _isBusy;
    private bool _isDisposed;
    private PowerSourceKind _activePowerSource = PowerSourceKind.Unknown;
    private string _errorText = string.Empty;
    private string _statusText = string.Empty;
    private int _selectedActionIndex;
    private int _selectedMacroIndex = -1;
    private string _applicationPath = string.Empty;
    private IReadOnlyList<string> _macroOptionLabels = [];
    private IReadOnlyList<MonitorStandMacroOption> _macroOptions = [];
    private MonitorStandProfileSettings _settings = RazerMonitorStandDefaults.Normalize(null);

    internal MonitorStandButtonViewModel(
        RazerChromaDeviceConnection connection,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null,
        Func<string>? deviceKeyProvider = null,
        Func<IRazerHeadsetLightingService>? lightingFactory = null,
        Func<IReadOnlyList<MonitorStandMacroOption>>? getMacros = null,
        Func<string, CancellationToken, Task<bool>>? playMacro = null,
        Action<string>? launchApplication = null,
        TimeSpan? longPressDuration = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Action<Action>? postToUi = null)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _diagnostic = diagnostic;
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        _deviceKeyProvider = deviceKeyProvider;
        _getMacros = getMacros;
        _playMacro = playMacro;
        _launchApplication = launchApplication ?? LaunchApplicationDefault;
        _postToUi = postToUi;
        _deviceKey = $"1532:{connection.ProductId:X4}";
        _lighting = lightingFactory?.Invoke() ??
            new RazerChromaStandardService(
                new RazerFeatureTransport(),
                connection.DevicePath,
                TimeSpan.FromMilliseconds(20),
                diagnostic,
                connection.Channel,
                connection.ProductId);
        _lightingActions = new RazerMonitorStandLightingActions(_lighting);
        _presses = new MonitorStandButtonStateMachine(longPressDuration, delay);
        _presses.Triggered += OnPressTriggered;
        _presses.Faulted += exception =>
            _diagnostic?.Invoke($"Monitor stand button state: {exception.Message}");
        ActionOptions =
        [
            AppStrings.Text("AccessoryMonitorStandActionDefault"),
            AppStrings.Text("AccessoryMonitorStandActionMacro"),
            AppStrings.Text("AccessoryMonitorStandActionApplication"),
        ];
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ushort ProductId => _connection.ProductId;
    public string Name => _connection.Name;
    public string ButtonName => AppStrings.Text("AccessoryMonitorStandButton");
    public IReadOnlyList<string> ActionOptions { get; }
    public IReadOnlyList<string> MacroOptions
    {
        get => _macroOptionLabels;
        private set
        {
            _macroOptionLabels = value;
            OnPropertyChanged();
        }
    }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
        }
    }
    public bool CanEdit => !IsBusy && !_isDisposed;
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!SetField(ref _errorText, value)) return;
            OnPropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }

    public int SelectedActionIndex
    {
        get => _selectedActionIndex;
        set
        {
            if (!SetField(ref _selectedActionIndex, Math.Clamp(value, 0, 2))) return;
            OnPropertyChanged(nameof(ShowMacroPicker));
            OnPropertyChanged(nameof(ShowApplicationPath));
        }
    }

    public bool ShowMacroPicker => SelectedActionIndex == 1;
    public bool ShowApplicationPath => SelectedActionIndex == 2;

    public int SelectedMacroIndex
    {
        get => _selectedMacroIndex;
        set => SetField(
            ref _selectedMacroIndex,
            Math.Clamp(value, -1, Math.Max(-1, _macroOptions.Count - 1)));
    }

    public string ApplicationPath
    {
        get => _applicationPath;
        set => SetField(ref _applicationPath, value ?? string.Empty);
    }

    internal string DeviceKey => _deviceKey;

    internal bool MatchesInstance(string? instanceId) =>
        string.IsNullOrWhiteSpace(_connection.InstanceId) ||
        string.IsNullOrWhiteSpace(instanceId) ||
        StringComparer.OrdinalIgnoreCase.Equals(_connection.InstanceId, instanceId);

    internal bool HandleInput(MacroInput input, bool isDown, bool isCancellation)
    {
        if (_isDisposed ||
            input.Kind != MacroInputKind.RazerKey ||
            input.DeviceId != ProductId ||
            input.RazerKeyCode != RazerMonitorStandDefaults.ButtonKeyCode ||
            !MatchesInstance(input.InstanceId))
        {
            return false;
        }

        if (isCancellation) _presses.Cancel();
        else if (isDown) _presses.KeyDown();
        else _presses.KeyUp();
        return true;
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (_isDisposed) return;
        await EnsureIdentityAsync(cancellationToken);
        RefreshMacroOptions();
        if (_getProfile?.Invoke() is null)
        {
            ApplySettingsToUi(_settings);
        }
        else
        {
            ApplyProfile(_activePowerSource);
        }
    }

    [NotProfileScoped]
    internal async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_isDisposed) return;
        _activePowerSource = powerSource;
        await EnsureIdentityAsync(cancellationToken);
        RefreshMacroOptions();
        ApplyProfile(powerSource);
    }

    [ProfileSetting("monitorstand.button", DeviceCategory.Accessory)]
    internal async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy || _isDisposed) return;
        IsBusy = true;
        ErrorText = string.Empty;
        StatusText = string.Empty;
        var previous = _settings;
        try
        {
            var action = SelectedActionIndex switch
            {
                1 => "Macro",
                2 => "Application",
                _ => "Default",
            };
            string? macroId = null;
            string? applicationPath = null;
            if (action == "Macro")
            {
                if (SelectedMacroIndex < 0 || SelectedMacroIndex >= _macroOptions.Count)
                {
                    ErrorText = AppStrings.Text("AccessoryMonitorStandMacroRequired");
                    return;
                }
                macroId = _macroOptions[SelectedMacroIndex].Id;
            }
            else if (action == "Application")
            {
                applicationPath = ApplicationPath.Trim();
                if (string.IsNullOrWhiteSpace(applicationPath))
                {
                    ErrorText = AppStrings.Text("AccessoryMonitorStandApplicationRequired");
                    return;
                }
                if (!IsValidApplicationPath(applicationPath))
                {
                    ErrorText = AppStrings.Text("AccessoryMonitorStandApplicationInvalid");
                    return;
                }
            }

            var target = RazerMonitorStandDefaults.Normalize(new MonitorStandProfileSettings
            {
                ShortPressAction = action,
                MacroId = macroId,
                ApplicationPath = applicationPath,
            });
            if (!await PeripheralProfileStore.SaveAsync(
                    _getProfile?.Invoke(),
                    _saveProfile,
                    _deviceKey,
                    device => device.MonitorStand = RazerMonitorStandDefaults.Normalize(target),
                    cancellationToken))
            {
                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }

            _settings = target;
            ApplySettingsToUi(target);
            StatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ApplySettingsToUi(previous);
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task EnsureIdentityAsync(CancellationToken cancellationToken)
    {
        if (_identityLoaded) return;
        if (!string.IsNullOrWhiteSpace(_connection.InstanceId) && !_identityLogged)
        {
            _identityLogged = true;
            _diagnostic?.Invoke(
                $"monitor stand identity pid={ProductId:X4} instance={_connection.InstanceId}");
        }
        try
        {
            var state = await _lighting.ReadStateAsync(cancellationToken);
            if (!string.IsNullOrWhiteSpace(state.SerialNumber))
            {
                _deviceKey = state.SerialNumber.Trim();
            }
            else if (!string.IsNullOrWhiteSpace(_deviceKeyProvider?.Invoke()))
            {
                _deviceKey = _deviceKeyProvider();
            }
            _identityLoaded = true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Monitor stand identity read failed: {exception.Message}");
        }
    }

    private void RefreshMacroOptions()
    {
        var macros = (_getMacros?.Invoke() ?? [])
            .Where(option => option.Enabled && !string.IsNullOrWhiteSpace(option.Id))
            .ToArray();
        var selectedId = _macroOptions.Count > 0 &&
            SelectedMacroIndex >= 0 && SelectedMacroIndex < _macroOptions.Count
                ? _macroOptions[SelectedMacroIndex].Id
                : _settings.MacroId;
        _macroOptions = macros;
        MacroOptions = macros.Select(option =>
            string.IsNullOrWhiteSpace(option.Name) ? option.Id : option.Name).ToArray();
        _selectedMacroIndex = selectedId is null
            ? -1
            : Array.FindIndex(macros, option =>
                StringComparer.OrdinalIgnoreCase.Equals(option.Id, selectedId));
        OnPropertyChanged(nameof(SelectedMacroIndex));
    }

    private void ApplyProfile(PowerSourceKind powerSource)
    {
        if (_getProfile?.Invoke() is not { } document) return;
        try
        {
            var descriptor = new DeviceDescriptor(
                _connection.DevicePath,
                _connection.Name,
                0x1532,
                _connection.ProductId,
                DeviceAccessState.Available,
                DeviceCapabilityState.PendingValidation,
                91,
                1,
                2,
                "chroma",
                DeviceCategory.Accessory,
                _connection.InstanceId);
            var resolved = ProfileResolver.ResolveWithDeviceKey(
                document, descriptor, powerSource, _deviceKey).MonitorStand;
            _settings = RazerMonitorStandDefaults.Normalize(resolved);
            ApplySettingsToUi(_settings);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Monitor stand profile resolve failed: {exception.Message}");
        }
    }

    private void ApplySettingsToUi(MonitorStandProfileSettings settings)
    {
        var normalized = RazerMonitorStandDefaults.Normalize(settings);
        _settings = normalized;
        _selectedActionIndex = normalized.ShortPressAction switch
        {
            "Macro" => 1,
            "Application" => 2,
            _ => 0,
        };
        _applicationPath = normalized.ApplicationPath ?? string.Empty;
        _selectedMacroIndex = normalized.MacroId is null
            ? -1
            : _macroOptions.ToList().FindIndex(option =>
                StringComparer.OrdinalIgnoreCase.Equals(option.Id, normalized.MacroId));
        if (_selectedActionIndex == 1 && _selectedMacroIndex < 0 &&
            normalized.MacroId is not null)
        {
            // Keep the saved id visible even if the macro is temporarily absent/disabled.
            var labels = _macroOptionLabels.ToList();
            var options = _macroOptions.ToList();
            options.Add(new MonitorStandMacroOption(
                normalized.MacroId, normalized.MacroId, true));
            labels.Add(normalized.MacroId);
            _macroOptions = options;
            MacroOptions = labels;
            _selectedMacroIndex = options.Count - 1;
        }
        OnPropertyChanged(string.Empty);
    }

    private void OnPressTriggered(MonitorStandButtonPress press)
    {
        if (_isDisposed) return;
        var token = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            var entered = false;
            try
            {
                await _actionGate.WaitAsync(token).ConfigureAwait(false);
                entered = true;
                if (_isDisposed) return;
                if (press == MonitorStandButtonPress.Long)
                {
                    await _lightingActions.BrightnessToggleAsync(token).ConfigureAwait(false);
                    PostStatus(null, AppStrings.Text("AccessoryMonitorStandActionApplied"));
                    return;
                }
                await ExecuteShortPressAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"Monitor stand button action failed: {exception.Message}");
                PostStatus(exception.Message, string.Empty);
            }
            finally
            {
                if (entered) _actionGate.Release();
            }
        });
    }

    private async Task ExecuteShortPressAsync(CancellationToken cancellationToken)
    {
        var settings = _settings;
        switch (settings.ShortPressAction)
        {
            case "Macro":
                if (_playMacro is null || string.IsNullOrWhiteSpace(settings.MacroId))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("AccessoryMonitorStandMacroUnavailable"));
                }
                if (!await _playMacro(settings.MacroId, cancellationToken).ConfigureAwait(false))
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("AccessoryMonitorStandMacroUnavailable"));
                }
                break;
            case "Application":
                var path = settings.ApplicationPath;
                if (string.IsNullOrWhiteSpace(path) ||
                    !Path.IsPathFullyQualified(path) ||
                    (!File.Exists(path) && !Directory.Exists(path)))
                {
                    throw new FileNotFoundException(
                        AppStrings.Text("AccessoryMonitorStandApplicationNotFound"), path);
                }
                _launchApplication(path);
                break;
            default:
                await _lightingActions.CycleQuickEffectAsync(cancellationToken).ConfigureAwait(false);
                break;
        }
        PostStatus(null, AppStrings.Text("AccessoryMonitorStandActionApplied"));
    }

    private static void LaunchApplicationDefault(string path)
    {
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = true,
            WorkingDirectory = Directory.Exists(path)
                ? path
                : Path.GetDirectoryName(path) ?? string.Empty,
        };
        using var process = Process.Start(info) ??
            throw new InvalidOperationException(
                AppStrings.Text("AccessoryMonitorStandApplicationNotFound"));
    }

    private void PostStatus(string? error, string status)
    {
        if (_isDisposed) return;

        void Apply()
        {
            if (_isDisposed) return;
            if (error is not null) ErrorText = error;
            else ErrorText = string.Empty;
            StatusText = status;
        }
        if (_postToUi is null) Apply();
        else _postToUi(Apply);
    }

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        _presses.Dispose();
        _lifetime.Cancel();
        await _actionGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _lightingActions.Dispose();
        }
        finally
        {
            _actionGate.Release();
        }
    }

    private static bool IsValidApplicationPath(string path)
    {
        if (path.Length is 0 or > 2048 || !Path.IsPathFullyQualified(path))
        {
            return false;
        }
        if (path.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
        {
            return false;
        }
        try
        {
            _ = Path.GetFullPath(path);
            return true;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException or OperationCanceledException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
