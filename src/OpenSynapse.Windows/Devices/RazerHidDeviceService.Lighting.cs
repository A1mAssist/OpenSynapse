using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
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
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var leviathanRequest = RazerHidStandardProtocol.Create(connection.Definition,
                "razer_chroma_extended_matrix_get_brightness", 0x03, 0x0F, 0x84,
                [(byte)RazerHidStorage.Temporary, region]);
            var leviathanArguments = RazerHidStandardProtocol.Arguments(await ExecuteAsync(connection,
                leviathanRequest, cancellationToken).ConfigureAwait(false), 3);
            return leviathanArguments[2];
        }

        const string extendedBrightnessRead = "razer_chroma_extended_matrix_get_brightness";
        var request = RazerHidLightingProtocol.GetBrightness(connection.Definition, storage, zone);
        byte[] response;
        try
        {
            response = await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            (exception is NotSupportedException or RazerDeviceTimeoutException) &&
            !IsWirelessLinkDownFailure(exception) &&
            zone == RazerHidLedZone.All &&
            request.BuilderName == extendedBrightnessRead)
        {
            // Some firmware answers the all-LED selector with busy/silent; a concrete zone still answers.
            var fallback = connection.LightingZones.Values
                .Where(item => item.Zone != RazerHidLedZone.All && item.CanReadBrightness)
                .MinBy(item => item.Zone);
            if (fallback is not null)
            {
                request = RazerHidLightingProtocol.GetBrightness(connection.Definition, storage, fallback.Zone);
            }
            else
            {
                // rzDevice25 resolves All to the first firmware-reported region for reads only.
                var regions = await ExecuteAsync(connection,
                    new RazerHidRequest(
                        "razer_chroma_extended_matrix_get_region_ids",
                        RazerLegacyChromaProtocol.GetRegionIds(MiddlewareTransactionId)),
                    cancellationToken).ConfigureAwait(false);
                if (RazerLegacyChromaProtocol.ReadFirstRegionId(regions) is not { } region || region == 0) throw;
                request = RazerHidStandardProtocol.Create(connection.Definition,
                    extendedBrightnessRead, 0x03, 0x0F, 0x84,
                    [(byte)(storage ?? connection.Definition.DefaultStorage), region]);
            }
            response = await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false);
        }
        var arguments = RazerHidStandardProtocol.Arguments(response,
            request.BuilderName == "razer_chroma_misc_get_dock_brightness" ? (byte)1 : (byte)2);
        return request.BuilderName switch
        {
            "razer_chroma_misc_get_dock_brightness" => arguments[0],
            "razer_chroma_misc_get_blade_brightness" => arguments[1],
            _ => arguments[2],
        };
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
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            await ExecuteOnceWithoutResultAsync(connection, RazerHidStandardProtocol.Create(connection.Definition,
                "razer_chroma_extended_matrix_brightness", 0x03, 0x0F, 0x04,
                [(byte)RazerHidStorage.Temporary, region, brightness]), cancellationToken).ConfigureAwait(false);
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
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            // The soundbar's effect write needs the region it reports, not the enum's All
            // placeholder, so it bypasses the RazerHid zone resolution below.
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            await ExecuteEffectAsync(connection,
                new RazerHidRequest("razer_chroma_extended_matrix_effect_leviathan",
                    LeviathanV2XProtocol.CreateEffect(region, settings.Effect, settings.Direction,
                        settings.Primary, settings.Secondary)),
                cancellationToken).ConfigureAwait(false);
            LightingEffectApplied?.Invoke(connection, settings);
            return;
        }

        var zone = RazerHidLightingProtocol.ResolveEffectZone(
            connection.Definition, settings.Effect, settings.Storage, settings.Zone);
        RequireLightingZone(connection, zone,
            capability => capability.LightingEffects.Contains(settings.Effect), "lighting effect");
        if (connection.Definition.ProductId == 0x00A4)
        {
            // Mouse Dock Pro ignores custom frames outside driver mode and firmware effects inside it.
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
                    // The mode write may have reached the dock even if its receipt was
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
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            RequireReady(connection);
            if (connection.Definition.MatrixDimensions is not { } matrix ||
                colors.Count is < 1 or > 25 || row >= matrix.Rows ||
                startColumn + colors.Count > matrix.Columns)
            {
                throw new ArgumentOutOfRangeException(nameof(colors));
            }
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var rgb = new byte[colors.Count * 3];
            for (var index = 0; index < colors.Count; index++)
            {
                var offset = index * 3;
                rgb[offset] = colors[index].Red;
                rgb[offset + 1] = colors[index].Green;
                rgb[offset + 2] = colors[index].Blue;
            }
            await SendLeviathanFrameAsync(
                connection,
                LeviathanV2XProtocol.CreateSetCustomFrame(
                    LeviathanV2XProtocol.LightingProfile, region, row, startColumn, rgb),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        if (UsesGlitterFrames(connection))
        {
            RequireReady(connection);
            var frame = RazerGlitterLightingProtocol.CreateRow(
                connection.Definition, row, startColumn, colors);
            try
            {
                await SendGlitterFrameAsync(connection, frame, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (InvalidOperationException exception)
            {
                await RecoverGlitterLightingAsync(connection, exception).ConfigureAwait(false);
                throw;
            }
        }
        await ExecuteOnceWithoutResultAsync(connection,
            RazerHidLightingProtocol.SetCustomRow(connection.Definition, row, startColumn, colors),
            cancellationToken).ConfigureAwait(false);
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
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            await ExecuteEffectAsync(connection,
                new RazerHidRequest("razer_chroma_extended_matrix_effect_leviathan",
                    LeviathanV2XProtocol.CreateEffect(region, RazerHidLightingEffect.Custom,
                        default, default, default)),
                cancellationToken).ConfigureAwait(false);
            return;
        }
        if (RazerGlitterLightingProtocol.IsGlitterDevice(connection.Definition.ProductId) &&
            connection.FrameDevicePaths.Count == 0)
        {
            throw new InvalidOperationException(
                $"RazerHid device 1532:{connection.Definition.ProductId:X4} has no usable Glitter frame interface.");
        }
        if (RazerHidLightingProtocol.TryCreateCustomEffectRequest(connection) is not { } request) return;

        if (connection.Definition.ProductId == 0x00A4)
            await EnsureLightingDeviceModeAsync(connection,
                RazerHidStandardProtocol.DriverDeviceMode, cancellationToken).ConfigureAwait(false);
        await ExecuteEffectAsync(connection, request, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Mouse Dock Pro needs driver mode for custom frames and normal mode for firmware
    /// effects. Writing the mode it already has briefly blanks the ring, so only switch
    /// when the current mode is different or cannot be read.
    /// </summary>
    private async Task EnsureLightingDeviceModeAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken)
    {
        if (connection.Definition.ProductId != 0x00A4)
            return;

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
            "razer_chroma_standard_set_led_state", storage, ledId))
        {
            throw new NotSupportedException(
                $"RazerHid device 1532:{connection.Definition.ProductId:X4} does not support LED state storage {storage} on zone {ledId}.");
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
            "razer_chroma_standard_get_led_state");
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
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            var effect = LeviathanV2XProtocol.ReadEffect(await ExecuteAsync(connection,
                new RazerHidRequest("razer_chroma_extended_matrix_effect_leviathan_read",
                    LeviathanV2XProtocol.CreateGetEffect(LeviathanV2XProtocol.ReadProfile, region)),
                cancellationToken).ConfigureAwait(false), out _, out _);
            return effect switch
            {
                0x00 => RazerHidLightingEffect.Off,
                0x01 => RazerHidLightingEffect.Static,
                0x02 => RazerHidLightingEffect.BreathingDual,
                0x03 => RazerHidLightingEffect.Spectrum,
                0x04 => RazerHidLightingEffect.Wave,
                0x08 => RazerHidLightingEffect.Custom,
                _ => null,
            };
        }

        RequireClassicLedOperation(connection, storage, ledId,
            capability => capability.CanReadEffect, "classic LED effect read",
            "razer_chroma_standard_get_led_effect");
        return RazerHidStandardProtocol.ParseLedEffect(await ExecuteAsync(connection,
            RazerHidStandardProtocol.GetLedEffect(connection.Definition, (byte)storage, (byte)ledId),
            cancellationToken).ConfigureAwait(false), (byte)storage, (byte)ledId) switch
        {
            RazerHidClassicLedEffect.Static => RazerHidLightingEffect.Static,
            RazerHidClassicLedEffect.Blinking => RazerHidLightingEffect.Blinking,
            RazerHidClassicLedEffect.Breathing => RazerHidLightingEffect.BreathingSingle,
            RazerHidClassicLedEffect.Spectrum => RazerHidLightingEffect.Spectrum,
            _ => null,
        };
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
            "razer_chroma_standard_set_led_effect");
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
            "razer_chroma_standard_get_led_rgb");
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
            "razer_chroma_standard_set_led_rgb");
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
            "razer_chroma_standard_set_led_blinking");
        return ExecuteOnceWithoutResultAsync(connection,
            RazerHidStandardProtocol.SetLedBlinking(connection.Definition, (byte)storage, (byte)ledId),
            cancellationToken);
    }

    public Task TriggerReactiveAsync(RazerHidDeviceConnection connection, CancellationToken cancellationToken = default) =>
        LightingHardwareControlDisabled
            ? Task.CompletedTask
            : ExecuteOnceWithoutResultAsync(connection, RazerHidStandardProtocol.Create(connection.Definition,
                "razer_chroma_misc_matrix_reactive_trigger", 0x05, 0x03, 0x0A,
                [0x02, 0x00, 0x00, 0x00, 0x00]), cancellationToken);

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
                $"RazerHid device 1532:{connection.Definition.ProductId:X4} does not support {operation} on zone {zone}.");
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

    private async Task<byte> GetLeviathanRegionAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (connection.LeviathanRegionId is { } cached)
        {
            return cached;
        }
        var request = RazerHidStandardProtocol.Create(connection.Definition,
            "razer_chroma_extended_matrix_get_region_ids", 0x50, 0x0F, 0x80, []);
        var region = LeviathanV2XProtocol.ReadFirstRegion(
            await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false));
        if (region != 0)
        {
            connection.LeviathanRegionId = region;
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
                $"RazerHid device 1532:{connection.Definition.ProductId:X4} does not support {operation} with storage {storage} on zone {zone}.");
        }
    }
}
