namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    public async ValueTask DisposeAsync()
    {
        if (_seirenMini is { } microphone) await microphone.DisposeAsync();
        var simpleServiceAudio = _simpleServiceAudio;
        _simpleServiceAudio = null;
        if (simpleServiceAudio is not null)
        {
            await simpleServiceAudio.DisposeAsync();
        }
        try
        {
            await StopSoftwareEffectCoreAsync();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"mako-x effect dispose failed: {exception.Message}");
        }

        var controller = _thxController;
        _thxController = null;
        if (controller is not null)
        {
            await controller.DisposeAsync();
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
