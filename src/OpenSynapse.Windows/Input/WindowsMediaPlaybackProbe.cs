using System.Runtime.InteropServices;
using Windows.Media.Control;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Reports whether Windows currently sees media playback: a System Media
/// Transport Controls session is playing, or an application holds an active
/// audio session on the default playback endpoint. Watching a video produces
/// no keyboard or mouse input, so this is the signal that the machine is
/// still in use while the input idle timer says otherwise.
/// </summary>
internal sealed class WindowsMediaPlaybackProbe
{
    private const uint ClsctxAll = 23;
    private const int AudioRender = 0;
    private const int AudioConsole = 0;
    private const int AudioSessionStateActive = 1;
    private const int RpcChangedMode = unchecked((int)0x80010106);
    private const long RetryMilliseconds = 30_000;
    private static readonly Guid DeviceEnumeratorClassId = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid AudioSessionManager2Id = new("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F");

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
            ReportFailure($"audio session probe failed: {exception.Message}");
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
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessions = null;
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(DeviceEnumeratorClassId, throwOnError: true)!;
            enumerator = (IMMDeviceEnumerator)Activator.CreateInstance(enumeratorType)!;
            if (enumerator.GetDefaultAudioEndpoint(AudioRender, AudioConsole, out device) < 0)
            {
                return false;
            }
            var audioSessionManagerId = AudioSessionManager2Id;
            if (device.Activate(ref audioSessionManagerId, ClsctxAll, 0, out var sessionManager) < 0)
            {
                return false;
            }
            manager = (IAudioSessionManager2)sessionManager;
            if (manager.GetSessionEnumerator(out sessions) < 0 || sessions.GetCount(out var count) < 0)
            {
                return false;
            }
            for (var index = 0; index < count; index++)
            {
                if (sessions.GetSession(index, out var control) < 0)
                {
                    continue;
                }
                try
                {
                    if (control.GetState(out var state) >= 0 && state == AudioSessionStateActive)
                    {
                        return true;
                    }
                }
                finally
                {
                    Release(control);
                }
            }
            return false;
        }
        finally
        {
            Release(sessions);
            Release(manager);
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
            _ = Marshal.FinalReleaseComObject(value);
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
    [Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(ref Guid sessionGuid, uint streamFlags, out nint sessionControl);
        [PreserveSig] int GetSimpleAudioVolume(ref Guid sessionGuid, uint streamFlags, out nint audioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessionEnumerator);
    }

    [ComImport]
    [Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport]
    [Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
    }

    [DllImport("ole32.dll")]
    private static extern int CoInitializeEx(nint reserved, uint coInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();
}
