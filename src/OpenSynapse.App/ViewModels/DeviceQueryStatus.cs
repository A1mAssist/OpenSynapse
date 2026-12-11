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

    internal void TelemetryReadCompleted(IReadOnlyList<string> errors, bool fullRead)
    {
        if (fullRead)
        {
            _fullTelemetryErrors = errors.ToArray();
            _liveTelemetryErrors = [];
        }
        else
        {
            // A fan/brightness poll cannot confirm that an earlier full query recovered.
            _liveTelemetryErrors = errors.ToArray();
        }
    }

    private static bool IsLightingError(string error) =>
        error.StartsWith("Keyboard brightness:", StringComparison.OrdinalIgnoreCase) ||
        error.StartsWith("Keyboard effect:", StringComparison.OrdinalIgnoreCase);
}
