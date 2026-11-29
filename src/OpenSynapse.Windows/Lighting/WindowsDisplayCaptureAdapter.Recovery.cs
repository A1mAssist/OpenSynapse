using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Lighting;

internal sealed partial class WindowsDisplayCaptureAdapter
{
    private readonly TimeSpan _frameWaitTimeout = TimeSpan.FromSeconds(5);
    private readonly Func<(nint Window, uint InputTime)> _readCaptureActivity = ReadCaptureActivity;

    private async ValueTask<RawDisplayFrame> ReadSessionFrameAsync(
        IDisplayCaptureSession session,
        bool hasFrame,
        (nint Window, uint InputTime) lastFrameActivity,
        CancellationToken cancellationToken)
    {
        using var readStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var read = session.ReadFrameAsync(readStop.Token).AsTask();
        try
        {
            while (true)
            {
                try
                {
                    return await read.WaitAsync(_frameWaitTimeout, cancellationToken).ConfigureAwait(false);
                }
                catch (TimeoutException)
                {
                    if (read.IsCompleted) return await read.ConfigureAwait(false);
                    // A static desktop need not produce frames; use window/input activity as a recovery hint.
                    if (!hasFrame || _readCaptureActivity() != lastFrameActivity)
                    {
                        throw new AmbientCaptureException(
                            AmbientCaptureFailure.CaptureFailed,
                            $"No display frame for {_frameWaitTimeout.TotalSeconds:g} seconds " +
                            (hasFrame ? "after desktop activity; reopening capture." : "after starting capture; reopening capture."));
                    }
                }
            }
        }
        finally
        {
            // Observe cancellation before the caller disposes the native session or opens another one.
            if (!read.IsCompleted) readStop.Cancel();
            try
            {
                await read.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (readStop.IsCancellationRequested)
            {
            }
        }
    }

    private static (nint Window, uint InputTime) ReadCaptureActivity()
    {
        var input = new LastInputInfo { Size = (uint)Marshal.SizeOf<LastInputInfo>() };
        _ = GetLastInputInfo(ref input);
        return (GetForegroundWindow(), input.Time);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint Size;
        public uint Time;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
