using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Lighting;

public sealed partial class StudioHidOutputRouter
{
    public IReadOnlyCollection<string> OwnedInstanceIds =>
        _outputs.Where(pair => pair.Value.Touched).Select(pair => pair.Key).ToArray();

    /// <summary>Optional card restore, called under the gate for live owned targets only.</summary>
    public Func<IReadOnlyCollection<string>, Task>? RestoreTargetsAsync { get; set; }

    // A card without a configured effect has nothing to replay. A rejected write is still a failure.
    internal Func<RazerHidDeviceConnection, Task<bool>>? UseBaselineAsync { get; set; }

    /// <summary>
    /// Selects HID InstanceIds. Null means All; an empty collection selects nothing.
    /// Waits for in-flight writes and restores only departing targets. Failures stay
    /// pending and are reported through RestoreFailed; retained sources keep their timeline.
    /// </summary>
    public async Task SetTargetsAsync(
        IReadOnlyCollection<string>? targetIds, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var selected = targetIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
        await _applyGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Volatile.Write(ref _targetIds, selected);
            await RestoreOutputsAsync(false, true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _applyGate.Release();
        }
    }

    private bool IsSelected(string id) => Volatile.Read(ref _targetIds)?.Contains(id) ?? true;

    private async Task<bool> RestoreTargetAsync(RazerHidDeviceConnection current,
        RazerHidLightingBaseline? baseline, bool applyFallback, List<string> failures, CancellationToken cancellationToken)
    {
        var restore = RestoreTargetsAsync;
        if (restore is not null)
        {
            var useBaseline = UseBaselineAsync is { } lookup && await lookup(current).ConfigureAwait(false);
            // The card lookup may yield to the UI while the endpoint changes or sleeps.
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsCurrentEndpoint(current) || IsOutputSuspended?.Invoke(current.InstanceId) == true) return false;
            if (!useBaseline)
            {
                await restore([current.InstanceId]).ConfigureAwait(false);
                return true;
            }
        }

        if (baseline is not null)
        {
            var errors = await baseline.RestoreAsync(_service, current, cancellationToken).ConfigureAwait(false);
            if (errors.Count != 0) ReportRestoreFailure(current, errors, failures);
            return errors.Count == 0;
        }

        if (!applyFallback && restore is null) return false;
        if (!await RazerHidLightingBaseline.ApplyExitEffectAsync(_service, current, cancellationToken).ConfigureAwait(false))
            throw new NotSupportedException(
                "The device exposes no readable original effect and does not admit the documented Studio exit effect.");
        if (restore is null)
            RestoreFailed?.Invoke(current.Definition.DisplayName, new NotSupportedException(
                "The device exposes no readable original effect; the documented Studio exit effect (Spectrum) was applied."));
        return true;
    }

    private void ReportRestoreFailure(
        RazerHidDeviceConnection connection,
        IReadOnlyList<Exception> restoreFailures,
        List<string> failures)
    {
        var error = restoreFailures.Count == 1
            ? restoreFailures[0]
            : new AggregateException(restoreFailures);
        RestoreFailed?.Invoke(connection.Definition.DisplayName, error);
        failures.Add($"{connection.Definition.DisplayName}: {error.Message}");
    }
}
