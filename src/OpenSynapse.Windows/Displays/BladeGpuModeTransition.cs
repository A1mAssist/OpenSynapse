using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Displays;

internal static class BladeGpuModeTransition
{
    internal static async Task<BladeGpuModeApplyResult> ApplyAsync(
        BladeGpuModeController controller,
        ushort productId,
        BladeGpuMode requested,
        PowerSourceKind powerSource,
        Func<bool> displayAvailable,
        CancellationToken cancellationToken,
        bool allowMuxChange = true)
    {
        if (!Enum.IsDefined(requested)) throw new ArgumentOutOfRangeException(nameof(requested));
        cancellationToken.ThrowIfCancellationRequested();
        if (!displayAvailable()) return DisplayUnavailable(requested);

        return await controller.ApplyAsync(
            productId, requested, powerSource, cancellationToken, allowMuxChange, displayAvailable).ConfigureAwait(false);
    }

    private static BladeGpuModeApplyResult DisplayUnavailable(BladeGpuMode target) =>
        new(BladeGpuModeApplyOutcome.Blocked, target, BladeGpuModeBlockReason.DisplayTopology);
}
