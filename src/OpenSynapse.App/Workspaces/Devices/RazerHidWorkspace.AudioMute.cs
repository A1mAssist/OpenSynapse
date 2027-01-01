using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly Dictionary<string, RazerKeyboardAudioMuteRuntime> _keyboardAudioMuteRuntimes =
        new(StringComparer.OrdinalIgnoreCase);

    private async Task SyncKeyboardAudioMuteRuntimesAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken)
    {
        var targets = connections
            .Where(connection => connection.IsReady &&
                RazerKeyboardAudioMuteRuntime.SupportsProductId(connection.Definition.ProductId) &&
                !string.IsNullOrWhiteSpace(connection.DevicePath))
            .GroupBy(connection => connection.DevicePath!, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();
        var targetPaths = targets.Select(connection => connection.DevicePath!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, runtime) in _keyboardAudioMuteRuntimes.ToArray())
        {
            if (targetPaths.Contains(path))
            {
                continue;
            }

            _keyboardAudioMuteRuntimes.Remove(path);
            try
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("audio-mute-sync", $"keyboard mute runtime shutdown failed: {exception.Message}");
            }
        }

        foreach (var connection in targets)
        {
            var path = connection.DevicePath!;
            if (_keyboardAudioMuteRuntimes.TryGetValue(path, out var activeRuntime))
            {
                activeRuntime.Refresh();
                continue;
            }

            var runtime = _deviceService?.CreateKeyboardAudioMuteRuntime(connection);
            if (runtime is null)
            {
                continue;
            }

            var productId = connection.Definition.ProductId;
            runtime.Synchronized += state => _diagnosticLog.TryWrite(
                "audio-mute-sync",
                $"keyboard 0x{productId:X4} speaker indicator synchronized: muted={state.Muted}.");
            runtime.SynchronizationFailed += exception => _diagnosticLog.TryWrite(
                "audio-mute-sync",
                $"keyboard 0x{productId:X4} speaker indicator synchronization failed: {exception.Message}");

            try
            {
                await runtime.StartAsync(cancellationToken).ConfigureAwait(false);
                _keyboardAudioMuteRuntimes.Add(path, runtime);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
                throw;
            }
            catch (Exception exception)
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
                _diagnosticLog.TryWrite(
                    "audio-mute-sync",
                    $"keyboard 0x{productId:X4} mute runtime failed to start: {exception.Message}");
            }
        }
    }

    private async Task DisposeKeyboardAudioMuteRuntimesAsync()
    {
        foreach (var runtime in _keyboardAudioMuteRuntimes.Values)
        {
            try
            {
                await runtime.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _diagnosticLog.TryWrite("audio-mute-sync", $"keyboard mute runtime shutdown failed: {exception.Message}");
            }
        }

        _keyboardAudioMuteRuntimes.Clear();
    }
}
