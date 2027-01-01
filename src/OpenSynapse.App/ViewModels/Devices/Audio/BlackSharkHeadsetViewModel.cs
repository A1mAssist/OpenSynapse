using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BlackSharkHeadsetViewModel : INotifyPropertyChanged
{
    private static readonly BlackSharkAncMode[] AncModes =
        [BlackSharkAncMode.Off, BlackSharkAncMode.Anc, BlackSharkAncMode.Ambient];

    private readonly BlackSharkHeadsetConnection _connection;
    private readonly Action<string>? _diagnostic;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private bool _isBusy;
    private readonly SemaphoreSlim _operations = new(1, 1);
    private Task? _loading;
    private string _errorText = string.Empty;
    private string _operationStatusText = string.Empty;
    private string? _serial;
    private int? _batteryPercent;
    private bool? _charging;
    private bool _hasBattery;
    private bool _hasCharging;
    private bool _hasSidetone;
    private bool _hasThx;
    private bool _hasAnc;
    private bool _hasGameChat;
    private bool? _linkConnected;
    private double _sidetoneLevel;
    private bool _thxEnabled;
    private int _selectedAncModeIndex;
    private double _ancLevel = 1;
    private double _gameChatBalance = 10;

    public BlackSharkHeadsetViewModel(
        BlackSharkHeadsetConnection connection,
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null)
    {
        _connection = connection;
        _diagnostic = diagnostic;
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        OpenService = token => BlackSharkHeadsetService.OpenAsync(connection, diagnostic, token);
    }

    internal Func<CancellationToken, Task<BlackSharkHeadsetService>> OpenService { get; init; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name => _connection.Name;
    public string CategoryText => AppStrings.Text("BlackSharkHeadsetCategory");
    public string Identity => $"VID_1532 / PID_{_connection.ProductId:X4}";
    public string DevicePath => _connection.DevicePath;
    internal bool NeedsHardwareRefresh { get; private set; } = true;
    public string StatusText => _linkConnected is false
        ? AppStrings.Text("BlackSharkStatusReceiverOnly")
        : AppStrings.Text("BlackSharkStatusConnected");
    public int ProtocolTotalCount =>
        6 + (HasSpeakerEq ? 1 : 0) + (SupportsMicEq ? 1 : 0) + (SupportsHyperSpeed ? 1 : 0);
    public int ProtocolAvailableCount =>
        (_hasBattery ? 1 : 0) +
        (_hasCharging ? 1 : 0) +
        (_hasSidetone ? 1 : 0) +
        (_hasThx ? 1 : 0) +
        (_hasAnc ? 1 : 0) +
        (_hasGameChat ? 1 : 0) +
        (_eqSlots.Length > 0 ? 1 : 0) +
        (_hasMicEq ? 1 : 0) +
        (_hasHyperSpeed ? 1 : 0);
    public string CapabilityText =>
        AppStrings.FormatText("ProtocolAvailableCount", ProtocolAvailableCount, ProtocolTotalCount);
    public string? Serial { get => _serial; private set => SetField(ref _serial, value); }
    public Visibility SerialVisibility => string.IsNullOrWhiteSpace(Serial)
        ? Visibility.Collapsed
        : Visibility.Visible;

    public string BatteryText => _batteryPercent is int battery ? $"{battery}%" : "--";
    public int? BatteryPercent => _batteryPercent;
    public string ChargingText => _charging switch
    {
        true => AppStrings.Text("BlackSharkCharging"),
        false => AppStrings.Text("BlackSharkNotCharging"),
        _ => "--",
    };

    public double SidetoneLevel
    {
        get => _sidetoneLevel;
        set
        {
            if (!SetField(ref _sidetoneLevel, Math.Clamp(value, 0, 15))) return;
            OnPropertyChanged(nameof(SidetoneText));
        }
    }

    public string SidetoneText => _hasSidetone ? $"{Math.Round(SidetoneLevel)} / 15" : "--";

    public bool ThxEnabled
    {
        get => _thxEnabled;
        set => SetField(ref _thxEnabled, value);
    }

    public IReadOnlyList<string> AncModeOptions =>
    [
        AppStrings.Text("BlackSharkAncOff"),
        AppStrings.Text("BlackSharkAncOn"),
        AppStrings.Text("BlackSharkAncAmbient"),
    ];

    public int SelectedAncModeIndex
    {
        get => _selectedAncModeIndex;
        set
        {
            var normalized = Math.Clamp(value, 0, AncModes.Length - 1);
            if (!SetField(ref _selectedAncModeIndex, normalized)) return;
            OnPropertyChanged(nameof(AncLevelVisibility));
        }
    }

    public double AncLevel
    {
        get => _ancLevel;
        set => SetField(ref _ancLevel, Math.Clamp(value, 1, 4));
    }

    public Visibility AncLevelVisibility =>
        _selectedAncModeIndex == 1 ? Visibility.Visible : Visibility.Collapsed;

    public double GameChatBalance
    {
        get => _gameChatBalance;
        set
        {
            if (!SetField(ref _gameChatBalance, Math.Clamp(value, 0, 20))) return;
            OnPropertyChanged(nameof(GameChatBalanceText));
        }
    }

    public string GameChatBalanceText => _hasGameChat ? $"{Math.Round(GameChatBalance)} / 20" : "--";

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            NotifyEditAvailability();
        }
    }

    public bool CanEdit => !IsBusy;
    public bool CanEditSidetone => CanEdit && _hasSidetone;
    public bool CanEditAnc => CanEdit && _hasAnc;
    public bool CanEditGameChat => CanEdit && _hasGameChat;
    public bool CanEditThx => CanEdit && _hasThx && !_thxBusy;
    public string ErrorText { get => _errorText; private set => SetField(ref _errorText, value); }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string OperationStatusText
    {
        get => _operationStatusText;
        private set
        {
            if (SetField(ref _operationStatusText, value))
            {
                OnPropertyChanged(nameof(OperationStatusVisibility));
            }
        }
    }

    public Visibility OperationStatusVisibility =>
        string.IsNullOrWhiteSpace(OperationStatusText) ? Visibility.Collapsed : Visibility.Visible;

    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        _loading is { IsCompleted: false } ? _loading : _loading = LoadCoreAsync(null, cancellationToken);

    private async Task LoadCoreAsync(PowerSourceKind? replayPower, CancellationToken cancellationToken)
    {
        await _operations.WaitAsync(cancellationToken);
        StartOperation();
        try
        {
            await using var service = await OpenService(cancellationToken);
            var state = await service.ReadStateAsync(cancellationToken);
            Serial = state.HasHardwareResponse ? await service.ReadProfileSerialAsync(cancellationToken) : null;
            if (replayPower is { } power && state.HasHardwareResponse)
            {
                NeedsHardwareRefresh = false;
                await ApplyPersistedProfileAsync(service, power, cancellationToken);
                state = await service.ReadStateAsync(cancellationToken);
            }
            ApplyState(state);
            if (!state.HasHardwareResponse)
            {
                NeedsHardwareRefresh = true;
                AddReadError(state.LinkConnected is false
                    ? AppStrings.Text("BlackSharkLinkDisconnected")
                    : AppStrings.Text("BlackSharkReadFailed"));
            }
            await ReadPlaybackIntoUiAsync(service, state.HasHardwareResponse, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ApplyState(new(null, null, null, null, null, null, null));
            ShowThxPlayback(null);
            NeedsHardwareRefresh = true;
            AddReadError(exception.Message);
        }
        finally
        {
            EndOperation();
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }
    }

    private string ProfileDeviceKey => _connection.GetProfileDeviceKey(Serial);

    [NotProfileScoped]
    public Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default) => LoadCoreAsync(powerSource, cancellationToken);

    [NotProfileScoped]
    private async Task ApplyPersistedProfileAsync(
        BlackSharkHeadsetService service,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        if (_getProfile?.Invoke() is not { } document)
        {
            return;
        }

        if (_saveProfile is not null && !await _connection.MigrateLegacyProfileAsync(document, ProfileDeviceKey, _saveProfile, cancellationToken))
        {
            ErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
            NeedsHardwareRefresh = true;
            return;
        }
        var descriptor = new DeviceDescriptor(
            ProfileDeviceKey,
            Name,
            0x1532,
            _connection.ProductId,
            DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation,
            91,
            1,
            2,
            "blackshark",
            DeviceCategory.Headset);
        var applier = new HeadsetPeripheralProfileApplier(
            resolveBlackShark: (_, _) => Task.FromResult<BlackSharkHeadsetService?>(service));
        var result = await applier.ApplyAsync(
            new DeviceProfileApplyContext(
                document,
                descriptor,
                powerSource,
                ProfileResolver.ResolveWithDeviceKey(document, descriptor, powerSource, descriptor.Id)),
            cancellationToken);
        if (result.Status == ProfileDeviceApplyStatus.Failed)
        {
            NeedsHardwareRefresh = true;
            ErrorText = string.Join("; ", result.Items.Where(item => item.Error is not null).Select(item => item.Error).Distinct());
            _diagnostic?.Invoke($"BlackShark profile apply failed: {ErrorText}");
        }
    }

    [ProfileSetting("headset.sidetone", DeviceCategory.Headset, powerScoped: true)]
    public Task SetSidetoneAsync(CancellationToken cancellationToken = default) =>
        !CanEditSidetone ? Task.CompletedTask : RunWriteAsync(async (service, token) =>
        {
            var previous = await service.ReadStateAsync(token);
            var desired = (int)Math.Round(SidetoneLevel);
            await service.SetSidetoneAsync(desired, token);
            if (!await PersistHeadsetAsync(headset => headset.SideTone = desired, token))
            {
                if (previous.Sidetone is { } old)
                {
                    await service.SetSidetoneAsync(old, token);
                    SidetoneLevel = old;
                }

                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }
        }, cancellationToken);

    [ProfileSetting("headset.thx", DeviceCategory.Headset, powerScoped: true)]
    public async Task SetThxAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEditThx) return;
        var desired = ThxEnabled;
        if (HasSpeakerEq)
        {
            await ApplySpeakerChangeAsync(new(), desired, (headset, output) =>
                headset.ThxEnabled = output.Thx!.State!.SpatialEnabled, cancellationToken);
            return;
        }
        await RunWriteAsync(async (service, token) =>
        {
            var previous = await service.ReadThxAsync(token);
            try
            {
                await service.SetThxAsync(desired, token);
                if (!await PersistHeadsetAsync(headset => headset.ThxEnabled = desired, token))
                    throw new InvalidOperationException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }
            catch
            {
                if (previous.State is { } old)
                    await service.SetThxAsync(old.SpatialEnabled, CancellationToken.None);
                throw;
            }
            finally { await ReadPlaybackIntoUiAsync(service, false, CancellationToken.None); }
        }, cancellationToken);
    }

    [ProfileSetting("headset.anc", DeviceCategory.Headset, powerScoped: true)]
    public Task SetAncAsync(CancellationToken cancellationToken = default) =>
        !CanEditAnc ? Task.CompletedTask : RunWriteAsync(async (service, token) =>
        {
            var previous = await service.ReadStateAsync(token);
            var mode = AncModes[SelectedAncModeIndex];
            var level = (int)Math.Round(AncLevel);
            await service.SetAncAsync(mode, level, token);
            if (!await PersistHeadsetAsync(
                    headset =>
                    {
                        headset.AncEnabled = mode != BlackSharkAncMode.Off;
                        headset.AncModeIndex = SelectedAncModeIndex;
                        headset.AncLevel = level;
                    },
                    token))
            {
                if (previous.AncMode is { } old)
                {
                    await service.SetAncAsync(old, previous.AncLevel ?? 1, token);
                    SelectedAncModeIndex = Array.IndexOf(AncModes, old);
                    AncLevel = previous.AncLevel ?? AncLevel;
                }

                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }
        }, cancellationToken);

    [ProfileSetting("headset.game-chat", DeviceCategory.Headset, powerScoped: true)]
    public Task SetGameChatAsync(CancellationToken cancellationToken = default) =>
        !CanEditGameChat ? Task.CompletedTask : RunWriteAsync(async (service, token) =>
        {
            var previous = await service.ReadStateAsync(token);
            var desired = (int)Math.Round(GameChatBalance);
            await service.SetGameChatAsync(desired, token);
            if (!await PersistHeadsetAsync(headset => headset.GameChatBalance = desired, token))
            {
                if (previous.GameChatBalance is { } old)
                {
                    await service.SetGameChatAsync(old, token);
                    GameChatBalance = old;
                }

                throw new InvalidOperationException(
                    AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }
        }, cancellationToken);

    private Task<bool> PersistHeadsetAsync(
        Action<HeadsetProfileSettings> mutate,
        CancellationToken cancellationToken)
    {
        if (_getProfile?.Invoke() is not { } document || _saveProfile is null) return Task.FromResult(true);
        var key = ProfileDeviceKey;
        // The first edit after a read-only refresh must carry the old entry into the same save.
        return _connection.MigrateLegacyProfileAsync(document, key,
            token => HeadsetProfilePersistence.SaveAsync(document, _saveProfile, key, mutate, token),
            cancellationToken, saveWhenUnchanged: true);
    }

    public void RefreshLocalization()
    {
        SpeakerEqSlots = _eqSlots.Select(EqSlotLabel).ToArray();
        OnPropertyChanged(string.Empty);
    }

    private async Task RunWriteAsync(
        Func<BlackSharkHeadsetService, CancellationToken, Task> write,
        CancellationToken cancellationToken)
    {
        if (!BeginOperation()) return;
        var opened = false;
        try
        {
            await using var service = await OpenService(cancellationToken);
            opened = true;
            await write(service, cancellationToken);
            if (!HasError) OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (!opened)
            {
                ApplyState(new(null, null, null, null, null, null, null));
                ShowThxPlayback(null);
                NeedsHardwareRefresh = true;
            }
            ErrorText = HasError ? $"{exception.Message}; {ErrorText}" : exception.Message;
        }
        finally
        {
            EndOperation();
        }
    }

    private void ApplyState(BlackSharkHeadsetState state)
    {
        if (!state.HasHardwareResponse && _eqSlots.Length > 0) ShowEqSlots([]);
        _batteryPercent = state.BatteryPercent;
        _charging = state.Charging;
        _hasBattery = state.BatteryPercent is not null;
        _hasCharging = state.Charging is not null;
        var readFailures = new List<string>();
        void Keep(ref bool known, bool present, string labelKey)
        {
            if (known && !present) readFailures.Add(AppStrings.Text(labelKey));
            known |= present;
        }
        Keep(ref _hasSidetone, state.Sidetone is not null, "BlackSharkSidetoneTitle");
        Keep(ref _hasAnc, state.AncMode is not null && state.AncLevel is not null,
            "BlackSharkAncTitle");
        Keep(ref _hasGameChat, state.GameChatBalance is not null, "BlackSharkGameChatTitle");
        if (readFailures.Count > 0)
        {
            AddReadError(AppStrings.FormatText(
                "RazerHeadsetReadFailedDetail", string.Join(", ", readFailures)));
        }
        _linkConnected = state.LinkConnected;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(BatteryText));
        OnPropertyChanged(nameof(BatteryPercent));
        OnPropertyChanged(nameof(ChargingText));

        if (state.Sidetone is byte sidetone) SidetoneLevel = sidetone;
        if (state.Thx is bool thx) { ThxEnabled = thx; _hasThx = true; }
        if (state.AncMode is BlackSharkAncMode mode)
        {
            SelectedAncModeIndex = Array.IndexOf(AncModes, mode);
        }
        if (state.AncLevel is int ancLevel) AncLevel = ancLevel;
        if (state.GameChatBalance is int balance) GameChatBalance = balance;
        ApplyMicEqState(state);
        ApplyHyperSpeedState(state);
        OnPropertyChanged(nameof(SidetoneText));
        OnPropertyChanged(nameof(GameChatBalanceText));
        NotifyEditAvailability();
    }

    private void NotifyEditAvailability()
    {
        OnPropertyChanged(nameof(CanSelectSpeakerEq));
        OnPropertyChanged(nameof(CanEditSpeakerEq));
        OnPropertyChanged(nameof(CanEditSidetone));
        OnPropertyChanged(nameof(CanEditAnc));
        OnPropertyChanged(nameof(CanEditGameChat));
        OnPropertyChanged(nameof(CanEditThx));
        NotifyMicEqEditAvailability();
    }

    private bool BeginOperation()
    {
        if (!_operations.Wait(0)) return false;
        StartOperation();
        return true;
    }

    private void StartOperation()
    {
        ErrorText = string.Empty;
        OperationStatusText = string.Empty;
        IsBusy = true;
    }

    private void EndOperation()
    {
        IsBusy = false;
        _operations.Release();
    }

    private void AddReadError(string message) => ErrorText = HasError ? $"{ErrorText}; {message}" : message;

    private static bool IsExpectedException(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or ArgumentOutOfRangeException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        if (propertyName == nameof(ErrorText)) OnPropertyChanged(nameof(HasError));
        if (propertyName == nameof(Serial)) OnPropertyChanged(nameof(SerialVisibility));
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
