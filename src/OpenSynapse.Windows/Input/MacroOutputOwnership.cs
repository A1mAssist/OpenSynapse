using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

internal readonly record struct InputKey(
    MacroInputKind Kind,
    int Code,
    bool Extended,
    int DeviceId = 0,
    string? InstanceId = null);

internal sealed class MacroOutputOwnership(IMacroInputSink sink, Action<string>? log)
{
    private readonly SemaphoreSlim _outputGate = new(1, 1);
    private readonly Dictionary<InputKey, HashSet<object>> _outputOwners = [];
    private readonly Dictionary<InputKey, MacroInput> _pendingOutputReleases = [];
    private volatile bool _hasPendingReleases;
    private bool _deferredFlush;

    internal bool HasPendingReleases => _hasPendingReleases;

    internal Task SendInputAsync(
        MacroInput input,
        bool isDown,
        CancellationToken cancellationToken)
    {
        return sink.SendAsync(new MacroStep
        {
            Kind = MacroStepKind.Input,
            Input = input,
            IsDown = isDown,
        }, cancellationToken);
    }

    internal async Task SendOwnedInputAsync(InputKey key, MacroInput input, bool isDown, object owner,
        CancellationToken cancellationToken)
    {
        await _outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var recovered = await RetryPendingOutputReleaseAsync(key).ConfigureAwait(false);
            _outputOwners.TryGetValue(key, out var owners);
            if (isDown)
            {
                // Another owner already holds the output; adding a claim needs no OS event.
                if (owners is null || owners.Contains(owner))
                    await SendInputAsync(input, true, cancellationToken).ConfigureAwait(false);
                if (owners is null) _outputOwners[key] = owners = [];
                owners.Add(owner);
            }
            else if (!recovered)
            {
                if (owners is not null && (!owners.Remove(owner) || owners.Count != 0)) return;
                _outputOwners.Remove(key);
                try
                {
                    await SendInputAsync(input, false, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    _pendingOutputReleases[key] = input.Clone();
                    _hasPendingReleases = true;
                    throw;
                }
            }
            if (_deferredFlush && _outputOwners.Count == 0)
                await FlushLockedAsync().ConfigureAwait(false);
        }
        finally { _outputGate.Release(); }
    }

    internal async Task RetryPendingOutputReleasesAsync(CancellationToken cancellationToken)
    {
        await _outputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var key in _pendingOutputReleases.Keys.ToArray())
                await RetryPendingOutputReleaseAsync(key).ConfigureAwait(false);
        }
        finally { _outputGate.Release(); }
    }

    internal async Task FlushPendingOutputReleasesAsync(bool shutdown = false)
    {
        await _outputGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try { await FlushLockedAsync(shutdown).ConfigureAwait(false); }
        finally { _outputGate.Release(); }
    }

    private async Task FlushLockedAsync(bool shutdown = false)
    {
        foreach (var key in _pendingOutputReleases.Keys.ToArray())
        {
            try { await RetryPendingOutputReleaseAsync(key).ConfigureAwait(false); }
            catch { /* Retain the key for the fallback. */ }
        }
        if (!_hasPendingReleases && (!shutdown || _outputOwners.Count == 0)) return;

        // ReleaseAll would drop unrelated keys. Retry once the last live claim ends.
        _deferredFlush = !shutdown && _outputOwners.Count != 0;
        if (_deferredFlush) return;
        log?.Invoke($"pending release fallback keys={_pendingOutputReleases.Count}");
        try
        {
            await sink.ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
            _pendingOutputReleases.Clear();
            _hasPendingReleases = false;
        }
        catch (Exception exception)
        {
            log?.Invoke($"release-all fallback failed: {exception.Message}");
        }
    }

    // The output gate keeps a new owner from claiming the key until recovery succeeds.
    private async Task<bool> RetryPendingOutputReleaseAsync(InputKey key)
    {
        if (!_pendingOutputReleases.TryGetValue(key, out var input)) return false;
        await SendInputAsync(input, isDown: false, CancellationToken.None).ConfigureAwait(false);
        _pendingOutputReleases.Remove(key);
        _hasPendingReleases = _pendingOutputReleases.Count > 0;
        if (!_hasPendingReleases) _deferredFlush = false;
        return true;
    }
}
