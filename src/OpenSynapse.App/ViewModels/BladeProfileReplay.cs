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
        var result = await settings.ApplyAsync(document, [blade], telemetry, reader, power.Kind, token,
            applyKeyboardBrightness: displayAvailable, coolingPadConnected: coolingPadConnected,
            padlessHyperBoostAccepted: padlessHyperBoostAccepted,
            adapterPowerVerified: PowerSourceResolver.IsVerifiedFullPower(power),
            displayController: displayController, applyBladeTuningAsync: applyTuning);
        var lightingError = await lighting.ApplyLoadedProfileAsync(blade, power.Kind, token,
            restoreFromStudio: forceLighting, document: document, bladeOnly: true);
        var fanResult = liteMode ? new BladeFanProfileApplyResult(null, Changed: false) :
            await fan.ApplyProfileAsync(blade, power.Kind, token, document: document,
                effectivePerformanceMode: result.EffectiveBladePerformanceMode ?? telemetry.BladePerformanceMode);
        var errors = result.Errors.Select(DeviceErrorPresenter.FormatBladeModes)
            .Concat(lightingError is null ? [] : new[] { lightingError })
            .Concat(fanResult.Error is null ? [] : new[] { fanResult.Error });
        var text = string.Join("; ", errors);
        return (result.Succeeded && lightingError is null && fanResult.Error is null,
            text.Length == 0 ? null : text, result.AppliedCount > 0 || fanResult.Changed);
    }
}
