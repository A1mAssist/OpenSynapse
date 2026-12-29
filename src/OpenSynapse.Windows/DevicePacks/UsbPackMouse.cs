using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using HidCollection = OpenSynapse.Windows.Devices.WindowsHidDiscovery.HidInterfaceDescriptor;

namespace OpenSynapse.Windows.DevicePacks;

internal static class UsbPackMouse
{
    public static bool Supports(DevicePack pack, PackMatch match) => GloriousModelDProtocol.Supports(pack, match);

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
        if (!Supports(pack, match)) return [];
        var endpoints = new List<PackEndpoint>();
        foreach (var group in collections.Where(IsModelD).GroupBy(c => c.UsbParentDeviceId, StringComparer.OrdinalIgnoreCase))
        {
            // Windows splits interface 1 into separate top-level collections, including input-only ID 7.
            var commands = group.Where(c => c.FeatureReportByteLength == 6 && c.FeatureReportIds?.SetEquals([5]) == true).ToArray();
            var configs = group.Where(c => c.FeatureReportByteLength == match.FeatureReportLength &&
                c.FeatureReportIds?.SetEquals([match.ReportId]) == true).ToArray();
            if (commands.Length != 1 || configs.Length != 1) continue;
            var command = commands[0];
            var config = configs[0];
            if (!StringComparer.OrdinalIgnoreCase.Equals(command.PhysicalDeviceKey, config.PhysicalDeviceKey) ||
                StringComparer.OrdinalIgnoreCase.Equals(command.DevicePath, config.DevicePath)) continue;
            var ready = command.Access == DeviceAccessState.Available && config.Access == DeviceAccessState.Available &&
                !command.RequiresRestart && !config.RequiresRestart;
            // No iSerial on this revision. The USB parent is a live routing key, not persistent identity.
            var descriptor = new DeviceDescriptor($"pack:{Guid.NewGuid():N}", pack.Name, match.VendorId, match.ProductId,
                ready ? DeviceAccessState.Available : DeviceAccessState.BusyOrUnavailable,
                DeviceCapabilityState.PendingValidation, match.FeatureReportLength, match.UsagePage, match.Usage,
                DeviceProtocolFamilies.DevicePack, DeviceCategory.Mouse);
            endpoints.Add(new(descriptor, $"{command.DevicePath}|{config.DevicePath}",
                () => new ModelDReader(command, config, pack.Capabilities, ready)));
        }
        return endpoints;

        bool IsModelD(HidCollection item) => item.VendorId == match.VendorId && item.ProductId == match.ProductId &&
            item.UsagePage == match.UsagePage && item.Usage == match.Usage &&
            item.UsbParentDeviceId?.StartsWith(@"USB\VID_258A&PID_0033\", StringComparison.OrdinalIgnoreCase) == true &&
            !WindowsHidDiscovery.IsBluetoothHidPath(item.DevicePath) &&
            item.DevicePath.Split('#', 3) is [_, var hardwareId, _] &&
            hardwareId.Split('&').Contains("MI_01", StringComparer.OrdinalIgnoreCase);
    }

    private sealed class ModelDReader(HidCollection command, HidCollection config, PackCapabilities caps, bool ready)
        : IPackMouseReader
    {
        private enum QueryKind { Firmware, ActiveProfile, Configuration }
        private SafeFileHandle? _command;
        private SafeFileHandle? _config;
        private bool _disposed;

        // The session owns the deadline and defers Dispose until this task (including any late native I/O) finishes.
        public Task<PackMouseState> ReadAsync(CancellationToken cancellationToken) => Task.Run(() =>
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!ready) throw new IOException("feature.busy");
            var worker = CancellableNativeCall.CurrentThreadId;
            using var interrupt = cancellationToken.Register(() => CancellableNativeCall.CancelSynchronousIo(worker));
            cancellationToken.ThrowIfCancellationRequested();
            if (_command is null)
            {
                try
                {
                    _command = WindowsHidDiscovery.OpenPackFeature(command, 0x0108, sendQuery: true);
                    _config = WindowsHidDiscovery.OpenPackFeature(config, 0x0108, sendQuery: false);
                    GloriousModelDProtocol.ValidateFirmware(Query(QueryKind.Firmware, cancellationToken));
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }
            GloriousModelDProtocol.ValidateActiveProfile(Query(QueryKind.ActiveProfile, cancellationToken));
            var data = Query(QueryKind.Configuration, cancellationToken);
            var (stages, hz) = GloriousModelDProtocol.DecodeConfiguration(data, caps);
            return new PackMouseState(Stages: stages, PollingRate: hz);
        }, cancellationToken);

        private byte[] Query(QueryKind kind, CancellationToken cancellationToken)
        {
            var request = kind switch
            {
                QueryKind.Firmware => GloriousModelDProtocol.FirmwareQuery(),
                QueryKind.ActiveProfile => GloriousModelDProtocol.ActiveProfileQuery(),
                QueryKind.Configuration => GloriousModelDProtocol.ConfigurationQuery(),
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            };
            cancellationToken.ThrowIfCancellationRequested();
            if (!HidD_SetFeature(_command!, request, request.Length))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "feature.query");
            cancellationToken.ThrowIfCancellationRequested();

            var isConfig = kind == QueryKind.Configuration;
            var response = new byte[isConfig ? config.FeatureReportByteLength : command.FeatureReportByteLength];
            response[0] = isConfig ? GloriousModelDProtocol.Target.ReportId : (byte)5;
            // hidclass.h: HID_OUT_CTL_CODE(100). Unlike HidD_GetFeature, this reports the actual length.
            const uint ioctlHidGetFeature = 0x000B0192;
            if (!DeviceIoControl(isConfig ? _config! : _command!, ioctlHidGetFeature, response, response.Length,
                    response, response.Length, out var length, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "feature.read");
            cancellationToken.ThrowIfCancellationRequested();
            if (length < 0 || length > response.Length) throw new InvalidDataException("feature.length");
            return length == response.Length ? response : response[..length];
        }

        public void Dispose()
        {
            _disposed = true;
            _config?.Dispose();
            _command?.Dispose();
        }

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool HidD_SetFeature(SafeFileHandle handle, byte[] report, int length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] input, int inputLength,
            [In, Out] byte[] output, int outputLength, out int length, IntPtr overlapped);
    }
}
