namespace OpenSynapse.App.ViewModels;

internal sealed class DeviceQueryStatus
{
    internal string? DiscoveryError { get; private set; }
    private IReadOnlyList<string> _fullTelemetryErrors = [];
    private IReadOnlyList<string> _liveTelemetryErrors = [];
    private long _lastFullReadMilliseconds;

    internal int FailureCount =>
        (string.IsNullOrWhiteSpace(DiscoveryError) ? 0 : 1) +
        _fullTelemetryErrors.Concat(_liveTelemetryErrors).Distinct(StringComparer.Ordinal).Count();

    internal bool ShouldRetryFullRead(long nowMilliseconds) =>
        (_fullTelemetryErrors.Count > 0 || _liveTelemetryErrors.Count > 0) &&
        nowMilliseconds - _lastFullReadMilliseconds >= 10_000;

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
}
