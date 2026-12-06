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

        if (requested is BladeGpuMode.Discrete or BladeGpuMode.Auto)
        {
            var state = await controller.ReadStateAsync(productId, cancellationToken).ConfigureAwait(false);
            if (!displayAvailable()) return DisplayUnavailable(requested);
            if (requested == BladeGpuMode.Auto &&
                state.Snapshot.DedicatedGpuEnabled &&
                BladeGpuModes.ResolveAutoTarget(state.Snapshot, powerSource) == BladeGpuMode.Integrated &&
                (!state.Topology.IsKnown || !state.Topology.HasActiveInternalDisplay ||
                 !state.Topology.InternalDisplayRouteKnown))
            {
                return DisplayUnavailable(requested);
            }

            if (requested == BladeGpuMode.Discrete &&
                !state.Snapshot.DedicatedGpuEnabled &&
                state.Snapshot.Mux.Mode != BladeDisplayMuxMode.Discrete &&
                BladeGpuModes.IsAvailable(state.Snapshot, requested))
            {
                // PnP may require a reboot before the driver can own the panel.
                var enable = await controller.ApplyAsync(
                    productId, BladeGpuMode.Standard, powerSource, cancellationToken).ConfigureAwait(false);
                if (enable.Outcome != BladeGpuModeApplyOutcome.Success)
                {
                    return enable with { Target = requested };
                }
                if (!displayAvailable()) return DisplayUnavailable(requested);
            }
        }

        return await controller.ApplyAsync(
            productId, requested, powerSource, cancellationToken, allowMuxChange).ConfigureAwait(false);
    }

    private static BladeGpuModeApplyResult DisplayUnavailable(BladeGpuMode target) =>
        new(BladeGpuModeApplyOutcome.Blocked, target, BladeGpuModeBlockReason.DisplayTopology);
}
