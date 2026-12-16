using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerDynamicKeystrokeInput(Stream stream, int reportLength) : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = new();
    internal Task Completion { get; private set; } = Task.CompletedTask;

    internal static async Task<RazerDynamicKeystrokeInput> OpenAsync(
        RazerHidDeviceConnection connection,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        if (connection.Definition.ProductId != RazerDynamicKeystrokeRuntime.ProductId)
        {
            throw new NotSupportedException(
                "Dynamic keystroke input is enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
            0x1532, cancellationToken).ConfigureAwait(false);
        var matches = interfaces.Where(item =>
            item.VendorId == 0x1532 &&
            item.ProductId == RazerDynamicKeystrokeRuntime.ProductId &&
            item.InputReportByteLength >= RazerAnalogDepthReport.ReportLength &&
            WindowsHidDiscovery.SupportsInputReport(item, RazerAnalogDepthReport.ReportId) &&
            StringComparer.OrdinalIgnoreCase.Equals(item.PhysicalDeviceKey, connection.InstanceId))
            .ToArray();
        if (matches.Length != 1)
        {
            throw new IOException(
                $"02D1 dynamic keystroke needs one analog report 0x0B collection; found {matches.Length}.");
        }
        var device = matches[0];
        var handle = CreateFile(device.DevicePath, 0x80000000, 3, 0, 3, 0x40000000, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "Could not open 02D1 analog depth input.");
        }
        try
        {
            log?.Invoke(
                $"dynamic keystroke analog input: {device.DevicePath}; " +
                $"report=0x{RazerAnalogDepthReport.ReportId:X2} length={device.InputReportByteLength}");
            return new RazerDynamicKeystrokeInput(
                new FileStream(handle, FileAccess.Read, device.InputReportByteLength, isAsync: true),
                device.InputReportByteLength);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal void Start(RazerDynamicKeystrokeRuntime runtime, Action<string>? log) =>
        Completion = Task.Run(() => RunAsync(runtime, log, _stop.Token));

    private async Task RunAsync(
        RazerDynamicKeystrokeRuntime runtime,
        Action<string>? log,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[reportLength];
        var received = false;
        try
        {
            while (true)
            {
                var length = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (length == 0)
                {
                    throw new EndOfStreamException("02D1 analog depth input disconnected.");
                }
                // Some HID stacks deliver one extra trailing byte. The report
                // parser validates the exact 47-byte payload, so the session
                // fails closed instead of silently truncating records.
                var reportLength = Math.Min(length, RazerAnalogDepthReport.ReportLength);
                var report = buffer.AsMemory(0, reportLength);
                await runtime.ProcessDepthReportAsync(report, cancellationToken).ConfigureAwait(false);
                if (!received)
                {
                    received = true;
                    log?.Invoke("dynamic keystroke analog input: report 0x0B active");
                }
            }
        }
        finally
        {
            try { await runtime.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception exception) { log?.Invoke($"dynamic keystroke release failed: {exception.Message}"); }
        }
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string path, uint access, uint share,
        nint security, uint creation, uint flags, nint template);
}
