using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerBleDeviceState(
    RazerBleFirmware? Firmware,
    string? SerialNumber,
    int? BatteryPercent,
    byte? ChargingStatus,
    int? PollingHertz,
    (int X, int Y, int Z)? Dpi,
    IReadOnlyList<string> Errors);

/// <summary>
/// Battery, polling rate, DPI and identity for a protocol 30 BLE device. Writes follow the
/// house rule: read the current value, write, read back, restore the old value on mismatch.
/// </summary>
public sealed partial class RazerBleDeviceService : IDisposable
{
    private const byte BleProfileId = 0;
    private const byte BatteryId = 0;
    private readonly RazerBleSession _session;
    private readonly Action<string>? _diagnostic;
    private readonly bool _requiresMappingMode;
    private readonly ushort _productId;
    private byte? _regionId;

    public RazerBleDeviceService(
        RazerBleSession session,
        string name,
        Action<string>? diagnostic = null,
        ushort productId = 0)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        Name = name;
        _diagnostic = diagnostic;
        _requiresMappingMode = productId == 0x00B5;
        _productId = productId;
    }

    public string Name { get; }
    public bool IsKeyboard => RazerProductAliases.IsBleAlias(_productId);

    /// <summary>Onboard profile the mapping table is read from and written to.</summary>
    public byte MappingProfileId
    {
        get => _mappingSessionProfile.Value ?? _requestedMappingProfile ?? 1;
        set => _requestedMappingProfile = value;
    }

    public static async Task<RazerBleDeviceService> OpenAsync(
        RazerBleDevice device,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (Guid.TryParse(device.ContainerId, out var container) && container != Guid.Empty)
            RazerPeripheralFirmwareMaintenance.RegisterEndpoint(device.ProductId, device.Id, $"container:{container:D}");
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterOperation(device.ProductId, device.Id);
        var transport = await WindowsRazerBleTransport.ConnectAsync(device.Id, cancellationToken).ConfigureAwait(false);
        return new RazerBleDeviceService(new RazerBleSession(transport, diagnostic: diagnostic,
            productId: device.ProductId, instanceId: device.Id), device.Name, diagnostic, device.ProductId);
    }

    public async Task<RazerBleDeviceState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var errors = new List<string>();

        var firmware = await TryAsync(
            "firmware",
            async () => RazerBleProtocol30.ReadFirmware(await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateGetFirmware(transaction), "get firmware", cancellationToken).ConfigureAwait(false)),
            errors, cancellationToken).ConfigureAwait(false);

        var serial = await TryAsync(
            "serial",
            async () => RazerBleProtocol30.ReadSerialNumber(await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateGetSerialNumber(transaction), "get serial", cancellationToken).ConfigureAwait(false)),
            errors, cancellationToken).ConfigureAwait(false);

        var battery = await TryStructAsync(
            "battery",
            async () => RazerBleProtocol30.ReadBatteryPercent(await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateGetBatteryLevel(transaction), "get battery", cancellationToken).ConfigureAwait(false)),
            errors, cancellationToken).ConfigureAwait(false);

        var charging = await TryStructAsync(
            "charging",
            async () => RazerBleProtocol30.ReadChargingStatus(await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateGetChargingStatus(transaction), "get charging", cancellationToken).ConfigureAwait(false)),
            errors, cancellationToken).ConfigureAwait(false);

        var polling = await TryStructAsync(
            "polling",
            async () => RazerBleProtocol30.ReadPollingRate(await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateGetPollingRate(transaction), "get polling", cancellationToken).ConfigureAwait(false)),
            errors, cancellationToken).ConfigureAwait(false);

        var dpi = await TryStructAsync(
            "dpi",
            async () => RazerBleProtocol30.ReadDpi(await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateGetDpi(transaction), "get dpi", cancellationToken).ConfigureAwait(false)),
            errors, cancellationToken).ConfigureAwait(false);

        return new RazerBleDeviceState(firmware, serial, battery, charging, polling, dpi, errors);
    }

    public async Task<RazerBleLightingState> ReadLightingAsync(CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var regionId = await GetRegionIdAsync(cancellationToken).ConfigureAwait(false);
        var brightnessResponse = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetBrightness(transaction, BleProfileId, regionId),
            "get brightness", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(brightnessResponse, "get brightness");

        var effectResponse = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetEffect(transaction, BleProfileId, regionId),
            "get effect", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(effectResponse, "get effect");

        return RazerBleProtocol30.ReadEffect(effectResponse, regionId) with
        {
            BrightnessPercent = RazerBleProtocol30.ReadBrightnessPercent(brightnessResponse),
        };
    }

    public async Task<int> SetBrightnessAsync(int percent, CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var regionId = await GetRegionIdAsync(cancellationToken).ConfigureAwait(false);
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetBrightness(transaction, BleProfileId, regionId, percent),
            "set brightness", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "set brightness");

        var applied = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetBrightness(transaction, BleProfileId, regionId),
            "verify brightness", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(applied, "verify brightness");
        return RazerBleProtocol30.ReadBrightnessPercent(applied);
    }

    public async Task<RazerBleLightingState> SetEffectAsync(
        RazerBleLightingEffect effect,
        byte flags,
        byte rate,
        ReadOnlyMemory<byte> colors,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var regionId = await GetRegionIdAsync(cancellationToken).ConfigureAwait(false);
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetEffect(
                transaction, BleProfileId, regionId, effect, flags, rate, colors.Span),
            "set effect", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "set effect");
        return await ReadLightingAsync(cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<byte>> GetMappingButtonIdsAsync(
        CancellationToken cancellationToken = default) =>
        RunMappingModeSessionAsync(GetMappingButtonIdsCoreAsync, cancellationToken);

    private async Task<IReadOnlyList<byte>> GetMappingButtonIdsCoreAsync(CancellationToken cancellationToken)
    {
        try
        {
            var response = await _session.SendAsync(
                transaction => IsKeyboard
                    ? RazerBleProtocol30.CreateGetKeyList(transaction, MappingProfileId)
                    : RazerBleProtocol30.CreateGetButtonList(transaction, MappingProfileId),
                "get button list", cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response, "get button list");
            return IsKeyboard ? RazerBleProtocol30.ReadKeyList(response) : RazerBleProtocol30.ReadButtonList(response);
        }
        catch (InvalidOperationException exception) when (!IsKeyboard)
        {
            // Razer's onboard-memory path takes the button table from the product bundle
            // and never requires 08:80, so a silent firmware keeps the page usable.
            _diagnostic?.Invoke(
                $"ble get button list failed, using the product button table: {exception.Message}");
            return [];
        }
    }

    public Task<RazerBleButtonAssignment> GetButtonAssignmentAsync(
        byte buttonId,
        byte mode = 0,
        CancellationToken cancellationToken = default) =>
        RunMappingModeSessionAsync(token => GetButtonAssignmentCoreAsync(buttonId, mode, token), cancellationToken);

    private async Task<RazerBleButtonAssignment> GetButtonAssignmentCoreAsync(
        byte buttonId, byte mode, CancellationToken cancellationToken)
    {
        if (IsKeyboard)
            return await GetKeyAssignmentAsync(MappingProfileId, buttonId, mode, cancellationToken).ConfigureAwait(false);
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetButtonAssignment(
                transaction, MappingProfileId, buttonId),
            "get button assignment", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "get button assignment");
        var assignment = RazerBleProtocol30.ReadButtonAssignment(response, mode);
        if (assignment.ButtonId != buttonId)
        {
            _diagnostic?.Invoke(
                $"ble mapping.assignment echo differs: profile=0x{MappingProfileId:X2}, " +
                $"requested button=0x{buttonId:X2} layer={mode}, returned button=0x{assignment.ButtonId:X2}; " +
                $"payload={Convert.ToHexString(response.Payload.Take(16).ToArray())}");
            // Synapse associates mouse assignments with the requested button.
            assignment = assignment with { ButtonId = buttonId };
        }
        return assignment;
    }

    public Task SetButtonAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default) =>
        RunMappingModeSessionAsync(token => SetButtonAssignmentCoreAsync(buttonId, mode, functionId, data, token), cancellationToken);

    private async Task SetButtonAssignmentCoreAsync(
        byte buttonId, byte mode, byte functionId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var normalized = RazerHidMappingActions.NormalizeKeyData(functionId, data.ToArray(),
            RazerProductAliases.Canonical(_productId));
        if (IsKeyboard)
        {
            await SetKeyAssignmentAsync(MappingProfileId, buttonId, mode, functionId, normalized, cancellationToken).ConfigureAwait(false);
            return;
        }
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetButtonAssignment(
                transaction, MappingProfileId, buttonId, mode, functionId, normalized),
            "set button assignment", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "set button assignment");

        var applied = await GetButtonAssignmentAsync(buttonId, mode, cancellationToken).ConfigureAwait(false);
        if (applied.FunctionId != functionId || !applied.Data.SequenceEqual(normalized))
        {
            throw new InvalidOperationException("The BLE device kept a different button assignment.");
        }
    }

    private async Task<byte> GetRegionIdAsync(CancellationToken cancellationToken)
    {
        if (_regionId is { } cached)
        {
            return cached;
        }

        byte regionId;
        try
        {
            var response = await _session.SendAsync(
                RazerBleProtocol30.CreateGetRegionIds,
                "get Chroma regions", cancellationToken).ConfigureAwait(false);
            EnsureSuccess(response, "get Chroma regions");
            regionId = RazerBleProtocol30.ReadRegionIds(response).FirstOrDefault();
            if (regionId == 0)
            {
                regionId = 1;
            }
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
        {
            regionId = 1;
        }

        _regionId = regionId;
        return regionId;
    }

    private static void EnsureSuccess(RazerBleResponse response, string operation)
    {
        if (response.IsSuccess)
        {
            return;
        }

        if (response.IsUnsupported)
        {
            throw new NotSupportedException($"The BLE device does not support {operation}.");
        }

        throw new InvalidOperationException($"BLE {operation} failed with status 0x{response.Status:X2}.");
    }

    public async Task<int> SetPollingRateAsync(int hertz, CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        RazerBleProtocol30.PollingCode(hertz);

        var current = RazerBleProtocol30.ReadPollingRate(await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetPollingRate(transaction), "get polling", cancellationToken).ConfigureAwait(false));
        if (current == hertz)
        {
            return current;
        }

        await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetPollingRate(transaction, hertz),
            "set polling",
            cancellationToken).ConfigureAwait(false);

        var applied = RazerBleProtocol30.ReadPollingRate(await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetPollingRate(transaction), "verify polling", cancellationToken).ConfigureAwait(false));
        if (applied == hertz)
        {
            return applied;
        }

        _diagnostic?.Invoke($"ble polling read back {applied} Hz after writing {hertz} Hz, restoring {current} Hz");
        await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetPollingRate(transaction, current),
            "restore polling",
            cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException($"The device kept {applied} Hz instead of {hertz} Hz; the previous rate was restored.");
    }

    public async Task<(int X, int Y, int Z)> ReadDpiAsync(CancellationToken cancellationToken = default)
    {
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpi(transaction), "get dpi", cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "get dpi");
        return RazerBleProtocol30.ReadDpi(response);
    }

    public async Task<(int X, int Y)> SetDpiAsync(int x, int y, CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var current = RazerBleProtocol30.ReadDpi(await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpi(transaction), "get dpi", cancellationToken).ConfigureAwait(false));

        await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetDpi(transaction, x, y),
            "set dpi",
            cancellationToken).ConfigureAwait(false);

        var applied = RazerBleProtocol30.ReadDpi(await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpi(transaction), "verify dpi", cancellationToken).ConfigureAwait(false));
        if (applied.X == x && applied.Y == y)
        {
            return (applied.X, applied.Y);
        }

        _diagnostic?.Invoke(
            $"ble dpi read back {applied.X}x{applied.Y} after writing {x}x{y}, restoring {current.X}x{current.Y}");
        await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetDpi(transaction, current.X, current.Y),
            "restore dpi",
            cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException(
            $"The device kept {applied.X}x{applied.Y} instead of {x}x{y}; the previous DPI was restored.");
    }

    public async Task<RazerBleDpiStages> ReadDpiStagesAsync(CancellationToken cancellationToken = default)
    {
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpiStages(transaction, BleProfileId),
            "get dpi stages",
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "get dpi stages");
        return RazerBleProtocol30.ReadDpiStages(response);
    }

    public async Task<RazerBleDpiStages> SetDpiStagesAsync(
        RazerBleDpiStages state,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        ArgumentNullException.ThrowIfNull(state);
        var current = await ReadDpiStagesAsync(cancellationToken).ConfigureAwait(false);

        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetDpiStages(transaction, BleProfileId, state),
            "set dpi stages",
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "set dpi stages");

        var applied = await ReadDpiStagesAsync(cancellationToken).ConfigureAwait(false);
        if (DpiStagesEqual(applied, state))
        {
            return applied;
        }

        _diagnostic?.Invoke("ble dpi stages did not read back as written; restoring the previous stages");
        await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetDpiStages(transaction, BleProfileId, current),
            "restore dpi stages",
            cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException(
            "The device kept a different DPI stage table; the previous stages were restored.");
    }

    public async Task<RazerBleScrollState> ReadScrollAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var mode = await TryStructAsync(
            "scroll mode",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetScrollFreeNotchedMode(transaction, MappingProfileId),
                    "get scroll mode",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get scroll mode");
                return ReadFirstByte(response, "get scroll mode");
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var smartReel = await TryStructAsync(
            "scroll smart reel",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetScrollSmartReel(transaction, MappingProfileId),
                    "get scroll smart reel",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get scroll smart reel");
                return RazerBleProtocol30.ReadBoolean(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var threshold = await TryStructAsync(
            "scroll smart reel threshold",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetScrollSmartReelThreshold(transaction, MappingProfileId),
                    "get scroll smart reel threshold",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get scroll smart reel threshold");
                return ReadFirstByte(response, "get scroll smart reel threshold");
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var acceleration = await TryStructAsync(
            "scroll acceleration",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetScrollAcceleration(transaction, MappingProfileId),
                    "get scroll acceleration",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get scroll acceleration");
                return RazerBleProtocol30.ReadBoolean(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        return new RazerBleScrollState(mode, smartReel, threshold, acceleration, errors);
    }

    public async Task<RazerBleScrollState> SetScrollAsync(
        byte? mode,
        bool? smartReel,
        byte? smartReelThreshold,
        bool? acceleration,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var current = await ReadScrollAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (mode is { } requestedMode)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollFreeNotchedMode(
                        transaction, requestedMode, MappingProfileId),
                    "set scroll mode",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set scroll mode");
            }
            if (smartReel is { } requestedSmartReel)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollSmartReel(
                        transaction, requestedSmartReel, MappingProfileId),
                    "set scroll smart reel",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set scroll smart reel");
            }
            if (smartReelThreshold is { } requestedThreshold)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollSmartReelThreshold(
                        transaction, requestedThreshold, MappingProfileId),
                    "set scroll smart reel threshold",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set scroll smart reel threshold");
            }
            if (acceleration is { } requestedAcceleration)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollAcceleration(
                        transaction, requestedAcceleration, MappingProfileId),
                    "set scroll acceleration",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set scroll acceleration");
            }

            var applied = await ReadScrollAsync(cancellationToken).ConfigureAwait(false);
            if ((mode is null || applied.Mode == mode) &&
                (smartReel is null || applied.SmartReel == smartReel) &&
                (smartReelThreshold is null || applied.SmartReelThreshold == smartReelThreshold) &&
                (acceleration is null || applied.Acceleration == acceleration))
            {
                return applied;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnostic?.Invoke($"ble scroll write failed: {exception.Message}; restoring previous settings");
            await RestoreScrollAsync(current, cancellationToken).ConfigureAwait(false);
            throw;
        }

        _diagnostic?.Invoke("ble scroll settings did not read back as written; restoring the previous settings");
        await RestoreScrollAsync(current, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException(
            "The device kept different scroll settings; the previous settings were restored.");
    }

    public async Task<RazerBlePowerState> ReadPowerAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var lowBattery = await TryStructAsync(
            "low battery warning",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetBatteryCriticalLevel(transaction, BatteryId),
                    "get low battery warning",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get low battery warning");
                return RazerBleProtocol30.ReadBatteryCriticalPercent(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var autoSleep = await TryStructAsync(
            "auto sleep",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetAutoSleep(transaction, BleProfileId, BatteryId),
                    "get auto sleep",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get auto sleep");
                return RazerBleProtocol30.ReadBoolean(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var sleepTime = await TryStructAsync(
            "sleep time",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetSleepTime(transaction, BleProfileId, BatteryId),
                    "get sleep time",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get sleep time");
                return RazerBleProtocol30.ReadSleepMinutes(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var timeToDim = await TryStructAsync(
            "time to dim",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetTimeToDim(transaction, BleProfileId, BatteryId),
                    "get time to dim",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get time to dim");
                return RazerBleProtocol30.ReadTimeToDim(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        return new RazerBlePowerState(lowBattery, autoSleep, sleepTime, timeToDim, errors);
    }

    public async Task<RazerBlePowerState> SetPowerAsync(
        int? lowBatteryPercent,
        bool? autoSleep,
        int? sleepMinutes,
        RazerBleTimeToDimState? timeToDim = null,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var current = await ReadPowerAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            if (lowBatteryPercent is { } requestedLowBattery)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetBatteryCriticalLevel(
                        transaction, requestedLowBattery, BatteryId),
                    "set low battery warning",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set low battery warning");
            }
            if (autoSleep is { } requestedAutoSleep)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetAutoSleep(
                        transaction, requestedAutoSleep, BleProfileId, BatteryId),
                    "set auto sleep",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set auto sleep");
            }
            if (sleepMinutes is { } requestedSleepMinutes)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetSleepTime(transaction, requestedSleepMinutes),
                    "set sleep time",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set sleep time");
            }
            if (timeToDim is { } requestedTimeToDim)
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetTimeToDim(
                        transaction, requestedTimeToDim, BleProfileId, BatteryId),
                    "set time to dim",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "set time to dim");
            }

            var applied = await ReadPowerAsync(cancellationToken).ConfigureAwait(false);
            if ((lowBatteryPercent is null || applied.LowBatteryPercent == lowBatteryPercent) &&
                (autoSleep is null || applied.AutoSleep == autoSleep) &&
                (sleepMinutes is null || applied.SleepMinutes == sleepMinutes) &&
                (timeToDim is null || applied.TimeToDim == timeToDim))
            {
                return applied;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnostic?.Invoke($"ble power write failed: {exception.Message}; restoring previous settings");
            await RestorePowerAsync(current, cancellationToken).ConfigureAwait(false);
            throw;
        }

        _diagnostic?.Invoke("ble power settings did not read back as written; restoring the previous settings");
        await RestorePowerAsync(current, cancellationToken).ConfigureAwait(false);
        throw new InvalidOperationException(
            "The device kept different power settings; the previous settings were restored.");
    }

    public async Task<RazerBleProfileState> ReadProfilesAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        var ids = await TryAsync(
            "profiles",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetProfileIds(transaction),
                    "get profile ids",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get profile ids");
                return (IReadOnlyList<byte>)RazerBleProtocol30.ReadProfileIds(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        var active = await TryStructAsync(
            "active profile",
            async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateGetActiveProfileId(transaction),
                    "get active profile",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "get active profile");
                return RazerBleProtocol30.ReadActiveProfileId(response);
            },
            errors,
            cancellationToken, throwOnFailure: true).ConfigureAwait(false);

        return new RazerBleProfileState(ids ?? [], active);
    }

    public async Task SetActiveProfileAsync(byte profileId, CancellationToken cancellationToken = default)
    {
        using var maintenance = _session.EnterOperation();
        var current = await ReadProfilesAsync(cancellationToken).ConfigureAwait(false);
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateSetActiveProfileId(transaction, profileId),
            "set active profile",
            cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response, "set active profile");

        var applied = await ReadProfilesAsync(cancellationToken).ConfigureAwait(false);
        if (applied.ActiveId == profileId)
        {
            return;
        }

        if (current.ActiveId is { } previous)
        {
            _diagnostic?.Invoke($"ble active profile read back {applied.ActiveId}, restoring {previous}");
            await _session.SendAsync(
                transaction => RazerBleProtocol30.CreateSetActiveProfileId(transaction, previous),
                "restore active profile",
                cancellationToken).ConfigureAwait(false);
        }
        throw new InvalidOperationException(
            $"The device kept profile {applied.ActiveId?.ToString() ?? "unknown"} instead of {profileId}.");
    }

    private async Task RestoreScrollAsync(RazerBleScrollState state, CancellationToken cancellationToken)
    {
        if (state.Mode is { } mode)
        {
            await TryRestoreAsync("restore scroll mode", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollFreeNotchedMode(
                        transaction, mode, MappingProfileId),
                    "restore scroll mode",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore scroll mode");
            }).ConfigureAwait(false);
        }
        if (state.SmartReel is { } smartReel)
        {
            await TryRestoreAsync("restore scroll smart reel", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollSmartReel(
                        transaction, smartReel, MappingProfileId),
                    "restore scroll smart reel",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore scroll smart reel");
            }).ConfigureAwait(false);
        }
        if (state.SmartReelThreshold is { } threshold)
        {
            await TryRestoreAsync("restore scroll smart reel threshold", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollSmartReelThreshold(
                        transaction, threshold, MappingProfileId),
                    "restore scroll smart reel threshold",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore scroll smart reel threshold");
            }).ConfigureAwait(false);
        }
        if (state.Acceleration is { } acceleration)
        {
            await TryRestoreAsync("restore scroll acceleration", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetScrollAcceleration(
                        transaction, acceleration, MappingProfileId),
                    "restore scroll acceleration",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore scroll acceleration");
            }).ConfigureAwait(false);
        }
    }

    private async Task RestorePowerAsync(RazerBlePowerState state, CancellationToken cancellationToken)
    {
        if (state.LowBatteryPercent is { } lowBattery)
        {
            await TryRestoreAsync("restore low battery warning", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetBatteryCriticalLevel(
                        transaction, lowBattery, BatteryId),
                    "restore low battery warning",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore low battery warning");
            }).ConfigureAwait(false);
        }
        if (state.AutoSleep is { } autoSleep)
        {
            await TryRestoreAsync("restore auto sleep", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetAutoSleep(
                        transaction, autoSleep, BleProfileId, BatteryId),
                    "restore auto sleep",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore auto sleep");
            }).ConfigureAwait(false);
        }
        if (state.SleepMinutes is { } sleepMinutes)
        {
            await TryRestoreAsync("restore sleep time", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetSleepTime(transaction, sleepMinutes),
                    "restore sleep time",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore sleep time");
            }).ConfigureAwait(false);
        }
        if (state.TimeToDim is { } timeToDim)
        {
            await TryRestoreAsync("restore time to dim", async () =>
            {
                var response = await _session.SendAsync(
                    transaction => RazerBleProtocol30.CreateSetTimeToDim(
                        transaction, timeToDim, BleProfileId, BatteryId),
                    "restore time to dim",
                    cancellationToken).ConfigureAwait(false);
                EnsureSuccess(response, "restore time to dim");
            }).ConfigureAwait(false);
        }
    }

    private async Task TryRestoreAsync(string label, Func<Task> restore)
    {
        try
        {
            await restore().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnostic?.Invoke($"ble {label} failed: {exception.Message}");
        }
    }

    private static byte ReadFirstByte(RazerBleResponse response, string operation)
    {
        if (response.Payload.Count == 0)
        {
            throw new InvalidOperationException($"BLE {operation} returned no payload.");
        }

        return response.Payload[0];
    }

    private static bool DpiStagesEqual(RazerBleDpiStages left, RazerBleDpiStages right) =>
        left.ActiveStage == right.ActiveStage &&
        left.Stages.Count == right.Stages.Count &&
        left.Stages.Zip(right.Stages).All(pair => pair.First == pair.Second);

    public void Dispose() => _session.Dispose();

    private static async Task<T?> TryStructAsync<T>(
        string label,
        Func<Task<T>> read,
        List<string> errors,
        CancellationToken cancellationToken,
        bool throwOnFailure = false)
        where T : struct
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is NotSupportedException ||
            !throwOnFailure && exception is InvalidOperationException)
        {
            // A busy/failed read must not turn a supported control into an absent field.
            errors.Add(label);
            return null;
        }
    }

    private static async Task<T?> TryAsync<T>(
        string label,
        Func<Task<T>> read,
        List<string> errors,
        CancellationToken cancellationToken,
        bool throwOnFailure = false)
        where T : class
    {
        try
        {
            return await read().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is NotSupportedException ||
            !throwOnFailure && exception is InvalidOperationException)
        {
            errors.Add(label);
            return null;
        }
    }
}


