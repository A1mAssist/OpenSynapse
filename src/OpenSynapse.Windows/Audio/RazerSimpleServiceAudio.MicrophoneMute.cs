using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Audio;

internal interface IRazerSystemMicrophoneMute
{
    Task<bool> ReadMuteAsync(CancellationToken cancellationToken);
    Task SetMuteAsync(bool muted, CancellationToken cancellationToken);
}

internal interface IRazerSystemMicrophoneVolume
{
    Task<byte> ReadVolumeAsync(CancellationToken cancellationToken);
    Task SetVolumeAsync(byte volumePercent, CancellationToken cancellationToken);
}

public sealed partial class WindowsRazerSimpleServiceAudio : IRazerSystemMicrophoneMute, IRazerSystemMicrophoneVolume
{
    // 0555 enables isUsingSystemMute in its device bundle. Unlike 059F's Simple
    // Service endpoints, its recording endpoint does not require a "- Chat" name.
    Task<bool> IRazerSystemMicrophoneMute.ReadMuteAsync(CancellationToken cancellationToken) =>
        Task.Run(() => WithMicrophoneMuteEndpoint(volume =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(volume.GetMute(out var muted));
            return muted;
        }, cancellationToken), cancellationToken);

    Task IRazerSystemMicrophoneMute.SetMuteAsync(bool muted, CancellationToken cancellationToken) =>
        Task.Run(() => WithMicrophoneMuteEndpoint(volume =>
        {
            ApplyMicrophoneMute(muted,
                () =>
                {
                    Marshal.ThrowExceptionForHR(volume.GetMute(out var actual));
                    return actual;
                },
                value => Marshal.ThrowExceptionForHR(volume.SetMute(value, 0)),
                cancellationToken);
            return true;
        }, cancellationToken), cancellationToken);

    Task<byte> IRazerSystemMicrophoneVolume.ReadVolumeAsync(CancellationToken cancellationToken) =>
        Task.Run(() => WithMicrophoneMuteEndpoint(ReadMicrophoneVolume, cancellationToken), cancellationToken);

    Task IRazerSystemMicrophoneVolume.SetVolumeAsync(byte volumePercent, CancellationToken cancellationToken) =>
        Task.Run(() => WithMicrophoneMuteEndpoint(volume =>
        {
            ApplyMicrophoneValue((byte)Math.Min(volumePercent, (byte)100),
                () => ReadMicrophoneVolume(volume),
                value => Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar(value / 100f, 0)),
                (actual, expected) => Math.Abs(actual - expected) <= 1, "volume", cancellationToken);
            return true;
        }, cancellationToken), cancellationToken);

    private static byte ReadMicrophoneVolume(IAudioEndpointVolume volume)
    {
        Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out var scalar));
        return (byte)Math.Clamp((int)Math.Round(scalar * 100), 0, 100);
    }

    private T WithMicrophoneMuteEndpoint<T>(
        Func<IAudioEndpointVolume, T> action, CancellationToken cancellationToken)
    {
        RequireContainer();
        cancellationToken.ThrowIfCancellationRequested();
        var initialized = CoInitializeEx(0, 0);
        if (initialized < 0 && initialized != unchecked((int)0x80010106))
            Marshal.ThrowExceptionForHR(initialized);
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? endpoint = null;
        IAudioEndpointVolume? volume = null;
        try
        {
            enumerator = CreateEnumerator();
            endpoint = SelectEndpoint(enumerator, CaptureFlow, capture: true,
                cancellationToken, requireNameMarker: false)
                ?? throw new InvalidOperationException(
                    "The headset microphone endpoint is unavailable.");
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref EndpointVolumeIid, ClsCtxAll, 0, out var instance));
            volume = (IAudioEndpointVolume)instance;
            return action(volume);
        }
        catch (Exception exception) when (exception is COMException or InvalidCastException)
        {
            throw new InvalidOperationException(
                $"The headset microphone endpoint could not be accessed: {exception.Message}", exception);
        }
        finally
        {
            Release(volume);
            Release(endpoint);
            Release(enumerator);
            if (initialized >= 0) CoUninitialize();
        }
    }

    internal static void ApplyMicrophoneMute(
        bool muted, Func<bool> read, Action<bool> write, CancellationToken cancellationToken) =>
        ApplyMicrophoneValue(muted, read, write, (actual, expected) => actual == expected, "mute", cancellationToken);

    internal static void ApplyMicrophoneValue<T>(T target, Func<T> read, Action<T> write,
        Func<T, T, bool> matches, string setting, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var previous = read();
        if (matches(previous, target)) return;
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            write(target);
            cancellationToken.ThrowIfCancellationRequested();
            if (!matches(read(), target))
                throw new InvalidOperationException(
                    $"The headset microphone endpoint did not retain the requested {setting} state.");
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (Exception original)
        {
            // Keep the same endpoint and ignore cancellation while restoring it.
            try
            {
                write(previous);
                if (!matches(read(), previous))
                    throw new InvalidOperationException($"The previous microphone {setting} state was not restored.");
            }
            catch (Exception restore)
            {
                throw new InvalidOperationException(
                    $"The microphone {setting} update failed and its previous state could not be restored.",
                    new AggregateException(original, restore));
            }
            throw;
        }
    }
}
