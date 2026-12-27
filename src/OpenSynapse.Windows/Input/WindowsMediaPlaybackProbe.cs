using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Keep lighting alive for explicit media playback (including muted video).
/// For players without transport controls, require a signal on the default
/// output. Background apps can keep a silent audio session active indefinitely.
/// </summary>
internal sealed class WindowsMediaPlaybackProbe
{
    private const uint ClsctxAll = 23;
    private const int AudioRender = 0;
    private const int AudioConsole = 0;
    private const int RpcChangedMode = unchecked((int)0x80010106);
    private const long RetryMilliseconds = 30_000;
    private static readonly Guid DeviceEnumeratorClassId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

    private readonly Action<string>? _diagnostic;
    private readonly object _gate = new();
    private GlobalSystemMediaTransportControlsSessionManager? _sessionManager;
    private long _nextSessionManagerAttemptTick;
    private string? _lastDiagnostic;

    internal WindowsMediaPlaybackProbe(Action<string>? diagnostic = null) => _diagnostic = diagnostic;

    internal async ValueTask<bool> IsPlayingAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await IsTransportSessionPlayingAsync(cancellationToken).ConfigureAwait(false))
            {
                return true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ReportFailure($"media transport probe failed: {exception.Message}");
        }
        try
        {
            return IsAudioSessionActive();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            ReportFailure($"audio output meter failed: {exception.Message}");
            return false;
        }
    }

    private async ValueTask<bool> IsTransportSessionPlayingAsync(CancellationToken cancellationToken)
    {
        var manager = _sessionManager;
        if (manager is null)
        {
            var now = Environment.TickCount64;
            if (now < Volatile.Read(ref _nextSessionManagerAttemptTick))
            {
                return false;
            }
            try
            {
                manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync()
                    .AsTask(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                Volatile.Write(ref _nextSessionManagerAttemptTick, now + RetryMilliseconds);
                ReportFailure($"media transport session manager unavailable: {exception.Message}");
                return false;
            }
            _sessionManager = manager;
        }

        foreach (var session in manager.GetSessions())
        {
            try
            {
                if (session.GetPlaybackInfo().PlaybackStatus ==
                    GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                // A session can close between enumeration and the playback query.
                // It no longer contributes to the playing set.
            }
        }
        return false;
    }

    // Ignore the noise floor below -80 dBFS. The activity window bridges quiet passages.
    internal static bool HasOutputSignal(float peak) => peak is >= 0.0001f and <= 1f;

    private static bool IsAudioSessionActive()
    {
        var comResult = CoInitializeEx(0, 0);
        var uninitializeCom = comResult >= 0;
        if (comResult < 0 && comResult != RpcChangedMode)
        {
            Marshal.ThrowExceptionForHR(comResult);
        }

        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? meter = null;
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(DeviceEnumeratorClassId, throwOnError: true)!;
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumeratorType)!;
            if (enumerator.GetDefaultAudioEndpoint(AudioRender, AudioConsole, out device) < 0)
            {
                return false;
            }
            var meterId = typeof(IAudioMeterInformation).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref meterId, ClsctxAll, 0, out meter));
            Marshal.ThrowExceptionForHR(((IAudioMeterInformation)meter).GetPeakValue(out var peak));
            return HasOutputSignal(peak);
        }
        finally
        {
            Release(meter);
            Release(device);
            Release(enumerator);
            if (uninitializeCom)
            {
                CoUninitialize();
            }
        }
    }

    private void ReportFailure(string message)
    {
        lock (_gate)
        {
            if (_lastDiagnostic == message)
            {
                return;
            }
            _lastDiagnostic = message;
        }
        _diagnostic?.Invoke(message);
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
        {
            _ = Marshal.ReleaseComObject(value);
        }
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out nint devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice endpoint);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(
            ref Guid iid,
            uint classContext,
            nint activationParameters,
            [MarshalAs(UnmanagedType.IUnknown)] out object value);
    }

    [ComImport]
    [Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
