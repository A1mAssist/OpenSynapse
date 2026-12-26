using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Applies the persisted cooling-pad fan and lighting settings through the same
/// 0D/0F commands the device page uses. Each setting is read first and skipped
/// when the device already reports the requested value.
/// </summary>
public sealed class CoolingPadProfileApplier : IDeviceProfileApplier
{
    internal enum Replay { Refresh, ProfileChange, CurveExit, HyperBoostExit, PhysicalButton }

    private static readonly DeviceCategory[] SupportedCategories = [DeviceCategory.CoolingPad];
    private readonly Func<DeviceDescriptor, CancellationToken, Task<RazerCoolingPadService?>> _connect;

    public CoolingPadProfileApplier(Action<string>? diagnostic = null)
        : this((_, cancellationToken) => RazerCoolingPadService.ConnectAsync(diagnostic, cancellationToken))
    {
    }

    public CoolingPadProfileApplier(
        Func<DeviceDescriptor, CancellationToken, Task<RazerCoolingPadService?>> connect)
    {
        _connect = connect ?? throw new ArgumentNullException(nameof(connect));
    }

    public IReadOnlyCollection<DeviceCategory> Categories => SupportedCategories;

    public async Task<ProfileDeviceApplyResult> ApplyAsync(
        DeviceProfileApplyContext context,
        CancellationToken cancellationToken) =>
        (await ApplyWithFanTargetAsync(context, cancellationToken)).Result;

    internal async Task<(ProfileDeviceApplyResult Result, int? TargetRpm)> ApplyWithFanTargetAsync(
        DeviceProfileApplyContext context,
        CancellationToken cancellationToken,
        Replay replay = Replay.ProfileChange,
        Func<bool>? suppressLighting = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Device.Category != DeviceCategory.CoolingPad)
        {
            return (new ProfileDeviceApplyResult(
                context.Device.Id, ProfileDeviceApplyStatus.Skipped, []), null);
        }

        var service = await _connect(context.Device, cancellationToken);
        if (service is null || service.ProductId != context.Device.ProductId)
        {
            return (new ProfileDeviceApplyResult(
                context.Device.Id,
                ProfileDeviceApplyStatus.Failed,
                [new ProfileSettingApplyResult(
                    "device",
                    ProfileSettingApplyStatus.Failed,
                    "The cooling pad is not available.")]), null);
        }

        var results = new List<ProfileSettingApplyResult>();
        var targetRpm = replay == Replay.PhysicalButton ? null :
            await ApplyFanAsync(context.Profile.CoolingPad, service, results, cancellationToken, replay);
        if (replay != Replay.HyperBoostExit && suppressLighting?.Invoke() != true)
            await ApplyLightingAsync(context.Profile.CoolingPad, service, results, cancellationToken);
        return (new ProfileDeviceApplyResult(context.Device.Id, Status(results), results), targetRpm);
    }

    private static async Task<int?> ApplyFanAsync(
        CoolingPadProfileSettings profile,
        RazerCoolingPadService service,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken,
        Replay replay)
    {
        const string key = "coolingpad.fan";
        if (string.IsNullOrWhiteSpace(profile.FanMode) && profile.FanTargetRpm is null) return null;

        // A custom curve has no firmware mode: the cooling-pad view model drives it
        // through the one-second ticker after the profile is loaded.
        if (service.HyperBoostActive || string.Equals(profile.FanMode, "Custom", StringComparison.OrdinalIgnoreCase))
        {
            results.Add(new(key, ProfileSettingApplyStatus.Skipped));
            return null;
        }

        try
        {
            // Older profiles can still be selected explicitly. Reconnecting is not
            // permission to stop the fan or overwrite a physical gear with Manual.
            if (string.IsNullOrWhiteSpace(profile.FanMode) ||
                string.Equals(profile.FanMode, "Manual", StringComparison.OrdinalIgnoreCase))
            {
                if (replay == Replay.Refresh)
                {
                    results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                    return null;
                }
                var target = RazerCoolingPadProtocol.QuantizeTargetRpm(profile.FanTargetRpm ??
                    throw new InvalidOperationException("A manual fan target is required."));
                if (await service.ReadTargetRpmAsync(cancellationToken) == target)
                {
                    results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                    return target;
                }

                var confirmed = await service.SetSpeedRpmAsync(target, cancellationToken);
                results.Add(new(key, ProfileSettingApplyStatus.Applied));
                return confirmed;
            }

            if (Enum.TryParse<RazerCoolingPadFixedMode>(profile.FanMode, true, out var fixedMode) &&
                Enum.IsDefined(fixedMode))
            {
                var off = fixedMode == RazerCoolingPadFixedMode.Off;
                if (off && (replay == Replay.Refresh || !string.Equals(profile.FanMode, "Off", StringComparison.OrdinalIgnoreCase)))
                {
                    results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                    return null;
                }
                var current = await service.ReadCoolingModeAsync(RazerCoolingPadProtocol.OwnerFor(fixedMode), cancellationToken);
                var presetRpm = FixedPresetTargetRpm(profile, fixedMode, service);
                // The physical button changes Fan1 independently of the owner's preset.
                // A refresh observes it; a selected profile with a saved speed restores it.
                if (current.ModeId == (byte)fixedMode && current.Rpm == presetRpm &&
                    (replay == Replay.Refresh ||
                     (replay == Replay.ProfileChange && !off && SavedRpm(profile, fixedMode) is null) ||
                     await service.ReadTargetRpmAsync(cancellationToken) == presetRpm))
                {
                    results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                    return null;
                }

                var previous = await service.ReadFanStateAsync(cancellationToken, checkFirmware: off);
                // The saved profile, last software command and physical gear can all differ.
                if (replay == Replay.Refresh && previous.Target is int running && running != current.Rpm &&
                    (running == FixedPresetTargetRpm(profile, RazerCoolingPadFixedMode.Low, service) ||
                     running == FixedPresetTargetRpm(profile, RazerCoolingPadFixedMode.Mid, service) ||
                     running == FixedPresetTargetRpm(profile, RazerCoolingPadFixedMode.High, service)))
                {
                    results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                    return null;
                }

                await service.SetFixedModeAsync(fixedMode, presetRpm, previous, cancellationToken);
                results.Add(new(key, ProfileSettingApplyStatus.Applied));
                // 0D:90 confirms the preset. Only 0D:81 confirms the Fan1 target.
                return null;
            }

            if (Enum.TryParse<RazerCoolingPadSmartMode>(profile.FanMode, true, out var smartMode) &&
                Enum.IsDefined(smartMode))
            {
                var firmwareState = await service.ReadCoolingModeAsync(
                    RazerCoolingPadProtocol.CoolingModeOwnerFirmware, cancellationToken);
                if (replay == Replay.Refresh && firmwareState.ModeId == (byte)smartMode)
                {
                    results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                    return null;
                }

                await service.SetSmartModeAsync(smartMode, cancellationToken);
                results.Add(new(key, ProfileSettingApplyStatus.Applied));
                return null; // A smart-mode acknowledgement only confirms the mode.
            }

            results.Add(new(
                key,
                ProfileSettingApplyStatus.Failed,
                $"Fan mode '{profile.FanMode}' is not recognized."));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            results.Add(service.HyperBoostActive
                ? new(key, ProfileSettingApplyStatus.Skipped)
                : new(key, ProfileSettingApplyStatus.Failed, exception.Message));
        }

        return null;
    }

    private static int? SavedRpm(CoolingPadProfileSettings? profile, RazerCoolingPadFixedMode mode) =>
        mode switch
        {
            RazerCoolingPadFixedMode.Low => profile?.FanLowRpm,
            RazerCoolingPadFixedMode.Mid => profile?.FanMidRpm,
            RazerCoolingPadFixedMode.High => profile?.FanHighRpm,
            _ => null,
        };

    internal static int FixedPresetTargetRpm(
        CoolingPadProfileSettings? profile,
        RazerCoolingPadFixedMode mode,
        RazerCoolingPadService service) =>
        SavedRpm(profile, mode) is { } rpm
            ? RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, rpm)
            : service.PresetRpmOrDefault(mode);

    private static async Task ApplyLightingAsync(
        CoolingPadProfileSettings profile,
        RazerCoolingPadService service,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        if (profile.LightingEnabled == false || string.IsNullOrWhiteSpace(profile.LightingEffect))
        {
            return;
        }

        const string key = "coolingpad.lighting";
        if (OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled)
        {
            results.Add(new(key, ProfileSettingApplyStatus.Skipped));
            return;
        }

        if (!TryReadLighting(profile, out var desired, out var error))
        {
            results.Add(new(key, ProfileSettingApplyStatus.Failed, error));
            return;
        }

        try
        {
            var current = await service.ReadLightingAsync(cancellationToken);
            if (current is not null &&
                current.BrightnessPercent == desired.Brightness &&
                current.EffectId == desired.EffectId &&
                current.Flags == desired.Flags &&
                current.Rate == desired.Rate &&
                current.Colors.SequenceEqual(desired.Colors))
            {
                results.Add(new(key, ProfileSettingApplyStatus.Skipped));
                return;
            }

            await service.SetLightingAsync(
                desired.Brightness,
                desired.EffectId,
                desired.Flags,
                desired.Rate,
                desired.Colors,
                cancellationToken);
            results.Add(new(key, ProfileSettingApplyStatus.Applied));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            results.Add(new(key, ProfileSettingApplyStatus.Failed, exception.Message));
        }
    }

    private static bool TryReadLighting(
        CoolingPadProfileSettings profile,
        out LightingValues values,
        out string error)
    {
        values = default;
        error = string.Empty;
        if (!byte.TryParse(
                profile.LightingEffect,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var effectId))
        {
            error = $"Lighting effect '{profile.LightingEffect}' is not a byte.";
            return false;
        }

        var parameters = profile.LightingParameters;
        if (!TryReadByte(parameters, "brightness", 0, 100, out var brightness, out error) ||
            !TryReadByte(parameters, "flags", 0, byte.MaxValue, out var flags, out error) ||
            !TryReadByte(parameters, "rate", 0, byte.MaxValue, out var rate, out error))
        {
            return false;
        }

        if (!TryReadColors(parameters, out var colors, out error))
        {
            return false;
        }

        if (effectId == 4)
        {
            // Profiles saved before the direction fix can contain the removed
            // Up/Down flags. Replay them as a supported horizontal direction.
            flags = RazerCoolingPadProtocol.LightingFlagsFor(
                effectId,
                RazerCoolingPadProtocol.LightingDirectionIndexFor(effectId, flags));
        }
        else if (effectId == 8 && flags == 0x0A && rate == 0 && colors.Length == 0)
        {
            // Older OpenSynapse builds saved Fire as 8/0A/0. Translate only that
            // preset on replay; keep imported raw effects and the document intact.
            effectId = 9;
            flags = RazerCoolingPadProtocol.LightingFlagsFor(effectId);
            rate = RazerCoolingPadProtocol.LightingRateFor(effectId);
        }

        values = new LightingValues(brightness, effectId, flags, rate, colors);
        return true;
    }

    private static bool TryReadByte(
        Dictionary<string, string>? parameters,
        string name,
        int minimum,
        int maximum,
        out byte value,
        out string error)
    {
        value = 0;
        error = string.Empty;
        if (parameters is not null &&
            parameters.TryGetValue(name, out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= minimum && parsed <= maximum)
        {
            value = (byte)parsed;
            return true;
        }

        error = $"Lighting parameter '{name}' must be {minimum}-{maximum}.";
        return false;
    }

    private static bool TryReadColors(
        Dictionary<string, string>? parameters,
        out byte[] colors,
        out string error)
    {
        colors = [];
        error = string.Empty;
        if (parameters is null || !parameters.TryGetValue("colors", out var text) ||
            string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var parts = text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var parsed = new byte[parts.Length];
        for (var index = 0; index < parts.Length; index++)
        {
            if (!byte.TryParse(parts[index], NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out parsed[index]))
            {
                error = "Lighting colors must be comma-separated bytes.";
                return false;
            }
        }

        if (parsed.Length % 3 != 0)
        {
            error = "Lighting colors must contain RGB triples.";
            return false;
        }

        colors = parsed;
        return true;
    }

    private static ProfileDeviceApplyStatus Status(List<ProfileSettingApplyResult> results) =>
        results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed
            : results.Any(item => item.Status is ProfileSettingApplyStatus.Applied or
                ProfileSettingApplyStatus.AppliedUnverified)
                ? ProfileDeviceApplyStatus.Applied
                : ProfileDeviceApplyStatus.Skipped;

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or TimeoutException or
            System.ComponentModel.Win32Exception;

    private readonly record struct LightingValues(
        byte Brightness,
        byte EffectId,
        byte Flags,
        byte Rate,
        byte[] Colors);
}
