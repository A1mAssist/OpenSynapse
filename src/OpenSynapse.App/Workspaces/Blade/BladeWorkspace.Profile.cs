using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BladeWorkspace
{
    /// <summary>The power-state layer the current page edits without an explicit tab.</summary>
    internal BladeProfileSettings EditablePlatformProfile =>
        CurrentPowerOverrides?.Blade ?? GetActiveProfile().Global.Blade;

    private Task SavePlatformSettingAsync<T>(
        Func<T> read,
        Action<T> write,
        T value,
        Func<T, CancellationToken, Task>? restoreHardwareAsync,
        CancellationToken cancellationToken) =>
        ProfileSettingEdit.ApplyAsync(
            read,
            write,
            value,
            _ => Task.CompletedTask,
            SaveProfileAsync,
            restoreHardwareAsync,
            cancellationToken);

    private async Task RestoreStartupAnimationAsync(
        bool value,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeStartupAnimationAsync(
            ActiveDescriptors, value, cancellationToken);

    private async Task RestoreAutoSleepAsync(
        int seconds,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeAutoSleepAsync(
            ActiveDescriptors, seconds > 0, cancellationToken);

    private async Task RestoreTimeToDimAsync(
        int seconds,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeTimeToDimAsync(
            ActiveDescriptors, seconds, cancellationToken);

    private async Task RestoreIndicatorLedAsync(
        bool value,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeIndicatorLedAsync(
            ActiveDescriptors, value, cancellationToken);

    private async Task RestoreGpuCardDetectionAsync(
        bool value,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeGpuCardDetectionAsync(
            ActiveDescriptors, value, cancellationToken);

    private async Task RestoreNativeDisplayModeAsync(
        bool fullHd,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeNativeDisplayModeAsync(
            ActiveDescriptors,
            fullHd ? BladeNativeDisplayMode.Fhd : BladeNativeDisplayMode.Uhd,
            cancellationToken);

    private async Task RestoreLocalDimmingAsync(
        bool value,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeLocalDimmingAsync(
            ActiveDescriptors, value, cancellationToken);

    private async Task RestoreCpuPowerBoostAsync(
        byte value,
        CancellationToken cancellationToken) =>
        await _deviceTelemetryReader.SetBladeCpuPowerBoostAsync(
            ActiveDescriptors, value != 0, cancellationToken);

    /// <summary>
    /// Applies the tuning values that live outside the Blade HID report. The
    /// page writes these through the privileged service; profile replay must use
    /// the same commands instead of silently skipping them.
    /// </summary>
    [NotProfileScoped]
    internal async Task<int> ApplyProfileTuningAsync(
        BladeProfileSettings profile,
        BladePerformanceMode? effectivePerformanceMode,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var applied = 0;

        if (profile.GpuCoreClockOffsetMhz is not null ||
            profile.GpuMemoryClockOffsetMhz is not null)
        {
            var result = await OpenSynapseServiceClient.ApplyGpuClockOffsetAsync(
                profile.GpuCoreClockOffsetMhz ?? 0,
                profile.GpuMemoryClockOffsetMhz ?? 0, cancellationToken);
            if (!result.Applied)
            {
                throw new InvalidOperationException(
                    result.Error ?? AppStrings.Text("BladeGpuClockOffsetFailed"));
            }

            applied++;
        }

        if (profile.GpuCoreClockLimitMhz is int limit)
        {
            var serviceValue = limit <= 0
                ? NvApiGpuClockLimit.MaximumMhz
                : limit;
            var result = await OpenSynapseServiceClient.ApplyGpuClockLimitAsync(
                serviceValue, cancellationToken);
            if (!result.Applied)
            {
                throw new InvalidOperationException(
                    result.Error ?? AppStrings.Text("BladeGpuClockOffsetFailed"));
            }

            applied++;
        }

        if (profile.CpuCurveOffset is int curve)
        {
            var result = await OpenSynapseServiceClient.TrySetCurveOptimizerAsync(
                curve, cancellationToken);
            if (result is null || !result.Applied)
            {
                throw new InvalidOperationException(
                    result?.Error ?? AppStrings.Text("CpuCurveUnavailable"));
            }

            applied++;
        }

        if (CpuPowerLimitProfile.Read(profile) is { } cpuPower)
        {
            if (!CpuPowerLimit.SupportsPerformanceMode(effectivePerformanceMode))
            {
                throw new InvalidOperationException(
                    AppStrings.Text("CpuPowerLimitUnavailable"));
            }

            await ApplyCpuPowerIntentAsync(cpuPower, effectivePerformanceMode, cancellationToken, replay: true);
            applied++;
        }

        return applied;
    }

    internal BladeProfileSettings EffectiveCpuPowerProfile => ResolvedPerformanceProfile(CurrentPowerSource);

    internal async Task<CpuPowerLimitApplyResult> ApplyCpuPowerIntentAsync(CpuPowerLimitProfileIntent intent,
        BladePerformanceMode? mode, CancellationToken token, bool replay = false, bool firmwareReset = false)
    {
        var pid = BladeProductId;
        var confirmed = ConfirmedPerformanceMode;
        var version = PerformanceModeEditVersion;
        var devices = ActiveDescriptors.Where(d => d.ProductId == pid).ToArray();
        var pad = HyperboostPadPolicyAvailable;
        // EC restoration also writes the mode, levels and fan targets.
        await _deviceOperationGate.WaitAsync(token);
        try
        {
            if (IsDisposed || pid != BladeProductId || confirmed != ConfirmedPerformanceMode ||
                version != PerformanceModeEditVersion || !devices.SequenceEqual(ActiveDescriptors.Where(d => d.ProductId == pid)))
                throw new InvalidOperationException(AppStrings.Text("CpuPowerLimitUnavailable"));
            return await CpuPowerLimitApplication.ApplyAsync(pid, mode, intent, token,
                (current, ct) => CpuPowerLimitApplication.ResetAutomaticAsync(_deviceTelemetryReader, devices, current, pad, ct),
                replay, firmwareReset);
        }
        finally { _deviceOperationGate.Release(); }
    }
}
