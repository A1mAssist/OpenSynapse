using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerMixer053ETransport : IAsyncDisposable
{
    Task SendFeatureAsync(byte[] report, CancellationToken cancellationToken);

    Task<byte[]?> QueryFeatureAsync(
        byte[] request,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken);

    Task SendOutputAsync(byte[] report, CancellationToken cancellationToken);

    Task<byte[]?> ReadStatusAsync(CancellationToken cancellationToken);
}

/// <summary>
/// Synchronous HID feature/output/input transport for the 053E mixer collection.
/// The response is read with HidD_GetFeature and the hardware status with
/// HidD_GetInputReport, matching the bundle's feature-report and report-9 paths.
/// </summary>
internal sealed class RazerMixer053ETransport : IRazerMixer053ETransport
{
    private static readonly HidFeaturePolling Feature = HidFeaturePolling.Load("mixerFeature");
    private static readonly HidFeaturePolling Status = HidFeaturePolling.Load("mixerStatus");

    private readonly SafeFileHandle _handle;
    private readonly SemaphoreSlim _gate;
    private readonly string _devicePath;
    private bool _disposed;
    private Task? _pending;

    internal RazerMixer053ETransport(string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        _devicePath = devicePath;
        _gate = RazerFeatureTransport.EndpointGate(devicePath);

        _handle = HidFeatureIo.OpenReadWrite(devicePath, "Could not open the 053E HID control channel.");
    }

    public async Task SendFeatureAsync(byte[] report, CancellationToken cancellationToken)
    {
        ValidateFeatureReport(report);
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfUnavailable();
            await RunNativeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                HidFeatureIo.Write(_handle, report, "053E HID feature report failed.");
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<byte[]?> QueryFeatureAsync(
        byte[] request,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(isMatch);
        ValidateFeatureReport(request);
        ObjectDisposedException.ThrowIf(_disposed, this);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfUnavailable();
            await RunNativeAsync(() =>
            {
                HidFeatureIo.Write(_handle, request, "053E HID feature request failed.");
                return true;
            }, cancellationToken).ConfigureAwait(false);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(Feature.Timeout);
            try
            {
                return await new HidReportEngine(1, Feature.Reads).ExchangeAsync(null, async () =>
                {
                    var candidate = new byte[RazerMixer053EProtocol.FeatureReportLength];
                    candidate[0] = RazerMixer053EProtocol.FeatureReportId;
                    var success = await RunNativeAsync(
                        () => HidFeatureIo.Transfer(_handle, candidate, write: false).Success,
                        timeout.Token).ConfigureAwait(false);
                    if (success && isMatch(candidate)) return new(candidate);
                    await Task.Delay(Feature.Delay, timeout.Token).ConfigureAwait(false);
                    return HidReply.ReadAgain;
                }, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SendOutputAsync(byte[] report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Length != RazerMixer053EProtocol.OutputReportLength)
        {
            throw new ArgumentException(
                $"A 053E output report must be {RazerMixer053EProtocol.OutputReportLength} bytes.",
                nameof(report));
        }

        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ThrowIfUnavailable();
            await RunNativeAsync(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                // Synapse's AudioMixer uses hid.write for the 66-byte output report;
                // WriteFile is the matching path (report id is already in report[0]).
                if (!NativeMethods.WriteFile(_handle, report, report.Length, out _, IntPtr.Zero))
                {
                    throw new Win32Exception(
                        Marshal.GetLastWin32Error(),
                        "053E HID output report failed.");
                }
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<byte[]?> ReadStatusAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var engine = new HidReportEngine(1, Status.Reads);
            return await engine.ExchangeAsync(null, async () =>
            {
                ThrowIfUnavailable();
                var report = new byte[RazerMixer053EProtocol.StatusReportLength];
                report[0] = RazerMixer053EProtocol.StatusReportId;
                var success = await RunNativeAsync(
                    () => NativeMethods.HidD_GetInputReport(_handle, report, report.Length),
                    cancellationToken, Status.Timeout).ConfigureAwait(false);
                if (success && report[0] == RazerMixer053EProtocol.StatusReportId) return new(report);
                if (engine.Read < Status.Reads) await Task.Delay(Status.Delay, cancellationToken).ConfigureAwait(false);
                return HidReply.ReadAgain;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void ThrowIfUnavailable()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pending is not null) throw new IOException("Mixer session cannot be reused after an unfinished HID call.");
        RazerFeatureTransport.ThrowIfNativeCallPending(_devicePath);
    }

    private Task<T> RunNativeAsync<T>(Func<T> call, CancellationToken cancellationToken, TimeSpan? timeout = null) =>
        CancellableNativeCall.RunAsync(call, timeout ?? Feature.Timeout, cancellationToken, pending =>
        {
            _pending = pending;
            RazerFeatureTransport.TrackPendingCall(_devicePath, pending);
        });

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            _disposed = true;
            if (_pending is { IsCompleted: false } pending)
                _ = pending.ContinueWith(_ => _handle.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            else _handle.Dispose();
        }
        finally { _gate.Release(); }
    }

    private static void ValidateFeatureReport(byte[] report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.Length != RazerMixer053EProtocol.FeatureReportLength)
        {
            throw new ArgumentException(
                $"A 053E feature report must be {RazerMixer053EProtocol.FeatureReportLength} bytes.",
                nameof(report));
        }

        if (report[0] != RazerMixer053EProtocol.FeatureReportId)
        {
            throw new ArgumentException("A 053E feature report must use report id 7.", nameof(report));
        }
    }

    private static class NativeMethods
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool WriteFile(
            SafeFileHandle handle,
            byte[] reportBuffer,
            int reportBufferLength,
            out int bytesWritten,
            IntPtr overlapped);

        [DllImport("hid.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool HidD_GetInputReport(
            SafeFileHandle handle,
            byte[] reportBuffer,
            int reportBufferLength);
    }
}
