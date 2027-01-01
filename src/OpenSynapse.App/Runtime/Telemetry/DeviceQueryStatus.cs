using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

internal sealed class DeviceQueryStatus
{
    internal string? DiscoveryError { get; private set; }
    private IReadOnlyList<string> _fullTelemetryErrors = [];
    private IReadOnlyList<string> _liveTelemetryErrors = [];
    private long _lastFullReadMilliseconds;
    private bool _lightingSuspended;

    internal int FailureCount =>
        (string.IsNullOrWhiteSpace(DiscoveryError) ? 0 : 1) +
        CountedErrors.Count();

    internal IEnumerable<string> ThermalWarnings => CountedErrors.Where(BladeCapabilityErrors.IsZoneMismatch);

    internal bool ShouldRetryFullRead(long nowMilliseconds) =>
        CountedErrors.Any() &&
        nowMilliseconds - _lastFullReadMilliseconds >= 10_000;

    private IEnumerable<string> CountedErrors =>
        _fullTelemetryErrors.Concat(_liveTelemetryErrors)
            .Where(error => !_lightingSuspended || !IsLightingError(error))
            .Distinct(StringComparer.Ordinal);

    internal void SetLightingSuspended(bool suspended) => _lightingSuspended = suspended;

    internal void ClearLightingErrors()
    {
        _fullTelemetryErrors = _fullTelemetryErrors.Where(error => !IsLightingError(error)).ToArray();
        _liveTelemetryErrors = _liveTelemetryErrors.Where(error => !IsLightingError(error)).ToArray();
    }

    internal void DiscoveryCompleted(string? error) => DiscoveryError = error;

    internal void FullReadStarted(long nowMilliseconds) => _lastFullReadMilliseconds = nowMilliseconds;

    internal void TelemetryReadCompleted(IReadOnlyList<string> errors, bool fullRead,
        bool confirmedFanMode = false, bool confirmedPerformanceMode = false)
    {
        if (fullRead)
        {
            _fullTelemetryErrors = errors.ToArray();
            _liveTelemetryErrors = [];
        }
        else
        {
            // A live poll can resolve a previous zone disagreement, but only for
            // the mode it actually read. Keep unrelated full-read failures.
            bool KeepError(string error) =>
                !(confirmedFanMode && error == BladeCapabilityErrors.FanZonesFanMismatch) &&
                !(confirmedPerformanceMode && error == BladeCapabilityErrors.FanZonesPerformanceMismatch);

            if (_fullTelemetryErrors.Any(BladeCapabilityErrors.IsZoneMismatch))
                _fullTelemetryErrors = _fullTelemetryErrors.Where(KeepError).ToArray();
            // A later timeout is not evidence that a previously observed split
            // healed. Keep that warning until both reports for that field agree.
            _liveTelemetryErrors = _liveTelemetryErrors.Any(BladeCapabilityErrors.IsZoneMismatch)
                ? _liveTelemetryErrors.Where(BladeCapabilityErrors.IsZoneMismatch).Where(KeepError)
                    .Union(errors, StringComparer.Ordinal).ToArray()
                : errors.ToArray();
        }
    }

    private static bool IsLightingError(string error) =>
        error.StartsWith("Keyboard brightness:", StringComparison.OrdinalIgnoreCase) ||
        error.StartsWith("Keyboard effect:", StringComparison.OrdinalIgnoreCase);
}
