using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using HidCollection = OpenSynapse.Windows.Devices.WindowsHidDiscovery.HidInterfaceDescriptor;

namespace OpenSynapse.Windows.DevicePacks;

internal static class UsbPackMouse
{
    public static bool Supports(DevicePack pack, PackMatch match) => UsbFeatureProfile.Find(pack, match) is not null;

    public static async Task<IReadOnlyList<PackEndpoint>> DiscoverAsync(
        DevicePack pack, PackMatch match, CancellationToken cancellationToken)
    {
        if (!Supports(pack, match)) return [];
        var collections = await WindowsHidDiscovery.FindVendorInterfacesAsync(match.VendorId, cancellationToken)
            .ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return MatchEndpoints(pack, match, collections);
    }

    internal static IReadOnlyList<PackEndpoint> MatchEndpoints(
        DevicePack pack, PackMatch match, IReadOnlyList<HidCollection> collections)
    {
        if (UsbFeatureProfile.Find(pack, match) is not { } profile) return [];
        var parent = $@"USB\VID_{match.VendorId:X4}&PID_{match.ProductId:X4}\";
        var mi = $"MI_{match.InterfaceNumber:X2}";
        var endpoints = new List<PackEndpoint>();
        foreach (var group in collections.Where(Matches).GroupBy(c => c.UsbParentDeviceId, StringComparer.OrdinalIgnoreCase))
        {
            // Require one unambiguous top-level collection for each report ID in the trusted sequence.
            var routes = new Dictionary<byte, HidCollection>();
            foreach (var (id, route) in profile.Snapshot.Collections)
            {
                var candidates = group.Where(c => c.FeatureReportByteLength == route.Length &&
                    c.FeatureReportIds?.SetEquals([id]) == true).Take(2).ToArray();
                if (candidates is not [var endpoint]) break;
                routes.Add(id, endpoint);
            }
            if (routes.Count != profile.Snapshot.Collections.Count ||
                routes.Values.DistinctBy(c => c.PhysicalDeviceKey, StringComparer.OrdinalIgnoreCase).Count() != 1 ||
                routes.Values.DistinctBy(c => c.DevicePath, StringComparer.OrdinalIgnoreCase).Count() != routes.Count) continue;
            var ready = routes.Values.All(c => c.Access == DeviceAccessState.Available && !c.RequiresRestart);
            // The USB parent is a live routing key, not persistent identity.
            var descriptor = new DeviceDescriptor($"pack:{Guid.NewGuid():N}", pack.Name, match.VendorId, match.ProductId,
                ready ? DeviceAccessState.Available : DeviceAccessState.BusyOrUnavailable,
                DeviceCapabilityState.PendingValidation, match.FeatureReportLength, match.UsagePage, match.Usage,
                DeviceProtocolFamilies.DevicePack, DeviceCategory.Mouse);
            endpoints.Add(new(descriptor, string.Join('|', routes.Values.Select(c => c.DevicePath)),
                () => new FeatureReader(profile, routes, pack.Capabilities, ready)) { ReadConstraint = profile.ReadConstraint });
        }
        return endpoints;

        bool Matches(HidCollection item) => item.VendorId == match.VendorId && item.ProductId == match.ProductId &&
            item.UsagePage == match.UsagePage && item.Usage == match.Usage &&
            item.UsbParentDeviceId?.StartsWith(parent, StringComparison.OrdinalIgnoreCase) == true &&
            !WindowsHidDiscovery.IsBluetoothHidPath(item.DevicePath) &&
            item.DevicePath.Split('#', 3) is [_, var hardwareId, _] &&
            hardwareId.Split('&').Contains(mi, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FeatureReader(UsbFeatureProfile profile, Dictionary<byte, HidCollection> routes,
        PackCapabilities caps, bool ready) : IPackMouseReader
    {
        private readonly Dictionary<byte, SafeFileHandle> _handles = [];
        private readonly string[] _paths = routes.Values.Select(c => c.DevicePath)
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        private bool _disposed;

        // The session owns the deadline and defers Dispose until this task (including any late native I/O) finishes.
        public Task<PackMouseState> ReadAsync(CancellationToken cancellationToken) => Task.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!ready) throw new IOException("feature.busy");
            // Keep the snapshot atomic across collections. Every reader locks paths in the same order.
            int acquired = 0;
            try
            {
                foreach (var path in _paths)
                {
                    HidEndpointGate.For(path).Wait(cancellationToken);
                    acquired++;
                    HidEndpointGate.ThrowIfNativeCallPending(path);
                }
                return Read(cancellationToken);
            }
            finally
            {
                while (acquired > 0) HidEndpointGate.For(_paths[--acquired]).Release();
            }
        }, cancellationToken);

        private PackMouseState Read(CancellationToken cancellationToken)
        {
            var worker = CancellableNativeCall.CurrentThreadId;
            using var interrupt = cancellationToken.Register(() => CancellableNativeCall.CancelSynchronousIo(worker));
            cancellationToken.ThrowIfCancellationRequested();
            if (_handles.Count == 0)
            {
                try
                {
                    foreach (var (id, collection) in routes)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        _handles.Add(id, WindowsHidDiscovery.OpenPackFeature(collection, profile.Revision,
                            sendQuery: profile.Snapshot.Collections[id].Query));
                    }
                    profile.Identify(Exchange);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
            return profile.ReadState(caps, Exchange);

            byte[] Exchange(byte[] request, byte replyId)
            {
                cancellationToken.ThrowIfCancellationRequested();
                HidFeatureIo.Write(_handles[request[0]], request, "feature.query");
                cancellationToken.ThrowIfCancellationRequested();
                return HidFeatureIo.ReadSized(_handles[replyId], routes[replyId].FeatureReportByteLength, replyId, cancellationToken);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            foreach (var handle in _handles.Values) handle.Dispose();
            _handles.Clear();
        }
    }
}
