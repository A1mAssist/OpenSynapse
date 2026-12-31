using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Devices;

internal static class RazerDriverRestartState
{
    private static readonly object Gate = new();
    private static readonly DeviceRebootMarkerStore Store = new(AppDataPaths.Combine("razer-driver-reboot-pending.json"));

    internal static bool IsPending(ushort productId) => IsPending(productId, clearStale: true);

    internal static bool IsPending(ushort productId, bool clearStale)
    {
        lock (Gate) return Store.IsPending(RazerProductAliases.Canonical(productId), clearStale);
    }

    internal static bool MarkPending(ushort productId)
    {
        lock (Gate) return Store.MarkPending(RazerProductAliases.Canonical(productId));
    }
}
