using System.Collections.Concurrent;
using System.Collections.Specialized;
using Microsoft.UI.Dispatching;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App;

internal sealed class TaskbarStatusPresenter : IDisposable
{
    private static readonly TimeSpan BatteryReadInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan EmptyGrace = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MissingBatteryBaseDelay = TimeSpan.FromSeconds(30);
    private const int MaxMissingBatteryRetries = 5;
    private readonly MainViewModel _viewModel;
    private readonly AppBehaviorSettings _settings;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly Action _showMainWindow;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly DispatcherQueueTimer? _timer;
    private readonly ConcurrentDictionary<string, int?> _batteryReadings =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, MissingBatteryRetry> _missingBatteryRetries =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _missingBatteryProbes =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _lifetime = new();
    private TaskbarStatusHost? _statusWindow;
    private CancellationTokenSource? _batteryReadCancellation;
    private string _lastBatterySummary = string.Empty;
    private TaskbarStatusSnapshot? _lastSnapshot;
    private string _lastAutomationText = string.Empty;
    private DateTimeOffset? _emptySince;
    private DateTimeOffset _lastBatteryReadAt = DateTimeOffset.MinValue;
    private bool _batteryReadRequested = true;
    private bool _enabled;
    private bool _disposed;
    private PerformanceOverlaySettings? _overlayPreview;
    private PerformanceOverlaySettings OverlayOptions => _overlayPreview ?? _settings.GetPerformanceOverlay();
    private bool OverlayBatteryDemand => !_viewModel.IsLiteMode &&
        (_settings.PerformanceOverlayEnabled || _overlayPreview is not null) && OverlayOptions.Batteries.Count > 0;
    private bool BatteryMonitoringEnabled => _enabled || OverlayBatteryDemand;

    public TaskbarStatusPresenter(
        MainViewModel viewModel,
        AppBehaviorSettings settings,
        LocalDiagnosticLog diagnosticLog,
        Action showMainWindow)
    {
        _viewModel = viewModel;
        _settings = settings;
        _diagnosticLog = diagnosticLog;
        _showMainWindow = showMainWindow;
        _viewModel.Devices.CollectionChanged += OnDevicesChanged;
        _viewModel.RazerHid.Devices.CollectionChanged += OnDevicesChanged;
        _viewModel.Accessories.HeadsetAudioDevices.CollectionChanged += OnDevicesChanged;
        _viewModel.Accessories.KeyboardDevices.CollectionChanged += OnDevicesChanged;
        _viewModel.BlackSharkDevices.CollectionChanged += OnDevicesChanged;
        _viewModel.BleDevices.CollectionChanged += OnDevicesChanged;
        _viewModel.AwBleHeadsetDevices.CollectionChanged += OnDevicesChanged;
        _viewModel.ApBleHeadsetDevices.CollectionChanged += OnDevicesChanged;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _timer = _dispatcherQueue?.CreateTimer();
        if (_timer is not null)
        {
            _timer.Interval = BatteryReadInterval;
            _timer.Tick += (_, _) => RequestBatteryReadIfDue();
        }
        SetEnabled(settings.TaskbarStatusEnabled);
    }

    private sealed class MissingBatteryRetry
    {
        internal int Attempts { get; set; }
        internal DateTimeOffset NextAttempt { get; set; }
        internal bool Stopped { get; set; }
    }

    public void SetEnabled(bool enabled)
    {
        if (_disposed) return;
        _enabled = enabled;
        if (!enabled)
        {
            _lastSnapshot = null;
            _lastAutomationText = string.Empty;
            _emptySince = null;
            _statusWindow?.Dispose();
            _statusWindow = null;
        }
        _batteryReadRequested = true;
        RefreshNow(readBatteries: false);
    }

    public void RefreshNow(bool readBatteries = true, PerformanceOverlaySettings? overlayPreview = null)
    {
        if (_disposed) return;
        _overlayPreview = overlayPreview;
        if (readBatteries) _batteryReadRequested = true;
        if (BatteryMonitoringEnabled) _timer?.Start();
        else
        {
            _timer?.Stop();
            CancelBatteryRead();
            _batteryReadings.Clear();
            _missingBatteryRetries.Clear();
        }
        Refresh();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer?.Stop();
        CancelBatteryRead();
        _lifetime.Cancel();
        _statusWindow?.Dispose();
        _statusWindow = null;
        _viewModel.Devices.CollectionChanged -= OnDevicesChanged;
        _viewModel.RazerHid.Devices.CollectionChanged -= OnDevicesChanged;
        _viewModel.Accessories.HeadsetAudioDevices.CollectionChanged -= OnDevicesChanged;
        _viewModel.Accessories.KeyboardDevices.CollectionChanged -= OnDevicesChanged;
        _viewModel.BlackSharkDevices.CollectionChanged -= OnDevicesChanged;
        _viewModel.BleDevices.CollectionChanged -= OnDevicesChanged;
        _viewModel.AwBleHeadsetDevices.CollectionChanged -= OnDevicesChanged;
        _viewModel.ApBleHeadsetDevices.CollectionChanged -= OnDevicesChanged;
        GC.SuppressFinalize(this);
    }

    private void OnDevicesChanged(object? sender, NotifyCollectionChangedEventArgs args)
    {
        // A reconnect is a fresh retry opportunity for the BLE backoff and the
        // targeted missing-battery probes.
        _viewModel.ResetBatteryPrimeBackoff();
        _missingBatteryRetries.Clear();
        _batteryReadRequested = true;
        Refresh();
    }

    private void Refresh()
    {
        if (!BatteryMonitoringEnabled || _disposed) return;
        var batteries = CurrentBatteries();
        RequestBatteryReadIfDue();
        RetryMissingBatteriesIfDue(batteries);
        if (!_enabled) return;
        _statusWindow?.SetPreferences(_settings.TaskbarStatusClickOpensApp, _settings.TaskbarAppearance);
        var available = batteries
            .Where(item => item.Percent is not null)
            .Select(item => new TaskbarBatteryStatus(
                item.Key,
                item.Percent ?? 0,
                item.IsCharging,
                item.Glyph,
                item.Name))
            .ToArray();
        var selected = TaskbarStatusPolicy.SelectBatteries(
            available, _settings.TaskbarBatteryDisplay);

        if (selected.Count == 0)
        {
            // Device rescans empty the source list for a few seconds; keep the last frame.
            _emptySince ??= DateTimeOffset.UtcNow;
            if (_lastSnapshot is { } previous &&
                DateTimeOffset.UtcNow - _emptySince < EmptyGrace)
            {
                _statusWindow?.Update(previous, _lastAutomationText);
                return;
            }

            _lastBatterySummary = string.Empty;
            _lastSnapshot = null;
            _lastAutomationText = string.Empty;
            // Nothing to draw: keep the battery retry, no faster UI tick for a
            // window that is not there.
            _statusWindow?.Clear();
            return;
        }

        _emptySince = null;
        var summary = string.Join(
            ", ", selected.Select(item =>
                $"{item.Name} {item.Percent}%{(item.IsCharging == true ? " charging" : string.Empty)}"));
        var summaryChanged = !StringComparer.Ordinal.Equals(_lastBatterySummary, summary);
        if (summaryChanged)
        {
            _lastBatterySummary = summary;
            _diagnosticLog.TryWrite("taskbar-status", $"strip shows {summary}");
        }

        var snapshot = new TaskbarStatusSnapshot(selected);
        if (!TaskbarStatusPolicy.ShouldShow(snapshot, enabled: true))
        {
            _lastSnapshot = null;
            _statusWindow?.Clear();
            return;
        }

        var automationText = TaskbarStatusPolicy.FormatDescription(snapshot, string.Empty);
        if (_statusWindow is not null && _lastSnapshot is { } unchanged &&
            TaskbarStatusPolicy.SameContent(unchanged, snapshot) &&
            StringComparer.Ordinal.Equals(_lastAutomationText, automationText))
        {
            return;
        }
        try
        {
            if (_statusWindow is null)
            {
                _statusWindow = new TaskbarStatusHost(
                    message => _diagnosticLog.TryWrite("taskbar-status", message),
                    () => _dispatcherQueue?.TryEnqueue(() =>
                    {
                        if (!_disposed && _enabled) _showMainWindow();
                    }));
                _statusWindow.SetPreferences(_settings.TaskbarStatusClickOpensApp, _settings.TaskbarAppearance);
            }
            _statusWindow.Update(snapshot, automationText);
            _lastSnapshot = snapshot;
            _lastAutomationText = automationText;
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception or
                System.Runtime.InteropServices.COMException)
        {
            _diagnosticLog.TryWrite("taskbar-status", $"window unavailable: {exception.Message}");
            _statusWindow?.Dispose();
            _statusWindow = null;
        }
    }

    private IReadOnlyList<PeripheralBattery> CurrentBatteries()
    {
        var batteries = _viewModel.Tray.ConnectedBatteries;
        if (_batteryReadings.Count == 0) return batteries;
        return batteries.Select(battery =>
            battery.Percent is null &&
            _batteryReadings.TryGetValue(battery.Key, out var percent) &&
            percent is not null
                ? battery with { Percent = percent }
                : battery).ToArray();
    }

    private void RequestBatteryReadIfDue()
    {
        if (!BatteryMonitoringEnabled || _disposed || _batteryReadCancellation is not null ||
            !_viewModel.Refresh.IsDisplayAvailable || _viewModel.Refresh.IsDeviceIoPaused) return;
        var now = DateTimeOffset.UtcNow;
        if (!_batteryReadRequested && now - _lastBatteryReadAt < BatteryReadInterval) return;
        _batteryReadRequested = false;
        _lastBatteryReadAt = now;
        var cancellation = new CancellationTokenSource();
        _batteryReadCancellation = cancellation;
        _ = ReadBatteriesAsync(cancellation);
    }

    private void RetryMissingBatteriesIfDue(IReadOnlyList<PeripheralBattery> batteries)
    {
        if (_disposed || _batteryReadCancellation is not null || !_viewModel.Refresh.IsDisplayAvailable ||
            _viewModel.Refresh.IsDeviceIoPaused)
            return;
        var withValue = batteries
            .Where(battery => battery.Percent is not null)
            .Select(battery => battery.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        IEnumerable<string?> candidates = _enabled && _settings.TaskbarBatteryDisplay.Count > 0
            ? _settings.TaskbarBatteryDisplay.Select(preference => preference.Key)
            : _enabled ? batteries.Where(battery => battery.Percent is null).Select(battery => battery.Key) : [];
        if (OverlayBatteryDemand)
            candidates = candidates.Concat(OverlayOptions.Batteries.Select(item => item.Key));
        var now = DateTimeOffset.UtcNow;
        foreach (var candidate in candidates)
        {
            var key = candidate?.Trim();
            if (string.IsNullOrEmpty(key)) continue;
            if (withValue.Contains(key))
            {
                _missingBatteryRetries.TryRemove(key, out _);
                continue;
            }

            if (!_missingBatteryRetries.TryGetValue(key, out var retry))
            {
                // Do not start a 3-5 s BLE session on the same tick that the row
                // disappeared; the first targeted retry is 30 s later.
                _missingBatteryRetries[key] = new MissingBatteryRetry
                {
                    NextAttempt = now + MissingBatteryBaseDelay,
                };
                continue;
            }

            if (retry.Stopped || retry.Attempts >= MaxMissingBatteryRetries || now < retry.NextAttempt)
                continue;

            retry.Attempts++;
            var delay = TimeSpan.FromSeconds(Math.Min(
                TimeSpan.FromMinutes(10).TotalSeconds,
                MissingBatteryBaseDelay.TotalSeconds * Math.Pow(2, retry.Attempts - 1)));
            System.Diagnostics.Debug.Assert(delay <= TimeSpan.FromMinutes(10));
            retry.NextAttempt = now + delay;
            if (retry.Attempts >= MaxMissingBatteryRetries) retry.Stopped = true;
            _ = ProbeMissingBatteryAsync(key);
        }
    }

    private async Task ProbeMissingBatteryAsync(string key)
    {
        if (_viewModel.Refresh.IsDeviceIoPaused) return;
        if (_batteryReadCancellation is not null) return;
        if (!_missingBatteryProbes.TryAdd(key, 0)) return;
        try
        {
            var reading = await _viewModel.Tray
                .ReadBatteryAsync(key, _lifetime.Token).ConfigureAwait(false);
            if (reading?.Percent is not { } percent || _disposed) return;
            _batteryReadings[key] = percent;
            _missingBatteryRetries.TryRemove(key, out _);
            _dispatcherQueue?.TryEnqueue(Refresh);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite(
                "taskbar-battery",
                $"targeted battery retry {key} failed: {exception.Message}");
        }
        finally
        {
            _missingBatteryProbes.TryRemove(key, out _);
        }
    }

    private async Task ReadBatteriesAsync(CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            // Also retry missing BLE values, using the existing selected-session/busy guards.
            var refreshKeys = OverlayBatteryDemand
                ? OverlayOptions.Batteries.Select(item => item.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
            await _viewModel.PrimeDeviceBatteriesAsync(token, refreshKeys);
            token.ThrowIfCancellationRequested();
            var readings = await _viewModel.Tray.ReadBatteriesAsync(token);
            if (token.IsCancellationRequested || _disposed) return;
            // Keep the last good value per device. A failed or sleeping device
            // must not blank the strip until the device actually disappears.
            foreach (var reading in readings)
            {
                if (reading.Percent is { } percent)
                {
                    _batteryReadings[reading.Key] = percent;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("taskbar-battery", exception.ToString());
        }
        finally
        {
            if (ReferenceEquals(_batteryReadCancellation, cancellation))
            {
                _batteryReadCancellation = null;
                _lastBatteryReadAt = DateTimeOffset.UtcNow;
                cancellation.Dispose();
                if (!_disposed && BatteryMonitoringEnabled)
                {
                    _dispatcherQueue?.TryEnqueue(Refresh);
                }
            }
        }
    }

    private void CancelBatteryRead()
    {
        var cancellation = _batteryReadCancellation;
        _batteryReadCancellation = null;
        cancellation?.Cancel();
        cancellation?.Dispose();
    }
}
