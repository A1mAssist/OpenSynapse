using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App.ViewModels;

internal sealed class BladeProfileReplay(VerifiedProfileApplier settings, IRazerDeviceTelemetryReader reader,
    FanWorkspace fan, LightingWorkspace lighting, bool liteMode)
{
    internal async Task<string?> PrepareFansAsync(ProfileDocument document, DeviceDescriptor blade,
        RazerDeviceTelemetry telemetry, PowerSourceResolver.PowerSourceEvidence power,
        bool coolingPadConnected, bool padlessHyperBoostAccepted)
    {
        var mode = ProfileResolver.Resolve(document, blade, power.Kind).Blade.PerformanceMode;
        if (mode is byte raw && Enum.IsDefined(typeof(BladePerformanceMode), raw) &&
            BladeModelCapabilities.RequiresAutomaticFanControl(blade.ProductId, (BladePerformanceMode)raw) &&
            telemetry.BladePerformanceMode is not null && PowerSourceResolver.IsVerifiedFullPower(power) &&
            (coolingPadConnected || padlessHyperBoostAccepted))
            return await fan.StopAsync("hyperboost-profile", restoreAutomatic: true);
        return null;
    }

    internal async Task<(bool Succeeded, string? Error, bool Changed)> ApplyRuleAsync(
        ProfileDocument document, DeviceDescriptor blade, RazerDeviceTelemetry telemetry,
        PowerSourceResolver.PowerSourceEvidence power, bool displayAvailable, bool forceLighting,
        bool coolingPadConnected, bool padlessHyperBoostAccepted, IInternalDisplayController? displayController,
        Func<BladeProfileSettings, BladePerformanceMode?, CancellationToken, Task<int>>? applyTuning, CancellationToken token)
    {
        var stopError = await PrepareFansAsync(document, blade, telemetry, power, coolingPadConnected, padlessHyperBoostAccepted);
        if (stopError is not null) return (false, stopError, false);
        var (result, fanResult) = await ApplyAsync(document, [blade], telemetry, power.Kind, token,
            displayAvailable, coolingPadConnected, padlessHyperBoostAccepted,
            PowerSourceResolver.IsVerifiedFullPower(power), displayController, applyTuning);
        var lightingError = await lighting.ApplyLoadedProfileAsync(blade, power.Kind, token,
            restoreFromStudio: forceLighting, document: document, bladeOnly: true);
        var errors = result.Errors.Select(DeviceErrorPresenter.FormatBladeModes)
            .Concat(lightingError is null ? [] : new[] { lightingError })
            .Concat(fanResult.Error is null ? [] : new[] { fanResult.Error });
        var text = string.Join("; ", errors);
        return (result.Succeeded && lightingError is null && fanResult.Error is null,
            text.Length == 0 ? null : text, result.AppliedCount > 0 || fanResult.Changed);
    }

    internal async Task<(ProfileApplyResult Result, BladeFanProfileApplyResult Fan)> ApplyAsync(
        ProfileDocument document, IReadOnlyList<DeviceDescriptor> devices, RazerDeviceTelemetry telemetry,
        PowerSourceKind power, CancellationToken token, bool displayAvailable, bool coolingPadConnected,
        bool padlessHyperBoostAccepted, bool adapterPowerVerified, IInternalDisplayController? displayController,
        Func<BladeProfileSettings, BladePerformanceMode?, CancellationToken, Task<int>>? applyTuning, bool applyFans = true)
    {
        var blade = devices.FirstOrDefault(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
        var resolvedBladeProfile = blade is { Access: DeviceAccessState.Available }
            ? ProfileResolver.Resolve(document, blade, power).Blade : null;
        var result = await settings.ApplyAsync(document, devices, telemetry, reader, power, token,
            applyKeyboardBrightness: displayAvailable, coolingPadConnected: coolingPadConnected,
            padlessHyperBoostAccepted: padlessHyperBoostAccepted, adapterPowerVerified: adapterPowerVerified,
            displayController: displayController);
        var blocked = result.Errors.Any(error => error.StartsWith("Blade", StringComparison.OrdinalIgnoreCase));
        var fanResult = liteMode || !applyFans ? new BladeFanProfileApplyResult(null, Changed: false) : blocked
            ? new BladeFanProfileApplyResult(await fan.StopAsync("profile-error"), Changed: true)
            : await fan.ApplyProfileAsync(blade, power, token, document: document,
                effectivePerformanceMode: result.EffectiveBladePerformanceMode ?? telemetry.BladePerformanceMode);
        // Fan startup can rewrite the EC mode; the full first write must finish before XTU.
        if (!liteMode && !blocked && fanResult.Error is null && applyTuning is not null && resolvedBladeProfile is { } profile &&
            (profile.GpuCoreClockOffsetMhz is not null || profile.GpuMemoryClockOffsetMhz is not null ||
             profile.GpuCoreClockLimitMhz is not null || profile.CpuCurveOffset is not null || CpuPowerLimitProfile.Read(profile) is not null))
        {
            try
            {
                token.ThrowIfCancellationRequested();
                result = result with { AppliedCount = result.AppliedCount +
                    await applyTuning(profile, result.EffectiveBladePerformanceMode, token) };
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or
                UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                result = result with { Errors = [.. result.Errors, $"Blade tuning: {exception.Message}"] };
            }
        }
        return (result, fanResult);
    }
}
