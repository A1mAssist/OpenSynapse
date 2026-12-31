using OpenSynapse.Windows.Protocols;
using Regional = OpenSynapse.Windows.Protocols.RazerChromaWire.Regional;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private static OpenSynapse.Core.DevicePacks.HidLightingRoutes<RazerHidLightingEffect, RazerHidLedZone, RazerHidClassicLedEffect>
        LightingRoutes => RazerChromaWire.Lighting;

    /// <summary>Last lighting effect accepted by a device, observed after the write succeeds.</summary>
    internal event Action<RazerHidDeviceConnection, RazerHidLightingSettings>? LightingEffectApplied;

    public async Task<byte> GetBrightnessAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage? storage = null,
        RazerHidLedZone? ledId = null,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return 0;
        }
        var selectedZone = ledId ?? (storage is null || storage == connection.Definition.DefaultStorage
            ? GetDefaultBrightnessZone(connection, write: false) : null);
        var zone = RazerHidLightingProtocol.ResolveBrightnessZone(connection.Definition, write: false,
            storage, selectedZone);
        RequireLightingZone(connection, zone, capability => capability.CanReadBrightness, "brightness read");
        if (LightingRoutes.UsesReportedRegion(connection.Definition.ProductId))
        {
            var region = await GetLightingRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var regionalRequest = RazerHidLightingProtocol.RegionBrightness(connection.Definition,
                (RazerHidStorage)Regional.Profile, region);
            return RazerChromaWire.ReadLightingBrightness(regionalRequest.BuilderName,
                await ExecuteAsync(connection, regionalRequest, cancellationToken).ConfigureAwait(false));
        }

        var request = RazerHidLightingProtocol.GetBrightness(connection.Definition, storage, zone);
        if (zone != RazerHidLedZone.All || request.BuilderName != LightingRoutes.RegionRead.Name)
            return RazerChromaWire.ReadLightingBrightness(request.BuilderName,
                await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false));

        return await ReadAllBrightnessAsync(connection, storage ?? connection.Definition.DefaultStorage, request,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte> ReadAllBrightnessAsync(RazerHidDeviceConnection connection, RazerHidStorage bank,
        RazerHidRequest request, CancellationToken cancellationToken)
    {
        // On split-zone mice All can be a write-only broadcast. Prefer the firmware's region order.
        var cacheable = bank == connection.Definition.DefaultStorage;
        var first = cacheable ? connection.BrightnessReadRegion : null;
        var zones = connection.LightingZones.Values.Where(z => z.CanReadBrightness && z.Zone != RazerHidLedZone.All);
        if (first is null && !zones.Any()) first = 0;
        Exception? failure = null;
        if (first is { } id)
        {
            if (await TryReadAsync(id).ConfigureAwait(false) is { } brightness) return brightness;
            if (cacheable) connection.BrightnessReadRegion = null;
        }

        byte[] reported = [];
        try
        {
            CheckConnection();
            var regions = await ExecuteAsync(connection, new RazerHidRequest(LightingRoutes.Regions,
                RazerLegacyChromaProtocol.GetRegionIds(MiddlewareTransactionId)), cancellationToken).ConfigureAwait(false);
            reported = RazerLegacyChromaProtocol.ReadRegionIds(regions);
        }
        catch (Exception error) when (CanTryAnotherRegion(error))
        {
            // Region enumeration is optional; declared zones can still answer.
        }
        foreach (var region in reported.Where(r => r != 0).Concat(zones.Select(z => (byte)z.Zone).Order())
                     .Append((byte)0).Distinct())
        {
            if (region != first && await TryReadAsync(region).ConfigureAwait(false) is { } value) return value;
        }
        throw failure!;

        static bool CanTryAnotherRegion(Exception error) =>
            error is NotSupportedException or RazerDeviceTimeoutException { WirelessLinkDown: false };

        void CheckConnection()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (connection.IsDisconnected) throw new RazerDeviceTimeoutException(WirelessLinkDownMessage, wirelessLinkDown: true);
        }

        async Task<byte?> TryReadAsync(byte region)
        {
            CheckConnection();
            try
            {
                var read = region == 0 ? request : RazerHidLightingProtocol.RegionBrightness(connection.Definition, bank, region);
                var response = await ExecuteAsync(connection, read, cancellationToken).ConfigureAwait(false);
                var value = RazerChromaWire.ReadLightingBrightness(read.BuilderName, response);
                if (cacheable) connection.BrightnessReadRegion = region;
                return value;
            }
            catch (Exception error) when (CanTryAnotherRegion(error))
            {
                if (failure is null or NotSupportedException { InnerException: null }) failure = error;
                return null;
            }
        }
    }

    public async Task SetBrightnessAsync(
        RazerHidDeviceConnection connection,
        byte brightness,
        RazerHidStorage? storage = null,
        RazerHidLedZone? ledId = null,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        var selectedZone = ledId ?? (storage is null || storage == connection.Definition.DefaultStorage
            ? GetDefaultBrightnessZone(connection, write: true) : null);
        var zone = RazerHidLightingProtocol.ResolveBrightnessZone(connection.Definition, write: true,
            storage, selectedZone);
        RequireLightingZone(connection, zone, capability => capability.CanWriteBrightness, "brightness write");
        if (LightingRoutes.UsesReportedRegion(connection.Definition.ProductId))
        {
            var region = await GetLightingRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var request = RazerHidLightingProtocol.RegionBrightness(connection.Definition,
                (RazerHidStorage)Regional.Profile, region, brightness);
            await ExecuteOnceWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
            return;
        }

        await ExecuteOnceWithoutResultAsync(connection,
            RazerHidLightingProtocol.SetBrightness(connection.Definition, storage, zone, brightness), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task SetLightingAsync(
        RazerHidDeviceConnection connection,
        RazerHidLightingSettings settings,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(settings);
        if (LightingRoutes.UsesReportedRegion(connection.Definition.ProductId))
        {
            // A reported region replaces the abstract All zone for both writes and reads.
            var region = await GetLightingRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            await ExecuteEffectAsync(connection,
                new RazerHidRequest(LightingRoutes.WriteRegionEffect,
                    Regional.CreateEffect(region, settings.Effect, settings.Direction,
                        settings.Primary, settings.Secondary)),
                cancellationToken).ConfigureAwait(false);
            LightingEffectApplied?.Invoke(connection, settings);
            return;
        }

        var zone = RazerHidLightingProtocol.ResolveEffectZone(
            connection.Definition, settings.Effect, settings.Storage, settings.Zone);
        RequireLightingZone(connection, zone,
            capability => capability.LightingEffects.Contains(settings.Effect), "lighting effect");
        if (LightingRoutes.For(connection.Definition.ProductId).SwitchMode)
        {
            // The mode selects custom frames or firmware effects.
            // Off is the shutdown fallback and must not depend on a mode read that can
            // be overwritten by an in-flight frame or another lighting owner.
            if (settings.Effect == RazerHidLightingEffect.Off)
            {
                try
                {
                    await ExecuteOnceWithoutResultAsync(connection,
                        RazerHidStandardProtocol.SetDeviceMode(connection.Definition,
                            RazerHidStandardProtocol.NormalDeviceMode), cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // The mode write may have reached the device even if its receipt was
                    // overwritten; still send Off rather than leaving the ring lit.
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"normal mode write before Off failed: {exception.Message}");
                }
            }
            else
            {
                await EnsureLightingDeviceModeAsync(connection,
                    settings.Effect == RazerHidLightingEffect.Custom
                        ? RazerHidStandardProtocol.DriverDeviceMode
                        : RazerHidStandardProtocol.NormalDeviceMode, cancellationToken).ConfigureAwait(false);
            }
        }
        foreach (var request in RazerHidLightingProtocol.CreateEffectRequests(connection.Definition, settings))
        {
            await ExecuteEffectAsync(connection, request, cancellationToken).ConfigureAwait(false);
        }
        LightingEffectApplied?.Invoke(connection, settings);
    }

    /// <summary>
    /// The LED engine keeps answering busy for tens of milliseconds after the previous
    /// effect; the transport's short busy window used to drop a user's effect click.
    /// </summary>
    private async Task ExecuteEffectAsync(
        RazerHidDeviceConnection connection,
        RazerHidRequest request,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await ExecuteOnceWithoutResultAsync(connection, request, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }
            catch (RazerDeviceTimeoutException exception) when (
                exception.IsRetryableBusy && attempt < 3)
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"lighting effect busy (attempt {attempt}); retrying");
                await Task.Delay(TimeSpan.FromMilliseconds(80), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    public async Task SetCustomRowAsync(
        RazerHidDeviceConnection connection,
        byte row,
        byte startColumn,
        IReadOnlyList<RazerHidColor> colors,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(colors);
        if (LightingRoutes.UsesReportedRegion(connection.Definition.ProductId))
        {
            RequireReady(connection);
            if (connection.Definition.MatrixDimensions is not { } matrix ||
                colors.Count < 1 || colors.Count > RazerChromaWire.RowLimit || row >= matrix.Rows ||
                startColumn + colors.Count > matrix.Columns)
            {
                throw new ArgumentOutOfRangeException(nameof(colors));
            }
            var region = await GetLightingRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var rgb = RazerChromaWire.RowColors(colors);
            await SendRegionalFrameAsync(
                connection,
                Regional.CreateRow(
                    Regional.Profile, region, row, startColumn, rgb),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        var request = RazerHidLightingProtocol.SetCustomRow(connection.Definition, row, startColumn, colors);
        var singleRow = LightingRoutes.For(connection.Definition.ProductId).SingleRow;
        try
        {
            if (singleRow)
            {
                RequireReady(connection);
                if (await TrySendMatrixReportsAsync(connection, [request.Report], cancellationToken).ConfigureAwait(false))
                    return;
            }
            await ExecuteOnceWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (singleRow &&
            exception is not NotSupportedException && RazerHidLightingBaseline.IsDeviceFailure(exception))
        {
            await RecoverFrameLightingAsync(connection, exception).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Matrix rows only display while the device is on its custom-frame effect.
    /// A firmware effect otherwise keeps running and the row writes are ignored.
    /// </summary>
    public async Task SetCustomFrameEffectAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(connection);
        if (CapsLockOverlay.FnHeld(connection.InstanceId)) return;
        if (LightingRoutes.UsesReportedRegion(connection.Definition.ProductId))
        {
            var region = await GetLightingRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            await ExecuteEffectAsync(connection,
                new RazerHidRequest(LightingRoutes.WriteRegionEffect,
                    Regional.CreateEffect(region, RazerHidLightingEffect.Custom,
                        default, default, default)),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        if (RazerHidLightingProtocol.TryCreateCustomEffectRequest(connection) is not { } request) return;

        if (LightingRoutes.For(connection.Definition.ProductId).SwitchMode)
            await EnsureLightingDeviceModeAsync(connection,
                RazerHidStandardProtocol.DriverDeviceMode, cancellationToken).ConfigureAwait(false);
        await ExecuteEffectAsync(connection, request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Some devices need driver mode for custom frames and normal mode for firmware
    /// effects. Writing the mode it already has briefly blanks the ring, so only switch
    /// when the current mode is different or cannot be read.
    /// </summary>
    private async Task EnsureLightingDeviceModeAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken)
    {
        var current = await TryReadDeviceModeAsync(connection, cancellationToken).ConfigureAwait(false);
        if (current == mode)
            return;

        await ExecuteOnceWithoutResultAsync(connection,
            RazerHidStandardProtocol.SetDeviceMode(connection.Definition, mode),
            cancellationToken).ConfigureAwait(false);
    }


    public Task SetLedStateAsync(RazerHidDeviceConnection connection, RazerHidStorage storage, RazerHidLedZone ledId, bool enabled, CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return Task.CompletedTask;
        }
        RequireLightingZone(connection, ledId, capability => capability.CanWriteState, "LED state write");
        if (!SupportsStorageAndZone(connection.Definition,
            LightingRoutes.Led("set-led-state"), storage, ledId))
        {
            throw new NotSupportedException(
                $"Device {RazerHidDeviceDefinition.VendorId:X4}:{connection.Definition.ProductId:X4} does not support LED state storage {storage} on zone {ledId}.");
        }
        return ExecuteOnceWithoutResultAsync(connection,
            RazerHidStandardProtocol.SetLedState(connection.Definition, (byte)storage, (byte)ledId, enabled), cancellationToken);
    }

    public async Task<bool> GetLedStateAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return false;
        }
        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanReadState, "LED state read",
            LightingRoutes.Led("get-led-state"));
        return RazerHidStandardProtocol.ParseLedState(await ExecuteAsync(connection,
            RazerHidStandardProtocol.GetLedState(connection.Definition, (byte)storage, (byte)ledId),
            cancellationToken).ConfigureAwait(false), (byte)storage, (byte)ledId);
    }

    public async Task<RazerHidLightingEffect?> GetLedEffectAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return null;
        }
        if (LightingRoutes.UsesReportedRegion(connection.Definition.ProductId))
        {
            var region = await GetLightingRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var effect = Regional.ReadEffect(await ExecuteAsync(connection,
                new RazerHidRequest(LightingRoutes.ReadRegionEffect,
                    Regional.GetEffect(Regional.Profile, region)),
                cancellationToken).ConfigureAwait(false), out _, out _);
            return Regional.Decode(effect);
        }

        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanReadEffect, "classic LED effect read",
            LightingRoutes.Led("get-led-effect"));
        return LightingRoutes.ReadClassic(RazerHidStandardProtocol.ParseLedEffect(await ExecuteAsync(connection,
            RazerHidStandardProtocol.GetLedEffect(connection.Definition, (byte)storage, (byte)ledId),
            cancellationToken).ConfigureAwait(false), (byte)storage, (byte)ledId));
    }

    public Task SetLedEffectAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        RazerHidClassicLedEffect effect,
        CancellationToken cancellationToken = default) =>
        LightingHardwareControlDisabled
            ? Task.CompletedTask
            : SetLedEffectCoreAsync(connection, storage, ledId, effect, cancellationToken);

    private Task SetLedEffectCoreAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        RazerHidClassicLedEffect effect,
        CancellationToken cancellationToken)
    {
        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanWriteEffect, "classic LED effect write",
            LightingRoutes.Led("set-led-effect"));
        return ExecuteOnceWithoutResultAsync(connection,
            RazerHidStandardProtocol.SetLedEffect(connection.Definition, (byte)storage, (byte)ledId, effect),
            cancellationToken);
    }

    public async Task<RazerHidColor> GetLedColorAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return default;
        }
        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanReadColor, "LED color read",
            LightingRoutes.Led("get-led-color"));
        return RazerHidStandardProtocol.ParseLedColor(await ExecuteAsync(connection,
            RazerHidStandardProtocol.GetLedColor(connection.Definition, (byte)storage, (byte)ledId),
            cancellationToken).ConfigureAwait(false), (byte)storage, (byte)ledId);
    }

    public Task SetLedColorAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        RazerHidColor color,
        CancellationToken cancellationToken = default) =>
        LightingHardwareControlDisabled
            ? Task.CompletedTask
            : SetLedColorCoreAsync(connection, storage, ledId, color, cancellationToken);

    private Task SetLedColorCoreAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        RazerHidColor color,
        CancellationToken cancellationToken)
    {
        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanWriteColor, "LED color write",
            LightingRoutes.Led("set-led-color"));
        return ExecuteOnceWithoutResultAsync(connection,
            RazerHidStandardProtocol.SetLedColor(connection.Definition, (byte)storage, (byte)ledId, color),
            cancellationToken);
    }

    public Task SetLedBlinkingAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        CancellationToken cancellationToken = default) =>
        LightingHardwareControlDisabled
            ? Task.CompletedTask
            : SetLedBlinkingCoreAsync(connection, storage, ledId, cancellationToken);

    private Task SetLedBlinkingCoreAsync(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone ledId,
        CancellationToken cancellationToken)
    {
        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanWriteBlinking, "LED blinking write",
            LightingRoutes.Led("set-led-blinking"));
        return ExecuteOnceWithoutResultAsync(connection,
            RazerHidStandardProtocol.SetLedBlinking(connection.Definition, (byte)storage, (byte)ledId),
            cancellationToken);
    }

    public Task TriggerReactiveAsync(RazerHidDeviceConnection connection, CancellationToken cancellationToken = default) =>
        LightingHardwareControlDisabled
            ? Task.CompletedTask
            : ExecuteOnceWithoutResultAsync(connection,
                RazerMatrixWire.Effect(LightingRoutes.TriggerFormat).Encode(RazerHidLightingEffect.Reactive)
                    .Create(connection.Definition, LightingRoutes.Trigger), cancellationToken);

    private static void RequireLightingZone(
        RazerHidDeviceConnection connection,
        RazerHidLedZone zone,
        Func<RazerHidLightingZoneCapabilities, bool> predicate,
        string operation)
    {
        RequireReady(connection);
        if (!connection.LightingZones.TryGetValue(zone, out var capabilities) || !predicate(capabilities))
        {
            throw new NotSupportedException(
                $"Device {RazerHidDeviceDefinition.VendorId:X4}:{connection.Definition.ProductId:X4} does not support {operation} on zone {zone}.");
        }
    }

    private static RazerHidLedZone GetDefaultBrightnessZone(RazerHidDeviceConnection connection, bool write)
    {
        var defaultZone = connection.Definition.DefaultLedZone;
        bool Supports(RazerHidLightingZoneCapabilities capabilities) =>
            write ? capabilities.CanWriteBrightness : capabilities.CanReadBrightness;
        if (connection.LightingZones.TryGetValue(defaultZone, out var capabilities) && Supports(capabilities))
        {
            return defaultZone;
        }
        return connection.LightingZones.Values.Where(Supports).Select(item => item.Zone)
            .Order().FirstOrDefault(defaultZone);
    }

    private async Task<byte> GetLightingRegionAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (connection.LightingRegionId is { } cached)
        {
            return cached;
        }
        var request = RazerChromaWire.Regions.Create(connection.Definition, LightingRoutes.Regions);
        var region = Regional.FirstRegion(
            await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false));
        if (region != 0)
        {
            connection.LightingRegionId = region;
        }
        return region;
    }

    private static void RequireClassicLedOperation(
        RazerHidDeviceConnection connection,
        RazerHidStorage storage,
        RazerHidLedZone zone,
        Func<RazerHidLightingZoneCapabilities, bool> predicate,
        string operation,
        string builder)
    {
        RequireLightingZone(connection, zone, predicate, operation);
        if (!SupportsStorageAndZone(connection.Definition, builder, storage, zone))
        {
            throw new NotSupportedException(
                $"Device {RazerHidDeviceDefinition.VendorId:X4}:{connection.Definition.ProductId:X4} does not support {operation} with storage {storage} on zone {zone}.");
        }
    }
}
