namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private int _disposed;
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        Runtime.Lighting.Failed -= _runtimeFailure;
        if (_seirenMini is { } microphone) await microphone.DisposeAsync();
        var simpleServiceAudio = _simpleServiceAudio;
        _simpleServiceAudio = null;
        if (simpleServiceAudio is not null)
        {
            await simpleServiceAudio.DisposeAsync();
        }
        try
        {
            if (_ownsRuntime) await Runtime.DisposeAsync();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"mako-x effect dispose failed: {exception.Message}");
        }

        if (Mixer053E is { } mixer053E)
        {
            await mixer053E.DisposeAsync();
        }

        if (KrakenOled is { } krakenOled)
        {
            await krakenOled.DisposeAsync();
        }
    }
}
