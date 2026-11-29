using OpenSynapse.Core.Audio;

namespace OpenSynapse.Windows.Audio;

internal sealed class SeirenMiniHelperSession(Func<string, ISeirenMiniNativeClient>? factory = null) : IDisposable
{
    private ISeirenMiniNativeClient? _client;
    private Guid _container;

    internal ThxAudioHelperResponse Execute(ThxAudioHelperRequest request)
    {
        SeirenMiniAudioState? previous = null;
        var writing = false;
        try
        {
            if (request.Version != ThxAudioHelperProtocol.Version || request.NativeVersion != "seiren-mini" ||
                request.ProductId != "056A" || !Guid.TryParse(request.ContainerId, out var container) || container == Guid.Empty ||
                request.Operation is not ("read" or "apply") || request.Operation == "apply" && request.MicrophoneChange is null)
                return Reply(new(null, "SeirenMiniInvalidRequest"), false);
            request.MicrophoneChange?.Validate();
            if (_client is null || _container != container)
            {
                Dispose();
                _client = (factory ?? (id => new SeirenMiniNativeClient(id)))(container.ToString("B"));
                _container = container;
            }
            previous = _client.Read();
            if (request.Operation == "read") return Reply(new(previous));
            var change = request.MicrophoneChange!;
            writing = true;
            Apply(change, previous);
            var current = _client.Read();
            if (!Matches(current, change)) throw new IOException("SeirenMiniReadbackMismatch");
            return Reply(new(current));
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or InvalidOperationException or
            System.Text.Json.JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            var error = exception.Message.StartsWith("SeirenMini", StringComparison.Ordinal)
                ? exception.Message : "SeirenMiniUnavailable";
            if (writing && previous is not null)
            {
                try
                {
                    var restore = new SeirenMiniAudioChange(
                        request.MicrophoneChange!.VolumePercent is null ? null : previous.VolumePercent,
                        request.MicrophoneChange.Muted is null ? null : previous.Muted,
                        request.MicrophoneChange.SampleRate is null ? null : previous.SampleRate);
                    Apply(restore);
                    var restored = _client!.Read();
                    if (!Matches(restored, new(previous.VolumePercent, previous.Muted, previous.SampleRate)))
                        throw new IOException();
                    return Reply(new(restored, error));
                }
                catch { error = "SeirenMiniRollbackFailed"; }
            }
            Dispose();
            return Reply(new(null, error), false);
        }
    }

    private void Apply(SeirenMiniAudioChange change, SeirenMiniAudioState? previous = null)
    {
        if (change.SampleRate is { } rate && rate != previous?.SampleRate && !_client!.SetSampleRate(rate) ||
            change.VolumePercent is { } volume && volume != previous?.VolumePercent && !_client!.SetVolume(volume) ||
            change.Muted is { } muted && muted != previous?.Muted && !_client!.SetMuted(muted))
            throw new IOException("SeirenMiniWriteRejected");
    }

    internal static bool Matches(SeirenMiniAudioState state, SeirenMiniAudioChange change) =>
        (change.VolumePercent is null || Math.Abs(state.VolumePercent - change.VolumePercent.Value) <= 1) &&
        (change.Muted is null || state.Muted == change.Muted) &&
        (change.SampleRate is null || state.SampleRate == change.SampleRate);

    private static ThxAudioHelperResponse Reply(SeirenMiniAudioStatus status, bool keepAlive = true) =>
        new(ThxAudioHelperProtocol.Version, keepAlive, null, null, status);

    public void Dispose()
    {
        var client = _client;
        _client = null;
        client?.Dispose();
    }
}
