using System.Globalization;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly HashSet<string> _restoredLightingEndpoints =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A wake can keep the endpoint path while the firmware forgot its frame.</summary>
    internal void InvalidateInitialLightingRestore() => _restoredLightingEndpoints.Clear();

    internal async Task RestoreInitialLightingAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? excludedInstanceIds = null,
        PowerSourceKind? powerSource = null)
    {
        if (LightingHardwareControlPolicy.IsDisabled)
        {
            return;
        }
        // Boot can enumerate the dock and the wireless mouse at different times.
        // Remember each endpoint instead of treating the first discovery as final,
        // otherwise a device that appears one refresh later never gets its profile.
        var liveEndpoints = connections
            .Where(connection => connection.IsReady)
            .Select(EndpointKey)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        _restoredLightingEndpoints.IntersectWith(liveEndpoints);
        if (!_displayLightingAvailable || connections.Count == 0 || StudioLightingActive?.Invoke() == true)
        {
            return;
        }

        var pending = connections
            .Where(connection => connection.IsReady &&
                excludedInstanceIds?.Contains(connection.InstanceId) != true &&
                !IsDeviceExcluded(connection) &&
                !_restoredLightingEndpoints.Contains(EndpointKey(connection)) &&
                !IsSoftwareLightingRunning(connection))
            .ToArray();
        if (pending.Length == 0)
        {
            return;
        }

        var pendingEndpoints = pending.Select(EndpointKey).ToArray();
        var pendingInstanceIds = pending
            .Select(connection => connection.InstanceId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var endpoint in pendingEndpoints)
        {
            _restoredLightingEndpoints.Add(endpoint);
        }

        var failedEndpoints = new List<string>();
        try
        {
            // A tray start has no selected device, so nothing used to replay the
            // saved lighting profiles until the user clicked a row.
            _diagnosticLog.TryWrite(
                "razer-hid",
                $"initial lighting restore for {pending.Length} new device(s): " +
                string.Join(",", pending.Select(connection => $"{connection.Definition.ProductId:X4}")) +
                $"; power={powerSource?.ToString() ?? "unknown"}");
            var failedInstanceIds = await _softwareLightingOwner.RestoreAsync(
                connections, SelectedDevice, cancellationToken, pendingInstanceIds).ConfigureAwait(true);
            if (failedInstanceIds.Count > 0)
            {
                failedEndpoints.AddRange(pending
                    .Where(connection => failedInstanceIds.Contains(connection.InstanceId))
                    .Select(EndpointKey));
                _diagnosticLog.TryWrite(
                    "razer-hid",
                    $"initial lighting restore failed for {failedEndpoints.Count} device(s); will retry");
            }
        }
        catch (OperationCanceledException)
        {
            failedEndpoints.AddRange(pendingEndpoints);
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite(
                "razer-hid",
                $"initial lighting restore failed: {exception.Message}");
            failedEndpoints.AddRange(pendingEndpoints);
        }
        finally
        {
            // A failed or cancelled write must retry on the next refresh; a device
            // with no saved profile counts as restored.
            foreach (var endpoint in failedEndpoints)
            {
                _restoredLightingEndpoints.Remove(endpoint);
            }
        }
    }

    private static string EndpointKey(RazerHidDeviceConnection connection) =>
        $"{connection.InstanceId}|{connection.DevicePath}";

    private bool IsSoftwareLightingRunning(RazerHidDeviceConnection connection) =>
        _softwareLightingOwner.HasRunning(connection.InstanceId) ||
        SelectedDevice is { } selected &&
        StringComparer.OrdinalIgnoreCase.Equals(selected.InstanceId, connection.InstanceId) &&
        selected.HasRunningSoftwareLighting;

    private async Task<bool> SaveLightingAsync(
        RazerHidDeviceConnection connection,
        PowerSourceKind powerState,
        RazerHidLedZone zone,
        LightingProfile profile,
        CancellationToken cancellationToken)
    {
        var active = GetDeviceProfileDefinition(connection);
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        if (ProfileDeviceBindings.IsExcluded(active, key))
        {
            return false;
        }
        var zoneKey = ((byte)zone).ToString(CultureInfo.InvariantCulture);
        var defaultZoneKey = ((byte)connection.Definition.DefaultLedZone).ToString(CultureInfo.InvariantCulture);
        PowerProfileOverrides? power = powerState switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter,
            PowerSourceKind.Battery => active.OnBattery,
            _ => null,
        };

        Dictionary<string, LightingProfile> target;
        LightingProfile? previous = null;
        var hadPrevious = false;
        if (power is null)
        {
            if (!active.Devices.TryGetValue(key, out var settings))
            {
                settings = new DeviceProfileSettings();
                active.Devices[key] = settings;
            }

            MigrateLegacyLighting(settings.Lighting, settings.LightingZones, zoneKey, defaultZoneKey);
            hadPrevious = settings.LightingZones.TryGetValue(zoneKey, out previous);
            settings.LightingZones[zoneKey] = CloneLightingProfile(profile);
            target = settings.LightingZones;
        }
        else
        {
            if (!power.RazerHidLightingZones.TryGetValue(key, out var zones))
            {
                zones = new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase);
                power.RazerHidLightingZones[key] = zones;
            }

            if (power.RazerHidLighting.TryGetValue(key, out var legacy))
            {
                MigrateLegacyLighting(legacy, zones, zoneKey, defaultZoneKey);
            }
            hadPrevious = zones.TryGetValue(zoneKey, out previous);
            zones[zoneKey] = CloneLightingProfile(profile);
            target = zones;
        }

        if (await _saveProfileAsync(cancellationToken))
        {
            return true;
        }

        if (hadPrevious && previous is not null)
        {
            target[zoneKey] = previous;
        }
        else
        {
            target.Remove(zoneKey);
        }

        return false;
    }

    private async Task<bool> SaveLightingBrightnessAsync(
        RazerHidDeviceConnection connection,
        PowerSourceKind powerState,
        RazerHidLedZone zone,
        LightingProfile editorProfile,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!editorProfile.Parameters.TryGetValue("brightness", out var rawBrightness) ||
            !byte.TryParse(rawBrightness, NumberStyles.Integer, CultureInfo.InvariantCulture, out var brightness))
        {
            return false;
        }
        var rollback = SetLightingBrightness(
            GetDeviceProfileDefinition(connection), connection, powerState, zone, brightness, editorProfile);
        if (_saveProfileAsync is null)
        {
            rollback();
            return false;
        }
        try
        {
            if (await _saveProfileAsync(cancellationToken))
                return true;
        }
        catch
        {
            rollback();
            throw;
        }
        rollback();
        return false;
    }

    /// <summary>
    /// Updates only brightness within the active device/power layer and returns
    /// the inverse edit for a failed or cancelled persistence attempt.
    /// </summary>
    internal static Action SetLightingBrightness(
        ProfileDefinition active,
        RazerHidDeviceConnection connection,
        PowerSourceKind powerState,
        RazerHidLedZone zone,
        byte brightness,
        LightingProfile? fallbackProfile = null)
    {
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        if (ProfileDeviceBindings.IsExcluded(active, key))
        {
            return () => { };
        }
        var zoneKey = ((byte)zone).ToString(CultureInfo.InvariantCulture);
        var defaultZoneKey = ((byte)connection.Definition.DefaultLedZone).ToString(CultureInfo.InvariantCulture);
        var brightnessText = brightness.ToString(CultureInfo.InvariantCulture);
        var power = powerState switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter,
            PowerSourceKind.Battery => active.OnBattery,
            _ => null,
        };

        if (power is null)
        {
            var createdDevice = !active.Devices.TryGetValue(key, out var settings);
            if (createdDevice)
                active.Devices[key] = settings = new DeviceProfileSettings();
            var target = settings!.LightingZones;
            var hadPrevious = target.TryGetValue(zoneKey, out var previous);
            if (!hadPrevious)
                MigrateLegacyLighting(settings.Lighting, target, zoneKey, defaultZoneKey);
            var existing = target.GetValueOrDefault(zoneKey);
            var updated = existing is not null
                ? CloneLightingProfile(existing)
                : fallbackProfile is not null
                    ? CloneLightingProfile(fallbackProfile)
                    : new LightingProfile();
            updated.Parameters["zone"] = zoneKey;
            updated.Parameters["brightness"] = brightnessText;
            target[zoneKey] = updated;
            return () =>
            {
                if (createdDevice)
                {
                    active.Devices.Remove(key);
                    return;
                }
                if (hadPrevious) target[zoneKey] = previous!;
                else target.Remove(zoneKey);
            };
        }

        var createdZones = !power.RazerHidLightingZones.TryGetValue(key, out var zones);
        if (createdZones)
        {
            zones = new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase);
            power.RazerHidLightingZones[key] = zones;
        }
        var hadZone = zones!.TryGetValue(zoneKey, out var prior);
        if (!hadZone && power.RazerHidLighting.TryGetValue(key, out var legacy))
            MigrateLegacyLighting(legacy, zones, zoneKey, defaultZoneKey);
        var current = zones.GetValueOrDefault(zoneKey);
        var next = current is not null
            ? CloneLightingProfile(current)
            : fallbackProfile is not null
                ? CloneLightingProfile(fallbackProfile)
                : new LightingProfile();
        next.Parameters["zone"] = zoneKey;
        next.Parameters["brightness"] = brightnessText;
        zones[zoneKey] = next;
        return () =>
        {
            if (createdZones)
            {
                power.RazerHidLightingZones.Remove(key);
                return;
            }
            if (hadZone) zones[zoneKey] = prior!;
            else zones.Remove(zoneKey);
        };
    }

    internal async Task RestoreStudioHardwareLightingAsync(RazerHidDeviceConnection connection)
    {
        if (_deviceService is not { } service) return;
        var usesSoftwareBrightness = RazerGlitterLightingProtocol.UsesSoftwareBrightness(
            connection.Definition.ProductId);
        var restore = new List<(RazerHidLedZone Zone, bool EnableState, byte? Brightness)>();
        foreach (var (zone, capabilities) in connection.LightingZones)
        {
            // Shutdown writes the off state while the profile keeps the intended
            // on state. Restore it before the next frame, but never revive a zone
            // the saved profile explicitly turned off.
            var profile = ResolveLightingProfile(connection, zone);
            if (IsLightingProfileDisabled(profile)) continue;
            var brightness = ParseBrightness(profile);
            var restoreBrightness = !usesSoftwareBrightness && capabilities.CanWriteBrightness
                ? brightness
                : null;
            if (!capabilities.CanWriteState && restoreBrightness is null)
                continue;
            restore.Add((zone, capabilities.CanWriteState, restoreBrightness));
        }
        foreach (var (zone, enableState, brightness) in restore)
        {
            if (enableState)
            {
                try
                {
                    await service.SetLedStateAsync(connection, connection.Definition.DefaultStorage,
                        zone, true, CancellationToken.None);
                }
                catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
                {
                    _diagnosticLog.TryWrite("razer-hid",
                        $"Studio LED restore skipped for {connection.Definition.ProductId:X4}/{zone}: {exception.Message}");
                }
            }
            if (brightness is not { } savedBrightness) continue;
            try
            {
                await service.SetBrightnessAsync(connection, savedBrightness,
                    connection.Definition.DefaultStorage, zone, CancellationToken.None);
            }
            catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
            {
                _diagnosticLog.TryWrite("razer-hid",
                    $"Studio brightness restore skipped for {connection.Definition.ProductId:X4}/{zone}: {exception.Message}");
            }
        }
    }

    internal byte? GetSavedLightingBrightness(RazerHidDeviceConnection connection, RazerHidLedZone zone)
    {
        var profile = ResolveLightingProfile(connection, zone);
        return ParseBrightness(profile);
    }

    private static byte? ParseBrightness(LightingProfile? profile)
    {
        return profile?.Parameters.TryGetValue("brightness", out var raw) == true &&
            byte.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var brightness)
                ? brightness
                : null;
    }

    private LightingProfile? ResolveLightingProfile(
        RazerHidDeviceConnection connection, RazerHidLedZone zone) =>
        ProfileResolver.ResolveRazerHidLighting(
            GetDeviceProfileDocument(connection),
            connection.ToDescriptor(),
            _currentPowerSource(),
            ((byte)zone).ToString(CultureInfo.InvariantCulture),
            ((byte)connection.Definition.DefaultLedZone).ToString(CultureInfo.InvariantCulture));

    private static bool IsLightingProfileDisabled(LightingProfile? profile) =>
        profile is not null &&
        (StringComparer.OrdinalIgnoreCase.Equals(profile.Effect, nameof(RazerHidLightingEffect.Off)) ||
         profile.Parameters.TryGetValue("enabled", out var raw) &&
         bool.TryParse(raw, out var enabled) && !enabled);

    private static void MigrateLegacyLighting(
        LightingProfile legacy,
        IDictionary<string, LightingProfile> zones,
        string zoneKey,
        string defaultZoneKey)
    {
        if (legacy is null ||
            legacy.Parameters is null ||
            (string.IsNullOrWhiteSpace(legacy.Effect) && legacy.Parameters.Count == 0) ||
            zones.ContainsKey(zoneKey))
        {
            return;
        }

        var legacyZone = legacy.Parameters.TryGetValue("zone", out var rawZone)
            ? rawZone
            : defaultZoneKey;
        if (StringComparer.OrdinalIgnoreCase.Equals(legacyZone, zoneKey))
        {
            zones[zoneKey] = CloneLightingProfile(legacy);
        }
    }
}
