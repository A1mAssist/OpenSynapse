namespace OpenSynapse.Windows.Lighting;

internal enum ChromaLightingSource { None, Sdk, Rest }

/// <summary>One external lighting owner across the SDK and REST hosts.</summary>
internal sealed class ChromaLightingSession(
    Func<Task> suspendLighting,
    Func<Task> restoreLighting,
    Func<bool> enabled,
    Func<bool>? needsSuspension = null,
    Func<int, bool>? hasTargets = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _owner;
    private bool _outputAvailable = true;
    private volatile bool _restorePending;
    private bool _needsTakeover;
    private readonly Dictionary<int, Func<CancellationToken, Task<bool>>> _latestFrames = [];
    private int _ruleBlocked;

    internal bool IsActive => Volatile.Read(ref _owner) != 0;
    internal bool IsOwnedBy(ChromaLightingSource source) => Volatile.Read(ref _owner) == (int)source;
    internal bool HasPendingRestore => _restorePending;
    internal bool IsRuleBlocked => Volatile.Read(ref _ruleBlocked) != 0;

    internal async Task<bool> ApplyAsync(
        ChromaLightingSource source,
        Func<CancellationToken, Task<bool>> apply,
        CancellationToken cancellationToken,
        int channel = 0)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!enabled()) return true;
            if (IsRuleBlocked)
            {
                // Profile lighting owns the output; keep the frame for replay instead of
                // reporting an error to the game.
                _latestFrames[channel] = apply;
                return true;
            }
            if (!HasTargets(channel))
            {
                if (_owner == (int)source)
                {
                    _latestFrames.Remove(channel);
                    await RestoreIfNoTargetsAsync().ConfigureAwait(false);
                }
                return true;
            }
            if (IsActive && _owner != (int)source) return false;
            if (!_outputAvailable)
            {
                if (!IsActive) _needsTakeover = true;
                Volatile.Write(ref _owner, (int)source);
                _latestFrames[channel] = apply;
                return true;
            }
            if (!IsActive || _needsTakeover || needsSuspension?.Invoke() == true)
            {
                // Mark ownership before suspension; partial takeover still needs cleanup.
                Volatile.Write(ref _owner, (int)source);
                try { await suspendLighting().ConfigureAwait(false); }
                catch
                {
                    Volatile.Write(ref _owner, 0);
                    _latestFrames.Clear();
                    await restoreLighting().ConfigureAwait(false);
                    throw;
                }
                _needsTakeover = false;
            }
            cancellationToken.ThrowIfCancellationRequested();
            _latestFrames[channel] = apply;
            var applied = await apply(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return applied;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_owner == (int)source) await ReleaseCoreAsync().ConfigureAwait(false);
            throw;
        }
        finally { _gate.Release(); }
    }

    internal async Task ReleaseAsync(ChromaLightingSource source)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_owner != (int)source) return;
            await ReleaseCoreAsync().ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    internal async Task RefreshTargetsAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await RestoreIfNoTargetsAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// While a per-application profile owns lighting, Chroma frames are accepted but
    /// not written. Releasing the block repaints the last frame per channel.
    /// </summary>
    internal async Task SetRuleBlockedAsync(bool blocked, Func<Task>? stopOutput = null)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (IsRuleBlocked == blocked) return;
            Volatile.Write(ref _ruleBlocked, blocked ? 1 : 0);
            if (blocked)
            {
                if (IsActive && stopOutput is not null) await stopOutput().ConfigureAwait(false);
                return;
            }
            if (IsActive && _outputAvailable)
            {
                foreach (var (channel, frame) in _latestFrames)
                    if (HasTargets(channel)) await frame(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }
    }

    private bool HasTargets(int channel) => hasTargets?.Invoke(channel) != false;

    private Task RestoreIfNoTargetsAsync() =>
        IsActive && !_latestFrames.Keys.Any(HasTargets) ? ReleaseCoreAsync() : Task.CompletedTask;

    private async Task ReleaseCoreAsync()
    {
        var neverTookOver = _needsTakeover;
        Volatile.Write(ref _owner, 0);
        _latestFrames.Clear();
        _needsTakeover = false;
        // Frames queued while asleep have not suspended or written any lighting.
        if (neverTookOver || IsRuleBlocked) return;
        if (_outputAvailable) await restoreLighting().ConfigureAwait(false);
        else _restorePending = true;
    }

    internal async Task SetOutputAvailableAsync(bool available, Func<Task> stopOutput)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_outputAvailable == available) return;
            if (available && _restorePending)
            {
                _restorePending = false;
                try { await restoreLighting().ConfigureAwait(false); }
                catch { _restorePending = true; throw; }
            }
            _outputAvailable = available;
            if (available) await RestoreIfNoTargetsAsync().ConfigureAwait(false);
            if (!available && IsActive) await stopOutput().ConfigureAwait(false);
            else if (available && IsActive && enabled())
            {
                if (IsRuleBlocked) return;
                if (_needsTakeover || needsSuspension?.Invoke() == true)
                {
                    await suspendLighting().ConfigureAwait(false);
                    _needsTakeover = false;
                }
                // Static clients send only once; waking must repaint without another game frame.
                foreach (var (channel, frame) in _latestFrames)
                    if (HasTargets(channel)) await frame(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally { _gate.Release(); }
    }
}
