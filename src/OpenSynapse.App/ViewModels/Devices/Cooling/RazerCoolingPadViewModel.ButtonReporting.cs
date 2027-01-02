using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    internal Func<ushort, string, CancellationToken, Task<Task?>>? ButtonReaderCompletion { get; set; }
    private readonly SemaphoreSlim _buttonGate = new(1, 1);
    private readonly Dictionary<string, RazerCoolingPadService> _unreleasedPads = new(StringComparer.OrdinalIgnoreCase);
    private RazerCoolingPadService? _buttonService;
    private Task? _buttonReader;
    private volatile RazerCoolingPadService? _activeButtons;
    private volatile bool _buttonsPaused;
    private Task _buttonShutdown = Task.CompletedTask;

    internal Task<bool> SetButtonsPausedAsync(bool paused)
    {
        _buttonsPaused = paused;
        return SyncButtonsAsync(refresh: true, CancellationToken.None);
    }

    private bool HandlesButtons(RazerCoolingPadService service) =>
        !_disposed && !_buttonsPaused && _activeButtons == service &&
        _buttonReader is { IsCompleted: false } && service == _service;

    // The two buttons share one firmware switch. Don't disable either one until
    // the app can handle both, including a live reader on the very same pad.
    private async Task<bool> SyncButtonsAsync(bool refresh, CancellationToken token)
    {
        await _buttonGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var service = _service;
            var key = service?.PhysicalDeviceKey;
            var previous = _buttonService;
            if (previous is not null && previous != service)
            {
                _activeButtons = null;
                _buttonReader = null;
                if (previous.ButtonRestorePending && previous.PhysicalDeviceKey is { } previousKey)
                {
                    // A path can be reused after unplugging. Never address a different
                    // pad through it, and never carry ownership by PID alone.
                    var replaced = service is not null &&
                        (StringComparer.OrdinalIgnoreCase.Equals(previousKey, key) ||
                         StringComparer.OrdinalIgnoreCase.Equals(previous.DevicePath, service.DevicePath));
                    if (replaced || !await previous.RestoreButtonReportingAsync().ConfigureAwait(false))
                    {
                        if (service is null) return false; // Retry on rediscovery or exit.
                        _unreleasedPads[previousKey] = previous;
                    }
                }
            }
            _buttonService = service;
            if (service is null) return true;
            if (key is not null && _unreleasedPads.Remove(key, out var disconnected))
                disconnected.TransferButtonRestoreTo(service);

            Task? reader = null;
            // Keep the driver-mode input reader alive while the pad is powered off
            // but its USB interface is still present: the power key's "on" report
            // is the only notification that lets the power-state machine resume.
            var keepReaderForPowerOn = !_isPadPoweredOn && IsConnected;
            if (!_disposed && !_buttonsPaused && (IsReady || keepReaderForPowerOn) &&
                _hasFirmwareMode && _performanceMonitor is not null &&
                HasLightingEffects && _cycleDispatcher is not null &&
                !string.IsNullOrEmpty(key) && ButtonReaderCompletion is { } lookup)
                reader = await lookup(service.ProductId, key, token).ConfigureAwait(false);

            if (reader?.IsCompleted == true || _disposed || _buttonsPaused || service != _service) reader = null;
            if (!refresh && _buttonReader == reader && previous == service) return true;
            _activeButtons = null;
            _buttonReader = reader;
            if (reader is null) return await service.RestoreButtonReportingAsync().ConfigureAwait(false);

            // Never let a missing optional button channel invalidate the confirmed
            // target RPM. Retry only on refresh or a different reader lifetime.
            if (!await service.EnableButtonReportingAsync(token).ConfigureAwait(false))
                return !service.ButtonRestorePending;
            if (_disposed || _buttonsPaused || reader.IsCompleted || service != _service)
                return await service.RestoreButtonReportingAsync().ConfigureAwait(false);
            _activeButtons = service;
            return true;
        }
        finally { _buttonGate.Release(); }
    }
}
