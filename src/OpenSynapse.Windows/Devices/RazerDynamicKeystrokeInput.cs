using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.Devices;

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
        return await OpenReportAsync(connection, RazerAnalogDepthReport.ReportId,
            RazerAnalogDepthReport.ReportLength, log, cancellationToken).ConfigureAwait(false);
    }

    internal static Task<RazerDynamicKeystrokeInput> OpenAnalogV1Async(
        RazerHidDeviceConnection connection, Action<string>? log, CancellationToken token) =>
        connection.Definition.ProductId == RazerAnalogHostOptions.ProductId
            ? OpenReportAsync(connection, RazerAnalogDepthReport.AnalogV1ReportId,
                RazerAnalogDepthReport.AnalogV1MinimumInputLength, log, token)
            : throw new NotSupportedException("This keyboard has no analog-v1 host input.");

    private static async Task<RazerDynamicKeystrokeInput> OpenReportAsync(
        RazerHidDeviceConnection connection, byte reportId, int minimumLength,
        Action<string>? log, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connection.InstanceId);
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
            0x1532, cancellationToken).ConfigureAwait(false);
        var matches = interfaces.Where(item =>
            item.VendorId == 0x1532 &&
            item.ProductId == connection.Definition.ProductId &&
            item.InputReportByteLength >= minimumLength &&
            StringComparer.OrdinalIgnoreCase.Equals(item.PhysicalDeviceKey, connection.InstanceId) &&
            WindowsHidDiscovery.SupportsInputReport(item, reportId))
            .ToArray();
        if (matches.Length != 1)
        {
            throw new IOException(
                $"{connection.Definition.ProductId:X4} needs one analog report 0x{reportId:X2} collection; found {matches.Length}.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        var device = matches[0];
        var handle = CreateFile(device.DevicePath, 0x80000000, 3, 0, 3, 0x40000000, 0);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw new Win32Exception(error, "Could not open analog depth input.");
        }
        try
        {
            log?.Invoke(
                $"dynamic keystroke analog input: {device.DevicePath}; " +
                $"report=0x{reportId:X2} length={device.InputReportByteLength}");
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
        Start(RazerAnalogDepthReport.ReportId, runtime.ProcessDepthReportAsync,
            () => runtime.ReleaseAllAsync(), log);

    internal void Start(byte reportId, Func<ReadOnlyMemory<byte>, CancellationToken, Task> process,
        Func<Task> release, Action<string>? log) =>
        Completion = Task.Run(() => RunAsync(reportId, process, release, log, _stop.Token));

    private async Task RunAsync(
        byte reportId, Func<ReadOnlyMemory<byte>, CancellationToken, Task> process,
        Func<Task> release,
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
                cancellationToken.ThrowIfCancellationRequested();
                if (length == 0)
                {
                    throw new EndOfStreamException("Analog depth input disconnected.");
                }
                // The v1 collection also carries other vendor notifications.
                if (reportId == RazerAnalogDepthReport.AnalogV1ReportId && buffer[0] != reportId) continue;
                if (reportId == RazerAnalogDepthReport.ReportId)
                    length = Math.Min(length, RazerAnalogDepthReport.ReportLength);
                await process(buffer.AsMemory(0, length), cancellationToken).ConfigureAwait(false);
                if (!received)
                {
                    received = true;
                    log?.Invoke($"dynamic keystroke analog input: report 0x{reportId:X2} active");
                }
            }
        }
        finally
        {
            try { await release().ConfigureAwait(false); }
            catch (Exception exception)
            {
                log?.Invoke($"dynamic keystroke release failed: {exception.Message}");
                if (reportId == RazerAnalogDepthReport.AnalogV1ReportId) throw;
            }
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
