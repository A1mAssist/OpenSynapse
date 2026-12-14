using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private const int MaxBatteryPrimeFailures = 5;
    private static readonly TimeSpan BatteryPrimeBaseDelay = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan BatteryPrimeMaxDelay = TimeSpan.FromMinutes(10);
    private readonly Dictionary<string, BatteryPrimeState> _batteryPrimeStates =
        new(StringComparer.OrdinalIgnoreCase);
    private string? _lastBatteryPrimeSuccess;

    private sealed class BatteryPrimeState
    {
        internal int Failures { get; set; }
        internal long NextAttemptTicks { get; set; }
        internal bool Stopped { get; set; }
    }

    /// <summary>Set by the shell so battery retries can differ while the window is hidden.</summary>
    internal volatile bool MainWindowVisible;

    private bool ShouldAttemptBatteryPrime(string key, bool hidden)
    {
        lock (_batteryPrimeStates)
        {
            // Hidden: keep the strip fresh by retrying only the device that last
            // answered. A cold start has no such device, so let the first pass run.
            if (hidden && _lastBatteryPrimeSuccess is { } last &&
                !StringComparer.OrdinalIgnoreCase.Equals(last, key))
            {
                return false;
            }
            return !_batteryPrimeStates.TryGetValue(key, out var state) ||
                (!state.Stopped && Environment.TickCount64 >= state.NextAttemptTicks);
        }
    }

    private void RecordBatteryPrime(string key, bool success)
    {
        lock (_batteryPrimeStates)
        {
            if (success)
            {
                _batteryPrimeStates.Remove(key);
                _lastBatteryPrimeSuccess = key;
                return;
            }

            if (!_batteryPrimeStates.TryGetValue(key, out var state))
                _batteryPrimeStates[key] = state = new BatteryPrimeState();
            if (StringComparer.OrdinalIgnoreCase.Equals(_lastBatteryPrimeSuccess, key))
                _lastBatteryPrimeSuccess = null;
            state.Failures++;
            if (state.Failures >= MaxBatteryPrimeFailures)
            {
                state.Stopped = true;
                state.NextAttemptTicks = long.MaxValue;
                return;
            }

            var delay = Math.Min(
                BatteryPrimeMaxDelay.TotalMilliseconds,
                BatteryPrimeBaseDelay.TotalMilliseconds * Math.Pow(2, state.Failures - 1));
            System.Diagnostics.Debug.Assert(
                delay >= BatteryPrimeBaseDelay.TotalMilliseconds &&
                delay <= BatteryPrimeMaxDelay.TotalMilliseconds);
            state.NextAttemptTicks = Environment.TickCount64 + (long)delay;
        }
    }

    /// <summary>A newly enumerated device is a new retry opportunity.</summary>
    internal void ResetBatteryPrimeBackoff()
    {
        lock (_batteryPrimeStates)
        {
            _batteryPrimeStates.Clear();
            _lastBatteryPrimeSuccess = null;
        }
    }

    private async Task PrimeBleBatteriesAsync(CancellationToken cancellationToken, IReadOnlySet<string>? refreshKeys = null)
    {
        if (SelectedBle?.IsBusy == true)
        {
            return;
        }

        foreach (var row in BleDevices.Where(row => row.BatteryPercent is null ||
                     refreshKeys?.Contains($"ble:{row.Device.Id}") == true &&
                     DateTimeOffset.UtcNow - row.BatteryReadAt >= TimeSpan.FromMinutes(1)).ToArray())
        {
            if (row.Device.ProductId == OpenSynapse.Windows.Protocols.RazerLaylaProtocol.ProductId)
            {
                if (_laylaDevices.TryGetValue(row.Device.Id, out var pod)) row.SetBatteryPercent(pod.BatteryPercent);
                continue;
            }
            var active = SelectedBle is { } selected &&
                StringComparer.OrdinalIgnoreCase.Equals(row.Device.Id, selected.DeviceId) ? selected : null;
            if (active is not null && refreshKeys?.Contains($"ble:{row.Device.Id}") != true)
            {
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var key = $"ble:{row.Device.Id}";
            if (!ShouldAttemptBatteryPrime(key, !MainWindowVisible && refreshKeys?.Contains(key) != true)) continue;
            var success = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                int? percent;
                if (active is not null) percent = await active.ReadBatteryForOverlayAsync(timeout.Token);
                else
                {
                    using var service = await RazerBleDeviceService.OpenAsync(row.Device, null, timeout.Token);
                    percent = await service.TryReadBatteryPercentAsync(timeout.Token);
                    if (percent.HasValue && row.BatteryPercent is null && row.EditionId is null)
                    {
                        // Keep a successful battery reading even if the optional identity request times out.
                        row.SetBatteryPercent(percent);
                        success = true;
                        UpdateBleEdition(row, await service.TryReadEditionAsync(timeout.Token));
                        continue;
                    }
                }
                row.SetBatteryPercent(percent);
                success = percent is not null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A later discovery or taskbar retry can fill the missing value.
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception) || exception is TimeoutException)
            {
                _diagnosticLog.TryWrite("ble", $"battery prime failed for {row.Device.Id}: {exception.Message}");
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested) RecordBatteryPrime(key, success);
            }
        }
    }

    private async Task PrimeAwBleBatteriesAsync(CancellationToken cancellationToken, IReadOnlySet<string>? refreshKeys = null)
    {
        if (SelectedAwBleHeadset?.IsBusy == true)
        {
            return;
        }

        foreach (var row in AwBleHeadsetDevices.Where(row => row.BatteryPercent is null ||
                     refreshKeys?.Contains($"awble:{row.Device.Id}") == true &&
                     DateTimeOffset.UtcNow - row.BatteryReadAt >= TimeSpan.FromMinutes(1)).ToArray())
        {
            var active = SelectedAwBleHeadset is { } selected &&
                StringComparer.OrdinalIgnoreCase.Equals(row.Device.Id, selected.Device.Id) ? selected : null;
            if (active is not null && refreshKeys?.Contains($"awble:{row.Device.Id}") != true)
            {
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var key = $"awble:{row.Device.Id}";
            if (!ShouldAttemptBatteryPrime(key, !MainWindowVisible && refreshKeys?.Contains(key) != true)) continue;
            var success = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                int? percent;
                if (active is not null) percent = await active.ReadBatteryForOverlayAsync(timeout.Token);
                else
                {
                    using var service = await RazerAwBleHeadsetService.ConnectAsync(
                        row.Device.Id, null, timeout.Token);
                    percent = (await service.ReadBatteryAsync(timeout.Token)).HeadsetPercent;
                }
                row.SetBatteryPercent(percent);
                success = percent is not null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception) || exception is TimeoutException)
            {
                _diagnosticLog.TryWrite("aw-ble", $"battery prime failed for {row.Device.Id}: {exception.Message}");
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested) RecordBatteryPrime(key, success);
            }
        }
    }

    private async Task PrimeApBleBatteriesAsync(CancellationToken cancellationToken, IReadOnlySet<string>? refreshKeys = null)
    {
        if (SelectedApBleHeadset?.IsBusy == true)
        {
            return;
        }

        foreach (var row in ApBleHeadsetDevices
                     .Where(row => (row.BatteryPercent is null ||
                         refreshKeys?.Contains($"apble:{row.Device.Id}") == true &&
                         DateTimeOffset.UtcNow - row.BatteryReadAt >= TimeSpan.FromMinutes(1)) &&
                         RazerApBleHeadsetService.SupportsBattery(row.Device)).ToArray())
        {
            var active = SelectedApBleHeadset is { } selected &&
                StringComparer.OrdinalIgnoreCase.Equals(row.Device.Id, selected.Device.Id) ? selected : null;
            if (active is not null && refreshKeys?.Contains($"apble:{row.Device.Id}") != true)
            {
                continue;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            var key = $"apble:{row.Device.Id}";
            if (!ShouldAttemptBatteryPrime(key, !MainWindowVisible && refreshKeys?.Contains(key) != true)) continue;
            var success = false;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                int? percent;
                if (active is not null) percent = await active.ReadBatteryForOverlayAsync(timeout.Token);
                else
                {
                    using var service = await RazerApBleHeadsetService.ConnectAsync(
                        row.Device.Id, null, timeout.Token);
                    percent = (await service.ReadBatteryAsync(timeout.Token)).Percent;
                }
                row.SetBatteryPercent(percent);
                success = percent is not null;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception) || exception is TimeoutException)
            {
                _diagnosticLog.TryWrite("ap-ble", $"battery prime failed for {row.Device.Id}: {exception.Message}");
            }
            finally
            {
                if (!cancellationToken.IsCancellationRequested) RecordBatteryPrime(key, success);
            }
        }
    }

    private async Task PrimeAccessoryBatteriesAsync(CancellationToken cancellationToken)
    {
        if (Accessories.SelectedHeadsetAudio?.IsBusy != true)
        {
            foreach (var row in Accessories.HeadsetAudioDevices
                         .Where(row => row.BatteryPercent is null &&
                             RazerHeadsetAudioService.SupportsBattery(row.Connection)).ToArray())
            {
                if (Accessories.SelectedHeadsetAudio is { } selected &&
                    StringComparer.OrdinalIgnoreCase.Equals(row.Connection.DevicePath, selected.DevicePath))
                {
                    continue;
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    var percent = await RazerHeadsetAudioService.TryReadBatteryPercentAsync(
                        row.Connection, null, timeout.Token);
                    if (percent is int value)
                    {
                        row.SetProbeResult(row.ProbeState, row.CapabilityText, row.Error, value);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }
                catch (Exception exception) when (IsExpectedRuntimeException(exception) || exception is TimeoutException)
                {
                    _diagnosticLog.TryWrite("headset-audio", $"battery prime failed: {exception.Message}");
                }
            }
        }

        if (SelectedBlackShark?.IsBusy != true)
        {
            foreach (var row in BlackSharkDevices
                         .Where(row => row.BatteryPercent is null && row.Connection.Wireless).ToArray())
            {
                if (SelectedBlackShark is { } selected &&
                    StringComparer.OrdinalIgnoreCase.Equals(row.Connection.DevicePath, selected.DevicePath))
                {
                    continue;
                }

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                try
                {
                    await using var service = await BlackSharkHeadsetService.OpenAsync(
                        row.Connection, null, timeout.Token);
                    if (await service.TryReadBatteryPercentAsync(timeout.Token) is int percent)
                    {
                        row.SetCapabilityText(row.CapabilityText, percent);
                    }
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }
                catch (Exception exception) when (IsExpectedRuntimeException(exception) || exception is TimeoutException)
                {
                    _diagnosticLog.TryWrite("blackshark", $"battery prime failed: {exception.Message}");
                }
            }
        }

        foreach (var row in Accessories.KeyboardDevices
                     .Where(row => row.BatteryPercent is null && !row.Detail.IsBusy &&
                         RazerKeyboardService.SupportsBattery(row.Connection)).ToArray())
        {
            if (Accessories.SelectedKeyboard is { } selected &&
                StringComparer.OrdinalIgnoreCase.Equals(row.Connection.DevicePath, selected.DevicePath))
            {
                continue;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                if (await RazerKeyboardService.TryReadBatteryPercentAsync(
                        row.Connection, null, timeout.Token) is int percent)
                {
                    row.SetBatteryPercent(percent);
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception) when (IsExpectedRuntimeException(exception) || exception is TimeoutException)
            {
                _diagnosticLog.TryWrite("keyboard", $"battery prime failed: {exception.Message}");
            }
        }
    }
}
