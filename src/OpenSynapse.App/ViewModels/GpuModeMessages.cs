using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.ViewModels;

internal static class GpuModeMessages
{
    internal static string GpuModeLabel(BladeGpuMode mode) =>
        mode switch
        {
            BladeGpuMode.Integrated => AppStrings.Text("GpuModeIntegrated"),
            BladeGpuMode.Discrete => AppStrings.Text("GpuModeDiscrete"),
            BladeGpuMode.Auto => AppStrings.Text("GpuModeAuto"),
            _ => AppStrings.Text("GpuModeStandard"),
        };

    internal static string GpuModeBlockedMessage(BladeGpuModeBlockReason reason, int errorCode = 0) =>
        reason switch
        {
            BladeGpuModeBlockReason.NotDeclared => AppStrings.Text("GpuModeStatusBlockedNotDeclared"),
            BladeGpuModeBlockReason.NoMux => AppStrings.Text("GpuModeStatusBlockedNoMux"),
            BladeGpuModeBlockReason.ExternalDisplay => AppStrings.Text("DedicatedGpuModeStatusBlockedExternal"),
            BladeGpuModeBlockReason.DisplayTopology => AppStrings.Text("GpuModeDisplayUnstable"),
            BladeGpuModeBlockReason.InternalDisplayUnavailable => AppStrings.Text("GpuModeInternalUnavailable"),
            BladeGpuModeBlockReason.ExternalDisplayLost => AppStrings.Text("GpuModeExternalLost"),
            BladeGpuModeBlockReason.AdapterState => AppStrings.Text("GpuModeAdapterMismatch"),
            BladeGpuModeBlockReason.MuxWrite => AppStrings.Text("GpuModeMuxFailed"),
            BladeGpuModeBlockReason.Cancelled => AppStrings.Text("GpuModeSwitchCancelled"),
            BladeGpuModeBlockReason.InternalDisplayUnsupported => AppStrings.Text("DedicatedGpuModeStatusBlockedInternal"),
            BladeGpuModeBlockReason.DiscreteRouteLocked => AppStrings.Text("GpuModeStatusDiscreteRouteLocked"),
            BladeGpuModeBlockReason.DeviceFaulted => AppStrings.FormatText(
                "DedicatedGpuModeStatusFaulted",
                errorCode),
            BladeGpuModeBlockReason.NoDevice => AppStrings.Text("DedicatedGpuModeStatusNoDevice"),
            _ => AppStrings.Text("DedicatedGpuModeStatusBlockedUnsupported"),
        };

    internal static string GpuModeResultMessage(in BladeGpuModeApplyResult result)
    {
        if (result.ErrorCode == DedicatedGpuOperationUncertainException.PendingError)
            return AppStrings.Text("GpuModeStatusPendingRestart");
        if (result.Outcome is BladeGpuModeApplyOutcome.RolledBack or BladeGpuModeApplyOutcome.RollbackFailed)
        {
            var stage = AppStrings.Text(result.Stage switch
            {
                BladeGpuModeStage.VerifyDisabled or BladeGpuModeStage.DisableAdapter => "GpuModeDisableStep",
                BladeGpuModeStage.VerifyEnabled or BladeGpuModeStage.EnableAdapter => "GpuModeEnableStep",
                BladeGpuModeStage.SetMux => "GpuModeMuxStep",
                _ => "GpuModeVerifyStep",
            });
            var reason = GpuModeBlockedMessage(result.BlockReason, result.ErrorCode);
            if (result.ErrorCode != 0 && result.BlockReason != BladeGpuModeBlockReason.DeviceFaulted)
                reason += $" ({result.ErrorCode})";
            var recovery = AppStrings.Text(result.Outcome == BladeGpuModeApplyOutcome.RolledBack
                ? "GpuModeStatusRolledBack" : "GpuModeStatusRollbackFailed");
            return AppStrings.FormatText("GpuModeOperationNotApplied", GpuModeLabel(result.Target), stage, reason) + " " + recovery;
        }
        return result.Outcome switch
        {
            BladeGpuModeApplyOutcome.Blocked => GpuModeBlockedMessage(result.BlockReason, result.ErrorCode),
            BladeGpuModeApplyOutcome.Success => AppStrings.Text("GpuModeStatusApplied"),
            BladeGpuModeApplyOutcome.RestartRequired => AppStrings.Text("DisplayMuxModeStatusRestartRequired"),
            BladeGpuModeApplyOutcome.Cancelled => AppStrings.Text("DedicatedGpuModeStatusCancelled"),
            BladeGpuModeApplyOutcome.NoDevice => AppStrings.Text("DedicatedGpuModeStatusNoDevice"),
            _ when result.ErrorCode == 0 => AppStrings.Text("DiagnosticProtocolFailedStatus"),
            _ => AppStrings.FormatText("DedicatedGpuModeStatusFailed", result.ErrorCode),
        };
    }
}
