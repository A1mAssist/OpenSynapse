using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Product workspace for the standalone Razer IoT (030C, 030D..0317) and
/// ASRock Chroma (030A) transports. It never participates in ordinary HID
/// discovery; devices only enter these collections after real transport
/// discovery and all writes stay behind the platform readiness checks.
/// </summary>
public sealed class RazerIotWorkspace : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly Action<string>? _diagnostic;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private readonly Action? _refreshDeviceUi;
    private readonly Func<RazerIotService> _createIotService;
    private readonly Func<RazerASRockService> _createAsRockService;
    private readonly TimeSpan _scanTimeout;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly object _initGate = new();
    private readonly CancellationTokenSource _lifetime = new();

    private RazerIotService? _iotService;
    private RazerASRockService? _asRockService;
    private RazerIotAvailability _iotAvailability = RazerIotAvailability.NotInitialized;
    private RazerASRockAvailability _asRockAvailability = RazerASRockAvailability.NotInitialized;
    private string? _iotScanError;
    private bool _iotScanCompleted;
    private bool _scanAttempted;
    private bool _scanning;
    private bool _disposed;
    private int _disposeState;
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();

    internal RazerIotWorkspace(
        Action<string>? diagnostic = null,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfile = null,
        Action? refreshDeviceUi = null,
        Func<RazerIotService>? iotServiceFactory = null,
        Func<RazerASRockService>? asRockServiceFactory = null,
        TimeSpan? scanTimeout = null)
    {
        _diagnostic = diagnostic;
        _getProfile = getProfile;
        _saveProfile = saveProfile;
        _refreshDeviceUi = refreshDeviceUi;
        _createIotService = iotServiceFactory
            ?? (() => new RazerIotService(diagnostic: diagnostic));
        _createAsRockService = asRockServiceFactory
            ?? (() => new RazerASRockService(diagnostic));
        _scanTimeout = scanTimeout ?? TimeSpan.FromMilliseconds(800);
        if (_scanTimeout <= TimeSpan.Zero || _scanTimeout > TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(scanTimeout));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static IReadOnlyList<ushort> SupportedProductIds { get; } =
        RazerIotCatalog.All
            .Select(product => product.ProductId)
            .Append(RazerASRockBoardCatalog.ProductId)
            .ToArray();

    public static bool SupportsProduct(ushort productId) =>
        RazerIotCatalog.TryGet(productId, out _) ||
        productId == RazerASRockBoardCatalog.ProductId;

    public ObservableCollection<RazerIotDeviceRowViewModel> IotDevices { get; } = [];
    public ObservableCollection<RazerIotDeviceRowViewModel> ConnectedIotDevices { get; } = [];
    public ObservableCollection<RazerASRockChannelViewModel> AsRockChannels { get; } = [];

    public RazerIotAvailability IotAvailability
    {
        get => _iotAvailability;
        private set
        {
            _iotAvailability = value;
            OnPropertyChanged();
            NotifyState();
        }
    }

    public RazerASRockAvailability AsRockAvailability
    {
        get => _asRockAvailability;
        private set
        {
            _asRockAvailability = value;
            OnPropertyChanged();
            NotifyState();
        }
    }

    public bool IsScanning => _scanning;
    public bool CanScan => !_scanning && !_disposed;
    public bool HasScanned => _scanAttempted;
    public bool HasIotDevices => IotDevices.Count > 0;
    public bool HasConnectedIotDevices => ConnectedIotDevices.Count > 0;
    public bool HasAsRock => AsRockChannels.Count > 0;
    public bool HasDevices => HasIotDevices || HasAsRock;
    public bool HasManagedDevices => HasConnectedIotDevices || HasAsRock;
    public bool IotDiscoveryEmpty =>
        _iotScanCompleted && _iotAvailability.IsReady && IotDevices.Count == 0;
    public bool IsEmptyResult =>
        _iotScanCompleted && IotDevices.Count == 0 && AsRockChannels.Count == 0;
    public bool IsIotUnavailable => IsReadinessUnavailable(_iotAvailability.Readiness);
    public bool IsAsRockUnavailable => _asRockAvailability.Status is
        RazerASRockStatus.NativeMissing or RazerASRockStatus.NativeLoadFailed or
        RazerASRockStatus.ServiceUnavailable or RazerASRockStatus.UnsupportedMainboard or
        RazerASRockStatus.BoardQueryFailed or RazerASRockStatus.InitializeFailed or
        RazerASRockStatus.DeviceInitFailed or RazerASRockStatus.UnsupportedEdition or
        RazerASRockStatus.NativeFailure;

    public string TitleText => RazerIotText.Get(
        "RazerIotPanelTitle", "Razer IoT & ASRock Chroma");
    public string ScanButtonText => _scanning
        ? RazerIotText.Get("RazerIotScanning", "Scanning…")
        : RazerIotText.Get("RazerIotScan", "Scan");
    public string IotDevicesTitle => RazerIotText.Get(
        "RazerIotDevicesTitle", "Razer IoT devices");
    public string ConnectedIotTitle => RazerIotText.Get(
        "RazerIotConnectedDevicesTitle", "Connected Razer IoT lighting");
    public string AsRockTitle => RazerIotText.Get(
        "RazerIotAsRockTitle", "ASRock Chroma (030A)");
    public string AsRockRollbackNotice => RazerIotText.Get(
        "RazerIotAsRockRollbackNotice",
        "ASRock Chroma has no hardware readback. Restore uses the saved profile or the last confirmed session state, not an arbitrary previous hardware state.");
    public string AsRockNoSavedText => RazerIotText.Get(
        "RazerIotAsRockNoSaved", "No hardware readback");

    public string IotStatusText
    {
        get
        {
            if (_scanning) return RazerIotText.Get(
                "RazerIotIotStatusScanning", "Scanning the local network for supported Razer IoT devices…");
            if (!string.IsNullOrWhiteSpace(_iotScanError))
                return RazerIotText.Format(
                    "RazerIotIotScanFailed", "Razer IoT discovery failed: {0}", _iotScanError);
            if (_iotAvailability.Readiness == RazerIotReadiness.NotInitialized)
                return RazerIotText.Get(
                    "RazerIotIotStatusNotChecked", "Razer IoT has not been checked yet. Select Scan.");
            if (!_iotAvailability.IsReady)
            {
                return _iotAvailability.Readiness switch
                {
                    RazerIotReadiness.NativeMissing => RazerIotText.Get(
                        "RazerIotIotNativeMissing",
                        "Razer IoT native library (IoTNative.dll) is not installed. Install the required Razer components and retry."),
                    RazerIotReadiness.NativeLoadFailed => RazerIotText.Get(
                        "RazerIotIotNativeLoadFailed", "Razer IoT native library could not be loaded."),
                    RazerIotReadiness.CallbackRegistrationFailed => RazerIotText.Get(
                        "RazerIotIotCallbackFailed", "Razer IoT event callback registration failed."),
                    _ => RazerIotText.Get(
                        "RazerIotIotInitFailed", "Razer IoT transport initialization failed."),
                };
            }
            return IotDiscoveryEmpty
                ? RazerIotText.Get(
                    "RazerIotIotStatusEmpty",
                    "No supported Razer IoT devices were found on the local network.")
                : RazerIotText.Get(
                    "RazerIotIotStatusReady", "Razer IoT transport is available.");
        }
    }

    public string IotStatusDetail => _iotScanError ?? _iotAvailability.Message ?? string.Empty;

    public string AsRockStatusText
    {
        get
        {
            if (_scanning && _asRockAvailability.Status == RazerASRockStatus.NotInitialized)
                return RazerIotText.Get("RazerIotScanning", "Scanning…");
            var status = _asRockAvailability.Status;
            if (status == RazerASRockStatus.NotInitialized)
                return RazerIotText.Get(
                    "RazerIotAsRockNotChecked",
                    "ASRock Chroma has not been checked yet. Select Scan.");
            return status switch
            {
                RazerASRockStatus.Ready => RazerIotText.Format(
                    "RazerIotAsRockReady", "ASRock Chroma is ready on {0}.",
                    _asRockAvailability.BoardProduct ?? "ASRock Taichi Razer Edition"),
                RazerASRockStatus.NativeMissing => RazerIotText.Get(
                    "RazerIotAsRockNativeMissing",
                    "RzASRock.dll was not found. Install the required Razer components; OpenSynapse does not install it."),
                RazerASRockStatus.NativeLoadFailed => RazerIotText.Get(
                    "RazerIotAsRockNativeLoadFailed", "RzASRock.dll could not be loaded."),
                RazerASRockStatus.ServiceUnavailable => RazerIotText.Get(
                    "RazerIotAsRockServiceUnavailable",
                    "Razer's background service (RzDLLService) is not running. Start it and retry; OpenSynapse does not launch it."),
                RazerASRockStatus.UnsupportedMainboard => RazerIotText.Format(
                    "RazerIotAsRockUnsupportedBoard",
                    "This mainboard is not a supported ASRock Taichi Razer Edition ({0}).",
                    _asRockAvailability.BoardProduct ?? "unknown"),
                RazerASRockStatus.BoardQueryFailed => RazerIotText.Format(
                    "RazerIotAsRockBoardQueryFailed",
                    "Could not identify the mainboard: {0}",
                    _asRockAvailability.Message ?? "unknown error"),
                RazerASRockStatus.UnsupportedEdition => RazerIotText.Get(
                    "RazerIotAsRockEditionFailed",
                    "The installed Razer Edition driver does not match this mainboard."),
                _ => RazerIotText.Format(
                    "RazerIotAsRockInitFailed",
                    "ASRock Chroma initialization failed ({0}).", status),
            };
        }
    }

    public string AsRockStatusDetail =>
        _asRockAvailability.Status is RazerASRockStatus.Ready or RazerASRockStatus.NotInitialized
            ? string.Empty
            : _asRockAvailability.Message ?? string.Empty;

    public void RefreshLocalization()
    {
        foreach (var row in IotDevices) row.RefreshLocalization();
        foreach (var channel in AsRockChannels) channel.RefreshLocalization();
        OnPropertyChanged(string.Empty);
    }

    /// <summary>Initializes transport availability without starting discovery or launching any service.</summary>
    public Task EnsureInitializedAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        cancellationToken.ThrowIfCancellationRequested();
        EnsurePlatformsInitialized();
        NotifyState();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Initializes the two transports and performs one bounded discovery pass.
    /// Empty discovery is a successful state, not a fabricated error device.
    /// </summary>
    public async Task ScanAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!await _scanGate.WaitAsync(0, cancellationToken).ConfigureAwait(true))
            return;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        _scanning = true;
        _iotScanCompleted = false;
        _iotScanError = null;
        NotifyState();
        try
        {
            EnsurePlatformsInitialized();
            var scanSucceeded = false;
            if (_iotService is not null && _iotAvailability.IsReady)
            {
                try
                {
                    var devices = await _iotService.DiscoverAsync(_scanTimeout, linked.Token)
                        .ConfigureAwait(true);
                    await SyncIotDevicesAsync(devices, linked.Token).ConfigureAwait(true);
                    scanSucceeded = true;
                }
                catch (OperationCanceledException) when (linked.IsCancellationRequested)
                {
                    if (!_disposed && cancellationToken.IsCancellationRequested) throw;
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _iotScanError = exception.Message;
                    _diagnostic?.Invoke($"Razer IoT discovery failed: {exception.Message}");
                }
            }

            _iotScanCompleted = scanSucceeded;
            _scanAttempted = true;
        }
        finally
        {
            _scanning = false;
            _scanGate.Release();
            if (!_disposed) NotifyState();
        }
    }

    public async Task<bool> ConnectIotAsync(
        RazerIotDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        ThrowIfDisposed();
        if (!IotDevices.Contains(row) || row.IsConnected || row.IsConnecting) return false;
        if (_iotService is null || !_iotAvailability.IsReady)
        {
            row.SetProbeFailure(IotStatusText);
            NotifyState();
            return false;
        }

        row.BeginConnect();
        NotifyState();
        try
        {
            await _iotService.ConnectAsync(row.Device, cancellationToken).ConfigureAwait(true);
            var region = await _iotService.GetRegionInfoAsync(row.Device, cancellationToken).ConfigureAwait(true);
            var effectIds = await _iotService.GetEffectIdsAsync(row.Device, cancellationToken).ConfigureAwait(true);
            if (effectIds.RegionId != region.RegionId)
            {
                throw new InvalidDataException(
                    $"Effect list region 0x{effectIds.RegionId:X2} does not match reported region 0x{region.RegionId:X2}.");
            }

            var effect = await _iotService.GetEffectAsync(row.Device, cancellationToken).ConfigureAwait(true);
            if (effect.RegionId != region.RegionId)
            {
                throw new InvalidDataException(
                    $"Effect state region 0x{effect.RegionId:X2} does not match reported region 0x{region.RegionId:X2}.");
            }

            var brightness = await _iotService.GetBrightnessAsync(
                row.Device, effect.ProfileId, region.RegionId, cancellationToken).ConfigureAwait(true);
            var firmware = await _iotService.GetFirmwareVersionAsync(row.Device, cancellationToken)
                .ConfigureAwait(true);
            var serial = await _iotService.GetSerialNumberAsync(row.Device, cancellationToken)
                .ConfigureAwait(true);

            row.SetDetails(region, effectIds.EffectIds, brightness.Percent, effect, firmware, serial);
            row.SetConnected(true);
            row.ClearError();
            if (!ConnectedIotDevices.Contains(row)) ConnectedIotDevices.Add(row);
            NotifyState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await DisconnectBestEffortAsync(row.Device).ConfigureAwait(true);
            ConnectedIotDevices.Remove(row);
            row.SetProbeFailure(RazerIotText.Get("RazerIotNotConnected", "Not connected"));
            NotifyState();
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            await DisconnectBestEffortAsync(row.Device).ConfigureAwait(true);
            ConnectedIotDevices.Remove(row);
            row.SetProbeFailure(exception.Message);
            _diagnostic?.Invoke($"Razer IoT connect/probe {row.ProductId:X4} failed: {exception.Message}");
            NotifyState();
            return false;
        }

        if (_getProfile is not null)
        {
            try
            {
                var saved = RazerIotProfileStore.LoadIot(_getProfile(), row.DeviceKey);
                if (saved is not null)
                    await ApplySavedIotSettingsAsync(row, saved, cancellationToken).ConfigureAwait(true);
            }
            catch (InvalidDataException exception)
            {
                row.SetError(exception.Message);
                NotifyState();
            }
        }

        return true;
    }

    public async Task<bool> DisconnectIotAsync(
        RazerIotDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        ThrowIfDisposed();
        if (!row.IsConnected || _iotService is null) return false;
        try
        {
            await _iotService.DisconnectAsync(row.Device, cancellationToken).ConfigureAwait(true);
            row.SetConnected(false);
            row.ClearError();
            ConnectedIotDevices.Remove(row);
            NotifyState();
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            row.SetError(exception.Message);
            _diagnostic?.Invoke($"Razer IoT disconnect failed: {exception.Message}");
            NotifyState();
            return false;
        }
    }

    /// <summary>Applies the row's editable effect, colour and brightness and saves the active profile.</summary>
    [ProfileSetting("razeriot.lighting", DeviceCategory.Accessory)]
    public async Task<bool> ApplyIotSettingsAsync(
        RazerIotDeviceRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        ThrowIfDisposed();
        if (!ValidateConnectedIotRow(row, out var before, out var region))
            return false;

        var effectId = row.SelectedEffectId;
        var colors = BuildEditableColors(row, before.Effect, effectId);
        var targetEffect = new RazerIotEffectState(
            before.Effect.ProfileId,
            region.RegionId,
            effectId,
            before.Effect.Flags,
            before.Effect.Rate,
            colors);
        var targetBrightness = checked((int)Math.Round(
            row.BrightnessPercent, MidpointRounding.AwayFromZero));
        var effectChanged = !SameEffect(before.Effect, targetEffect);
        var brightnessChanged = before.Brightness != targetBrightness;
        return await ApplyIotHardwareAsync(
            row,
            before,
            targetEffect,
            targetBrightness,
            applyEffect: effectChanged,
            applyBrightness: brightnessChanged,
            persist: true,
            cancellationToken).ConfigureAwait(true);
    }

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (_getProfile is null) return;
        ProfileDocument document;
        try
        {
            document = _getProfile();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Razer IoT profile read failed: {exception.Message}");
            return;
        }

        foreach (var row in ConnectedIotDevices.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var saved = RazerIotProfileStore.LoadIot(document, row.DeviceKey);
                if (saved is not null)
                    await ApplySavedIotSettingsAsync(row, saved, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                row.SetError(exception.Message);
                _diagnostic?.Invoke($"Razer IoT profile apply {row.DeviceKey} failed: {exception.Message}");
            }
        }

        if (_asRockService is not null && _asRockAvailability.IsReady)
        {
            try
            {
                var settings = RazerIotProfileStore.LoadAsRock(document);
                if (settings is not null)
                    await ApplyAsRockSettingsCoreAsync(settings, cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"ASRock Chroma profile apply failed: {exception.Message}");
            }
        }

        NotifyState();
    }

    /// <summary>Applies one ASRock channel from the editor and saves only that channel to the active profile.</summary>
    [ProfileSetting("razerasrock.lighting", DeviceCategory.Accessory)]
    public async Task<bool> ApplyAsRockChannelAsync(
        RazerASRockChannelViewModel channel,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(channel);
        ThrowIfDisposed();
        if (_asRockService is null || !_asRockAvailability.IsReady || !AsRockChannels.Contains(channel))
            return false;

        var before = channel.SnapshotApplied();
        var desired = channel.SnapshotDesired();
        var applyBrightness = desired.BrightnessPercent != before.BrightnessPercent;
        var applyEffect = !SameAsRockEffect(before, desired);
        channel.ErrorText = string.Empty;
        if (!await ApplyAsRockHardwareAsync(
                channel,
                before,
                desired,
                applyBrightness,
                applyEffect,
                cancellationToken).ConfigureAwait(true))
        {
            return false;
        }

        string? saveError;
        try
        {
            saveError = await SaveAsRockChannelProfileAsync(channel, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await ApplyAsRockHardwareAsync(
                channel, channel.SnapshotApplied(), before, forceBrightness: true, forceEffect: true,
                CancellationToken.None).ConfigureAwait(true);
            throw;
        }

        if (saveError is null)
        {
            channel.SetStatusKey("RazerIotAsRockReadyForEdit");
            NotifyState();
            return true;
        }

        await ApplyAsRockHardwareAsync(
            channel, channel.SnapshotApplied(), before, forceBrightness: true, forceEffect: true,
            CancellationToken.None).ConfigureAwait(true);
        channel.ErrorText = RazerIotText.Format(
            "RazerIotProfileSaveFailed",
            "Applied to the device, but the profile could not be saved; the profile entry and hardware state were restored: {0}",
            saveError);
        channel.SetStatusKey("RazerIotStatusProbeFailed");
        NotifyState();
        return false;
    }

    public IReadOnlyList<RazerIotStudioDeviceOption> GetStudioDeviceOptions()
    {
        var options = new List<RazerIotStudioDeviceOption>();
        foreach (var row in ConnectedIotDevices)
        {
            if (!row.HasCapabilities || row.Region is null) continue;
            if (!RazerIotStudioLayouts.TryGet(row.ProductId, out var shape)) continue;
            options.Add(new RazerIotStudioDeviceOption(
                row.DeviceKey,
                row.ProductId,
                row.Name,
                shape.Rows,
                shape.Columns,
                shape.Layout,
                IsOutputAvailable: true,
                Category: "iot"));
        }

        if (_asRockService is not null && _asRockAvailability.IsReady)
        {
            foreach (var channel in AsRockChannels)
            {
                var layout = DenseLayout(1, channel.LedCount);
                options.Add(new RazerIotStudioDeviceOption(
                    AsRockInstanceId(channel.Channel),
                    RazerASRockBoardCatalog.ProductId,
                    $"ASRock Chroma · {channel.Name}",
                    1,
                    channel.LedCount,
                    layout,
                    IsOutputAvailable: true,
                    Category: "asrock"));
            }
        }

        return options;
    }

    /// <summary>Creates the IoT Studio router against the existing transport and workspace state.</summary>
    public StudioIotOutputRouter CreateStudioIotRouter(
        Func<int, int, StudioEffectInput>? inputProvider = null) =>
        new(
            GetStudioIotTargets,
            CaptureIotStudioBaselineAsync,
            RestoreIotStudioBaselineAsync,
            WriteIotStudioFrameAsync,
            inputProvider);

    /// <summary>
    /// Creates the ASRock Studio router. The service object is lazy; this call
    /// does not initialize RzASRock.dll or start RzDLLService.
    /// </summary>
    public StudioASRockOutputRouter? CreateStudioAsRockRouter(
        Func<int, int, StudioEffectInput>? inputProvider = null,
        TimeProvider? timeProvider = null)
    {
        var service = EnsureAsRockServiceObject();
        return service is null
            ? null
            : new StudioASRockOutputRouter(service, inputProvider, timeProvider);
    }

    /// <summary>Replays the saved profile for one Studio-owned instance, or its last session state.</summary>
    public async Task RestoreInstanceAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);

        if (instanceId.StartsWith("iot:", StringComparison.OrdinalIgnoreCase))
        {
            var row = ConnectedIotDevices.FirstOrDefault(item =>
                string.Equals(item.DeviceKey, instanceId, StringComparison.OrdinalIgnoreCase));
            if (row is null)
                throw new InvalidOperationException($"Razer IoT instance {instanceId} is offline or unavailable.");

            RazerIotLightingSettings? saved = null;
            if (_getProfile is not null)
                saved = RazerIotProfileStore.LoadIot(_getProfile(), row.DeviceKey);
            if (saved is not null)
            {
                if (!await ApplySavedIotSettingsAsync(row, saved, cancellationToken).ConfigureAwait(true))
                    throw new InvalidOperationException(row.ErrorText);
                return;
            }

            if (!ValidateConnectedIotRow(row, out var before, out _)) return;
            var success = await ApplyIotHardwareAsync(
                row,
                before,
                before.Effect,
                before.Brightness,
                applyEffect: true,
                applyBrightness: true,
                persist: false,
                cancellationToken).ConfigureAwait(true);
            if (!success) throw new InvalidOperationException(row.ErrorText);
            return;
        }

        if (instanceId.StartsWith("asrock:", StringComparison.OrdinalIgnoreCase))
        {
            var channelText = instanceId[(instanceId.LastIndexOf(':') + 1)..];
            if (!int.TryParse(channelText, out var channelValue) ||
                !Enum.IsDefined(typeof(RazerASRockChannel), channelValue))
                throw new ArgumentException("Unknown ASRock Chroma channel instance.", nameof(instanceId));
            var channel = (RazerASRockChannel)channelValue;
            var vm = AsRockChannels.FirstOrDefault(item => item.Channel == channel)
                ?? throw new InvalidOperationException($"ASRock Chroma channel {channel} is unavailable.");
            if (_asRockService is null || !_asRockAvailability.IsReady)
                throw new InvalidOperationException("ASRock Chroma is unavailable.");

            RazerASRockChannelSettings? savedChannel = null;
            if (_getProfile is not null)
            {
                var all = RazerIotProfileStore.LoadAsRock(_getProfile());
                if (all is not null) all.Channels.TryGetValue(channelValue, out savedChannel);
            }
            var target = savedChannel ?? vm.SnapshotApplied();
            var before = vm.SnapshotApplied();
            var success = await ApplyAsRockHardwareAsync(
                vm, before, target, forceBrightness: true, forceEffect: true, cancellationToken)
                .ConfigureAwait(true);
            if (!success) throw new InvalidOperationException(vm.ErrorText);
            return;
        }

        throw new ArgumentException($"Unknown lighting instance '{instanceId}'.", nameof(instanceId));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposeState, 1) != 0) return;
        _disposed = true;
        _lifetime.Cancel();
        // Keep UI callers on their dispatcher so bound collections are cleared in place.
        await _scanGate.WaitAsync().ConfigureAwait(true);
        try
        {
            _iotService?.Dispose();
            _iotService = null;
            _asRockService?.Dispose();
            _asRockService = null;
            await ClearUiCollectionsAsync().ConfigureAwait(false);
            _lifetime.Dispose();
        }
        finally
        {
            _scanGate.Release();
            _scanGate.Dispose();
        }
    }

    private Task ClearUiCollectionsAsync()
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            ClearUiCollections();
            return Task.CompletedTask;
        }
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_dispatcher.TryEnqueue(() =>
            {
                try
                {
                    ClearUiCollections();
                    completion.TrySetResult();
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            }))
        {
            completion.TrySetResult();
        }
        return completion.Task;
    }

    private void ClearUiCollections()
    {
        IotDevices.Clear();
        ConnectedIotDevices.Clear();
        AsRockChannels.Clear();
    }

    private void EnsurePlatformsInitialized()
    {
        lock (_initGate)
        {
            ThrowIfDisposed();
            if (_iotService is null)
            {
                try
                {
                    _iotService = _createIotService();
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _iotAvailability = new RazerIotAvailability(
                        RazerIotReadiness.NativeLoadFailed, exception.Message);
                    _diagnostic?.Invoke($"Razer IoT service creation failed: {exception.Message}");
                }
            }

            if (_iotService is not null)
            {
                try
                {
                    _iotAvailability = _iotService.Initialize();
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _iotAvailability = new RazerIotAvailability(
                        RazerIotReadiness.InitializationFailed, exception.Message);
                }
            }

            var asRock = EnsureAsRockServiceObject();
            if (asRock is not null)
            {
                try
                {
                    _asRockAvailability = asRock.Initialize();
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _asRockAvailability = new RazerASRockAvailability(
                        RazerASRockStatus.InitializeFailed, exception.Message);
                }
            }

            SyncAsRockChannels();
        }
    }

    private RazerASRockService? EnsureAsRockServiceObject()
    {
        if (_disposed) return null;
        if (_asRockService is not null) return _asRockService;
        try
        {
            _asRockService = _createAsRockService();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _asRockAvailability = new RazerASRockAvailability(
                RazerASRockStatus.NativeLoadFailed, exception.Message);
            _diagnostic?.Invoke($"ASRock service creation failed: {exception.Message}");
        }

        return _asRockService;
    }

    private void SyncAsRockChannels()
    {
        if (_asRockAvailability.IsReady)
        {
            if (AsRockChannels.Count == 0)
            {
                foreach (var channel in Enum.GetValues<RazerASRockChannel>())
                    AsRockChannels.Add(new RazerASRockChannelViewModel(channel));
            }
            return;
        }

        if (AsRockChannels.Count > 0) AsRockChannels.Clear();
    }

    private async Task SyncIotDevicesAsync(
        IReadOnlyList<RazerIotDevice> discovered,
        CancellationToken cancellationToken)
    {
        var admitted = discovered
            .Where(device => RazerIotCatalog.IsSupported(device.ProductId, device.VendorId))
            .ToArray();
        var present = admitted
            .Select(device => device.IdentityKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var stale in IotDevices.Where(row => !present.Contains(row.IdentityKey)).ToArray())
        {
            if (stale.IsConnected)
                await DisconnectBestEffortAsync(stale.Device).ConfigureAwait(true);
            ConnectedIotDevices.Remove(stale);
            IotDevices.Remove(stale);
        }

        foreach (var device in admitted)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existing = IotDevices.FirstOrDefault(row =>
                string.Equals(row.IdentityKey, device.IdentityKey, StringComparison.OrdinalIgnoreCase));
            if (existing is not null && Equals(existing.Device, device)) continue;
            if (existing is not null)
            {
                if (existing.IsConnected)
                    await DisconnectBestEffortAsync(existing.Device).ConfigureAwait(true);
                ConnectedIotDevices.Remove(existing);
                IotDevices.Remove(existing);
            }

            IotDevices.Add(new RazerIotDeviceRowViewModel(device));
        }
    }

    private async Task DisconnectBestEffortAsync(RazerIotDevice device)
    {
        if (_iotService is null) return;
        try
        {
            await _iotService.DisconnectAsync(device, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Razer IoT best-effort disconnect failed: {exception.Message}");
        }
    }

    private bool ValidateConnectedIotRow(
        RazerIotDeviceRowViewModel row,
        out IotState before,
        out RazerIotRegionInfo region)
    {
        before = default!;
        region = default!;
        if (!row.IsConnected || !row.HasCapabilities || row.Region is not { } rowRegion ||
            row.CurrentEffect is not { } effect)
        {
            row.SetError(RazerIotText.Get("RazerIotNotConnected", "Not connected"));
            NotifyState();
            return false;
        }

        if (_iotService is null || !_iotAvailability.IsReady)
        {
            row.SetError(IotStatusText);
            NotifyState();
            return false;
        }

        region = rowRegion;
        before = new IotState(effect, row.CurrentBrightnessPercent);
        return true;
    }

    [NotProfileScoped]
    private async Task<bool> ApplySavedIotSettingsAsync(
        RazerIotDeviceRowViewModel row,
        RazerIotLightingSettings settings,
        CancellationToken cancellationToken)
    {
        if (!ValidateConnectedIotRow(row, out var before, out var region)) return false;
        if (settings.RegionId != region.RegionId)
        {
            row.SetError(
                $"Saved region 0x{settings.RegionId:X2} does not match the connected region 0x{region.RegionId:X2}.");
            NotifyState();
            return false;
        }

        var targetEffect = before.Effect;
        if (settings.EffectId is { } effectId)
        {
            var colors = settings.Colors is { Length: > 0 }
                ? settings.Colors.ToArray()
                : before.Effect.Colors.ToArray();
            targetEffect = new RazerIotEffectState(
                before.Effect.ProfileId,
                region.RegionId,
                effectId,
                settings.Flags ?? before.Effect.Flags,
                settings.Rate ?? before.Effect.Rate,
                colors);
        }

        var targetBrightness = settings.BrightnessPercent ?? before.Brightness;
        return await ApplyIotHardwareAsync(
            row,
            before,
            targetEffect,
            targetBrightness,
            applyEffect: settings.EffectId.HasValue,
            applyBrightness: settings.BrightnessPercent.HasValue,
            persist: false,
            cancellationToken).ConfigureAwait(true);
    }

    [NotProfileScoped]
    private async Task<bool> ApplyIotHardwareAsync(
        RazerIotDeviceRowViewModel row,
        IotState before,
        RazerIotEffectState targetEffect,
        int targetBrightness,
        bool applyEffect,
        bool applyBrightness,
        bool persist,
        CancellationToken cancellationToken)
    {
        if (_iotService is null || !_iotAvailability.IsReady) return false;
        if (targetEffect.Colors.Count > RazerIotProtocol.MaxChromaEffectColorBytes ||
            targetEffect.Colors.Count % 3 != 0)
        {
            row.SetError("The target effect colours exceed the verified SetChromaEffect payload.");
            NotifyState();
            return false;
        }

        var effectApplied = false;
        var brightnessApplied = false;
        try
        {
            if (applyEffect)
            {
                await _iotService.SetEffectAsync(row.Device, ToRequest(targetEffect), cancellationToken)
                    .ConfigureAwait(true);
                effectApplied = true;
            }

            if (applyBrightness)
            {
                await _iotService.SetBrightnessAsync(
                    row.Device,
                    targetEffect.ProfileId,
                    targetEffect.RegionId,
                    targetBrightness,
                    cancellationToken).ConfigureAwait(true);
                brightnessApplied = true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RollbackIotHardwareAsync(row, before, effectApplied, brightnessApplied, CancellationToken.None)
                .ConfigureAwait(true);
            row.SetApplied(before.Effect, before.Brightness);
            NotifyState();
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            await RollbackIotHardwareAsync(row, before, effectApplied, brightnessApplied, CancellationToken.None)
                .ConfigureAwait(true);
            row.SetApplied(before.Effect, before.Brightness);
            row.SetError(exception.Message);
            _diagnostic?.Invoke($"Razer IoT lighting write failed: {exception.Message}");
            NotifyState();
            return false;
        }

        row.SetApplied(targetEffect, targetBrightness);
        row.ClearError();
        if (!persist)
        {
            NotifyState();
            return true;
        }

        string? saveError;
        try
        {
            saveError = await SaveIotProfileAsync(row, targetEffect, targetBrightness, cancellationToken)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RollbackIotHardwareAsync(row, before, applyEffect, applyBrightness, CancellationToken.None)
                .ConfigureAwait(true);
            row.SetApplied(before.Effect, before.Brightness);
            NotifyState();
            throw;
        }

        if (saveError is null)
        {
            NotifyState();
            return true;
        }

        await RollbackIotHardwareAsync(row, before, applyEffect, applyBrightness, CancellationToken.None)
            .ConfigureAwait(true);
        row.SetApplied(before.Effect, before.Brightness);
        row.SetError(RazerIotText.Format(
            "RazerIotProfileSaveFailed",
            "Applied to the device, but the profile could not be saved; the profile entry and hardware state were restored: {0}",
            saveError));
        _diagnostic?.Invoke($"Razer IoT profile save failed: {saveError}");
        NotifyState();
        return false;
    }

    private async Task RollbackIotHardwareAsync(
        RazerIotDeviceRowViewModel row,
        IotState before,
        bool effectApplied,
        bool brightnessApplied,
        CancellationToken cancellationToken)
    {
        if (_iotService is null || (!effectApplied && !brightnessApplied)) return;
        try
        {
            if (effectApplied)
            {
                await _iotService.SetEffectAsync(
                    row.Device, ToRequest(before.Effect), cancellationToken).ConfigureAwait(true);
            }

            if (brightnessApplied)
            {
                await _iotService.SetBrightnessAsync(
                    row.Device,
                    before.Effect.ProfileId,
                    before.Effect.RegionId,
                    before.Brightness,
                    cancellationToken).ConfigureAwait(true);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Razer IoT rollback failed: {exception.Message}");
        }
    }

    private async Task<string?> SaveIotProfileAsync(
        RazerIotDeviceRowViewModel row,
        RazerIotEffectState effect,
        int brightness,
        CancellationToken cancellationToken)
    {
        if (_getProfile is null || _saveProfile is null) return null;
        var document = _getProfile();
        var region = row.Region ?? throw new InvalidOperationException("The IoT region is unavailable.");
        var tx = RazerIotProfileStore.WriteIot(document, row.DeviceKey, new RazerIotLightingSettings
        {
            RegionId = region.RegionId,
            BrightnessPercent = brightness,
            EffectId = effect.EffectId,
            Flags = effect.Flags,
            Rate = effect.Rate,
            Colors = effect.Colors.ToArray(),
        });
        try
        {
            if (await _saveProfile(cancellationToken).ConfigureAwait(true)) return null;
            tx.Rollback();
            return "Profile save returned false.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            tx.Rollback();
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            tx.Rollback();
            return exception.Message;
        }
    }

    [NotProfileScoped]
    private async Task<bool> ApplyAsRockSettingsCoreAsync(
        RazerASRockLightingSettings settings,
        CancellationToken cancellationToken)
    {
        if (_asRockService is null || !_asRockAvailability.IsReady) return false;
        var applied = new List<(RazerASRockChannelViewModel Channel, RazerASRockChannelSettings Before)>();
        foreach (var (channelValue, target) in settings.Channels.OrderBy(pair => pair.Key))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Enum.IsDefined(typeof(RazerASRockChannel), channelValue)) continue;
            var channel = AsRockChannels.FirstOrDefault(item =>
                (int)item.Channel == channelValue);
            if (channel is null) continue;
            var before = channel.SnapshotApplied();
            if (!await ApplyAsRockHardwareAsync(
                    channel,
                    before,
                    target,
                    forceBrightness: target.BrightnessPercent.HasValue,
                    forceEffect: target.ChromaEffectId.HasValue,
                    cancellationToken).ConfigureAwait(true))
            {
                foreach (var previous in applied.AsEnumerable().Reverse())
                {
                    await ApplyAsRockHardwareAsync(
                        previous.Channel,
                        previous.Channel.SnapshotApplied(),
                        previous.Before,
                        forceBrightness: true,
                        forceEffect: true,
                        CancellationToken.None).ConfigureAwait(true);
                }

                return false;
            }

            applied.Add((channel, before));
        }

        return true;
    }

    [NotProfileScoped]
    private async Task<bool> ApplyAsRockHardwareAsync(
        RazerASRockChannelViewModel channel,
        RazerASRockChannelSettings current,
        RazerASRockChannelSettings target,
        bool forceBrightness,
        bool forceEffect,
        CancellationToken cancellationToken)
    {
        if (_asRockService is null || !_asRockAvailability.IsReady) return false;
        var brightness = target.BrightnessPercent ?? current.BrightnessPercent ?? 100;
        var effectId = target.ChromaEffectId ?? current.ChromaEffectId ?? 1;
        var speed = target.Speed ?? current.Speed ?? 100;
        var red = target.Red;
        var green = target.Green;
        var blue = target.Blue;
        var applyBrightness = forceBrightness &&
            (target.BrightnessPercent.HasValue || current.BrightnessPercent != brightness);
        var applyEffect = forceEffect &&
            (target.ChromaEffectId.HasValue || !SameAsRockEffect(current, target));
        var brightnessApplied = false;
        var effectApplied = false;
        try
        {
            if (applyBrightness)
            {
                _asRockService.SetBrightness(channel.Channel, brightness);
                brightnessApplied = true;
            }

            if (applyEffect)
            {
                _asRockService.ApplyChromaEffect(
                    channel.Channel,
                    effectId,
                    new RazerASRockColor(red, green, blue),
                    speed);
                effectApplied = true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            RollbackAsRockHardware(channel.Channel, current, brightnessApplied, effectApplied);
            channel.SetApplied(current);
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            RollbackAsRockHardware(channel.Channel, current, brightnessApplied, effectApplied);
            channel.SetApplied(current);
            channel.ErrorText = exception.Message;
            channel.SetStatusKey("RazerIotStatusProbeFailed");
            _diagnostic?.Invoke($"ASRock Chroma lighting write failed: {exception.Message}");
            NotifyState();
            return false;
        }

        var applied = current.Clone();
        if (target.BrightnessPercent.HasValue || applyBrightness) applied.BrightnessPercent = brightness;
        if (target.ChromaEffectId.HasValue || applyEffect)
        {
            applied.ChromaEffectId = effectId;
            applied.Speed = speed;
            applied.Red = red;
            applied.Green = green;
            applied.Blue = blue;
        }
        channel.SetApplied(applied);
        channel.ErrorText = string.Empty;
        channel.SetStatusKey("RazerIotAsRockReadyForEdit");
        NotifyState();
        return true;
    }

    private void RollbackAsRockHardware(
        RazerASRockChannel channel,
        RazerASRockChannelSettings current,
        bool brightnessApplied,
        bool effectApplied)
    {
        if (_asRockService is null || (!brightnessApplied && !effectApplied)) return;
        try
        {
            if (brightnessApplied && current.BrightnessPercent is { } brightness)
                _asRockService.SetBrightness(channel, brightness);
            if (effectApplied && current.ChromaEffectId is { } effect)
            {
                _asRockService.ApplyChromaEffect(
                    channel,
                    effect,
                    new RazerASRockColor(current.Red, current.Green, current.Blue),
                    current.Speed ?? 100);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"ASRock Chroma rollback failed: {exception.Message}");
        }
    }

    private async Task<string?> SaveAsRockChannelProfileAsync(
        RazerASRockChannelViewModel channel,
        CancellationToken cancellationToken)
    {
        if (_getProfile is null || _saveProfile is null) return null;
        var document = _getProfile();
        RazerASRockLightingSettings settings;
        try
        {
            settings = RazerIotProfileStore.LoadAsRock(document)?.Clone()
                ?? new RazerASRockLightingSettings();
        }
        catch (InvalidDataException exception)
        {
            return exception.Message;
        }

        settings.Channels[(int)channel.Channel] = channel.SnapshotApplied();
        var tx = RazerIotProfileStore.WriteAsRock(document, settings);
        try
        {
            if (await _saveProfile(cancellationToken).ConfigureAwait(true)) return null;
            tx.Rollback();
            return "Profile save returned false.";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            tx.Rollback();
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            tx.Rollback();
            return exception.Message;
        }
    }

    private IReadOnlyList<RazerIotStudioTarget> GetStudioIotTargets()
    {
        var targets = new List<RazerIotStudioTarget>();
        foreach (var row in ConnectedIotDevices)
        {
            if (!row.HasCapabilities || row.Region is null) continue;
            if (!RazerIotStudioLayouts.TryGet(row.ProductId, out var shape)) continue;
            targets.Add(new RazerIotStudioTarget(
                row.DeviceKey, row.Device, row.Region.RegionId, shape.Rows, shape.Columns));
        }

        return targets;
    }

    private async Task<RazerIotStudioBaseline> CaptureIotStudioBaselineAsync(
        RazerIotStudioTarget target,
        CancellationToken cancellationToken)
    {
        var row = FindConnectedIotRow(target.InstanceId)
            ?? throw new InvalidOperationException($"Razer IoT instance {target.InstanceId} is offline.");
        if (_iotService is null || !_iotAvailability.IsReady)
            throw new InvalidOperationException("Razer IoT transport is unavailable.");
        var effect = await _iotService.GetEffectAsync(target.Device, cancellationToken).ConfigureAwait(true);
        if (effect.RegionId != target.RegionId)
            throw new InvalidDataException(
                $"Baseline effect region 0x{effect.RegionId:X2} does not match Studio region 0x{target.RegionId:X2}.");
        if (effect.Colors.Count > RazerIotProtocol.MaxChromaEffectColorBytes ||
            effect.Colors.Count % 3 != 0)
        {
            throw new NotSupportedException(
                "The current IoT effect cannot be restored with SetChromaEffect; refusing to overwrite it from Studio.");
        }

        var brightness = await _iotService.GetBrightnessAsync(
            target.Device, effect.ProfileId, effect.RegionId, cancellationToken).ConfigureAwait(true);
        return new RazerIotStudioBaseline(
            brightness.ProfileId,
            brightness.RegionId,
            brightness.Percent,
            effect);
    }

    private async Task RestoreIotStudioBaselineAsync(
        RazerIotStudioTarget target,
        RazerIotStudioBaseline baseline,
        CancellationToken cancellationToken)
    {
        var row = FindConnectedIotRow(target.InstanceId)
            ?? throw new InvalidOperationException($"Razer IoT instance {target.InstanceId} is offline.");
        if (_iotService is null || !_iotAvailability.IsReady)
            throw new InvalidOperationException("Razer IoT transport is unavailable.");
        await _iotService.SetEffectAsync(
            target.Device, ToRequest(baseline.Effect), cancellationToken).ConfigureAwait(true);
        await _iotService.SetBrightnessAsync(
            target.Device,
            baseline.BrightnessProfileId,
            baseline.BrightnessRegionId,
            baseline.BrightnessPercent,
            cancellationToken).ConfigureAwait(true);
        row.SetApplied(baseline.Effect, baseline.BrightnessPercent);
        NotifyState();
    }

    private Task WriteIotStudioFrameAsync(
        RazerIotStudioTarget target,
        RazerIotFrame frame,
        CancellationToken cancellationToken)
    {
        if (_iotService is null || !_iotAvailability.IsReady)
            throw new InvalidOperationException("Razer IoT transport is unavailable.");
        if (FindConnectedIotRow(target.InstanceId) is null)
            throw new InvalidOperationException($"Razer IoT instance {target.InstanceId} is offline.");
        return _iotService.SendFrameAsync(target.Device, frame, cancellationToken);
    }

    private RazerIotDeviceRowViewModel? FindConnectedIotRow(string instanceId) =>
        ConnectedIotDevices.FirstOrDefault(row =>
            string.Equals(row.DeviceKey, instanceId, StringComparison.OrdinalIgnoreCase));

    internal static string AsRockChannelName(RazerASRockChannel channel) => channel switch
    {
        RazerASRockChannel.Channel12V1 => RazerIotText.Get("RazerIotAsRockChannel12V1", "12V RGB 1"),
        RazerASRockChannel.Channel12V2 => RazerIotText.Get("RazerIotAsRockChannel12V2", "12V RGB 2"),
        RazerASRockChannel.Channel5V1 => RazerIotText.Get("RazerIotAsRockChannel5V1", "5V ARGB 1"),
        RazerASRockChannel.Channel5V2 => RazerIotText.Get("RazerIotAsRockChannel5V2", "5V ARGB 2"),
        RazerASRockChannel.Pch => RazerIotText.Get("RazerIotAsRockChannelPch", "PCH"),
        RazerASRockChannel.IoCover => RazerIotText.Get("RazerIotAsRockChannelIoCover", "I/O Cover"),
        RazerASRockChannel.Side => RazerIotText.Get("RazerIotAsRockChannelSide", "Side"),
        _ => channel.ToString(),
    };

    internal static IReadOnlyList<string> AsRockEffectNames()
    {
        var names = new[]
        {
            ("RazerASRockEffectOff", "Off"),
            ("RazerASRockEffectStatic", "Static"),
            ("RazerASRockEffectBreathing", "Breathing"),
            ("RazerASRockEffectStrobe", "Strobe"),
            ("RazerASRockEffectCycling", "Cycling"),
            ("RazerASRockEffectRandom", "Random"),
            ("RazerASRockEffectMusic", "Music"),
            ("RazerASRockEffectWave", "Wave"),
            ("RazerASRockEffectSpring", "Spring"),
            ("RazerASRockEffectStack", "Stack"),
            ("RazerASRockEffectCram", "Cram"),
            ("RazerASRockEffectScan", "Scan"),
            ("RazerASRockEffectNeon", "Neon"),
            ("RazerASRockEffectWater", "Water"),
            ("RazerASRockEffectRainbow", "Rainbow"),
        };
        var result = new string[15];
        for (var chromaId = 0; chromaId < result.Length; chromaId++)
        {
            var native = (int)RazerASRockProtocol.MapChromaEffectId(chromaId);
            result[chromaId] = RazerIotText.Get(names[native].Item1, names[native].Item2);
        }

        return result;
    }

    private static string AsRockInstanceId(RazerASRockChannel channel) =>
        $"asrock:{RazerASRockBoardCatalog.ProductId:X4}:{(int)channel}";

    private static StudioLedLayout DenseLayout(int rows, int columns)
    {
        var leds = new List<StudioLedMap>(rows * columns);
        for (var row = 0; row < rows; row++)
        for (var column = 0; column < columns; column++)
            leds.Add(new StudioLedMap(row, column, row, column));
        return StudioLedLayout.Create(rows, columns, rows, columns, leds);
    }

    private static RazerIotEffectRequest ToRequest(RazerIotEffectState state) =>
        new(state.ProfileId, state.RegionId, state.EffectId, state.Flags, state.Rate, state.Colors);

    private static bool SameEffect(RazerIotEffectState left, RazerIotEffectState right) =>
        left.ProfileId == right.ProfileId &&
        left.RegionId == right.RegionId &&
        left.EffectId == right.EffectId &&
        left.Flags == right.Flags &&
        left.Rate == right.Rate &&
        left.Colors.SequenceEqual(right.Colors);

    private static bool SameAsRockEffect(
        RazerASRockChannelSettings left,
        RazerASRockChannelSettings right) =>
        left.ChromaEffectId == right.ChromaEffectId &&
        left.Red == right.Red &&
        left.Green == right.Green &&
        left.Blue == right.Blue &&
        left.Speed == right.Speed;

    private static byte[] BuildEditableColors(
        RazerIotDeviceRowViewModel row,
        RazerIotEffectState current,
        byte desiredEffectId)
    {
        if (desiredEffectId == current.EffectId && current.Colors.Count >= 3)
        {
            var colors = current.Colors.ToArray();
            colors[0] = checked((byte)row.Red);
            colors[1] = checked((byte)row.Green);
            colors[2] = checked((byte)row.Blue);
            return colors;
        }

        return [checked((byte)row.Red), checked((byte)row.Green), checked((byte)row.Blue)];
    }

    private static bool IsReadinessUnavailable(RazerIotReadiness readiness) =>
        readiness is RazerIotReadiness.NativeMissing or RazerIotReadiness.NativeLoadFailed or
            RazerIotReadiness.InitializationFailed or RazerIotReadiness.CallbackRegistrationFailed;

    private static bool IsExpected(Exception exception) =>
        exception is RazerIotException or RazerASRockException or IOException or
            UnauthorizedAccessException or TimeoutException or InvalidOperationException or
            InvalidDataException or NotSupportedException or ArgumentException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException;

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(RazerIotWorkspace));
    }

    private void NotifyState()
    {
        OnPropertyChanged(string.Empty);
        _refreshDeviceUi?.Invoke();
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));

    private sealed record IotState(RazerIotEffectState Effect, int Brightness);
}
