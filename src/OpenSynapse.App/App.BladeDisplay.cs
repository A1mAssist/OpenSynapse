using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    private async Task SetBladeIndicatorDisplayAvailableAsync(bool available)
    {
        Volatile.Write(ref _displayAvailable, available ? 1 : 0);
        await _audioMuteRuntimeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _closing) != 0 || Volatile.Read(ref _bladeDeviceIoPaused) != 0)
                return;

            if (available)
            {
                // Fn input needs software mode even when lighting control is disabled.
                if (_audioMuteRuntime is not null)
                {
                    var error = await _audioMuteRuntime.ReassertSessionModeAsync().ConfigureAwait(false);
                    if (error is not null)
                    {
                        _diagnosticLog.TryWrite("blade-fn",
                            $"display wake software-mode reassert failed; restarting Fn runtime: {error}");
                        var devicePath = _activeBladeControlDevicePath;
                        var productId = _activeBladeProductId;
                        var generation = Volatile.Read(ref _audioMuteGeneration);
                        try
                        {
                            await DisposeBladeAudioStackAsync().ConfigureAwait(false);
                        }
                        finally
                        {
                            if (!string.IsNullOrWhiteSpace(devicePath) &&
                                Volatile.Read(ref _closing) == 0 &&
                                Volatile.Read(ref _bladeDeviceIoPaused) == 0 &&
                                generation == Volatile.Read(ref _audioMuteGeneration))
                            {
                                Volatile.Write(ref _bladeAudioMuteNextRetryTicks,
                                    Environment.TickCount64 + (long)AudioMuteRetryDelay.TotalMilliseconds);
                                _ = RetryBladeAudioMuteRuntimeAsync(devicePath, productId, generation);
                            }
                        }
                        return;
                    }
                }

                if (_bladeFnRuntime is not null)
                    await _bladeFnRuntime.ReassertFunctionRowAsync().ConfigureAwait(false);
            }

            if (!LightingHardwareControlPolicy.IsDisabled && _audioMuteRuntime is not null)
                await _audioMuteRuntime.SetDisplayAvailableAsync(available).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("audio-mute-sync",
                $"display-state indicator transition failed: {exception}");
            throw;
        }
        finally
        {
            _audioMuteRuntimeGate.Release();
        }
    }
}
