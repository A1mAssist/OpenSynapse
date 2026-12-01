using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerKeypadAnalogInput(Stream stream, int reportLength) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    internal Task Completion { get; private set; } = Task.CompletedTask;

    internal static async Task<RazerKeypadAnalogInput> OpenAsync(
        RazerHidDeviceConnection connection, Action<string>? log, CancellationToken token)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(0x1532, token).ConfigureAwait(false);
        var matches = interfaces.Where(item => MatchesInstance(item, connection.InstanceId) &&
            WindowsHidDiscovery.SupportsInputReport(item, RazerKeypadInputCatalog.AnalogReportId)).ToArray();
        if (matches.Length != 1)
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.Stopped,
                $"Tartarus Pro needs one analog report 6 collection for this device; found {matches.Length}.");
        var device = matches[0];
        var handle = CreateFile(device.DevicePath, 0x80000000, 3, 0, 3, 0x40000000, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "Could not open Tartarus Pro analog input.");
        }
        try
        {
            log?.Invoke($"keypad analog input: {device.DevicePath}; report=06 length={device.InputReportByteLength}");
            return new RazerKeypadAnalogInput(
                new FileStream(handle, FileAccess.Read, device.InputReportByteLength, isAsync: true), device.InputReportByteLength);
        }
        catch { handle.Dispose(); throw; }
    }

    internal static bool MatchesInstance(WindowsHidDiscovery.HidInterfaceDescriptor item, string instanceId) =>
        !string.IsNullOrWhiteSpace(instanceId) && item.VendorId == 0x1532 &&
        item.ProductId == RazerKeypadInputCatalog.ProductId &&
        item.InputReportByteLength >= RazerKeypadInputCatalog.AnalogKeyCount + 1 &&
        StringComparer.OrdinalIgnoreCase.Equals(item.PhysicalDeviceKey, instanceId);

    internal void Start(RazerKeypadMappingRuntime runtime, Action<string>? log) =>
        Completion = Task.Run(() => RunAsync(runtime, log, _stop.Token));

    private async Task RunAsync(RazerKeypadMappingRuntime runtime, Action<string>? log, CancellationToken token)
    {
        var report = new byte[reportLength];
        var received = false;
        try
        {
            while (true)
            {
                var length = await stream.ReadAsync(report, token).ConfigureAwait(false);
                if (length == 0) throw new EndOfStreamException("Tartarus Pro analog input disconnected.");
                if (await runtime.ProcessAnalogReportAsync(report.AsMemory(0, length), token).ConfigureAwait(false) && !received)
                {
                    received = true;
                    log?.Invoke("keypad analog input: received report 06; keys 1-20 active");
                }
            }
        }
        finally { await runtime.ReleaseAllAsync().ConfigureAwait(false); }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await Completion.ConfigureAwait(false); }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            _stop.Dispose();
        }
    }

    internal static async Task RequireNormalModeAsync(IRazerFeatureTransport transport, string path, CancellationToken token)
    {
        var mode = await ReadModeAsync(transport, path, token).ConfigureAwait(false);
        if (mode != RazerHidStandardProtocol.NormalDeviceMode)
            throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.DriverInUse,
                $"Tartarus Pro is already in device mode 0x{mode:X2}; close its other mapping software before enabling host mappings.");
    }

    internal static async Task SetModeAsync(IRazerFeatureTransport transport, string path, byte mode, CancellationToken token)
    {
        var request = RazerHidStandardProtocol.SetDeviceMode(0x1F, mode, protocol25: false).Report;
        try { await QueryModeAsync(transport, path, request, token).ConfigureAwait(false); }
        catch (RazerDeviceTimeoutException) { /* Synapse also allows an unacknowledged mode write; verify it below. */ }
        if (await ReadModeAsync(transport, path, token).ConfigureAwait(false) != mode)
            throw new InvalidDataException($"Tartarus Pro did not enter device mode 0x{mode:X2}.");
    }

    private static async Task<byte> ReadModeAsync(IRazerFeatureTransport transport, string path, CancellationToken token)
    {
        var response = await QueryModeAsync(transport, path,
            RazerHidStandardProtocol.GetDeviceMode(0x1F, protocol25: false).Report, token).ConfigureAwait(false);
        return RazerHidStandardProtocol.ParseDeviceMode(response);
    }

    private static async Task<byte[]> QueryModeAsync(
        IRazerFeatureTransport transport, string path, byte[] request, CancellationToken token)
    {
        var response = await transport.QueryPreparedForProductAsync(path, RazerKeypadInputCatalog.ProductId,
            request, TimeSpan.FromMilliseconds(5), token).ConfigureAwait(false);
        // Only the mode byte is consumed; the unused parameter need not be echoed.
        var minimum = request[8] == 0x84 ? (byte)1 : (byte)0;
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimum,
                allowRemainingPacketsMismatch: true) || response[1] != 0x02 || response[6] > 80)
            throw new InvalidDataException("Tartarus Pro returned an invalid device-mode response: " +
                RazerFeatureResponseDiagnostics.DescribeResponsePrefix(response));
        return response;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        nint security, uint creation, uint flags, nint template);
}
