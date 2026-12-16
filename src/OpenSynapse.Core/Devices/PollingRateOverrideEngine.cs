namespace OpenSynapse.Core.Devices;

public sealed record PollingRateOverrideTarget(
    string Key,
    ushort ProductId,
    IReadOnlyList<int> SupportedRates,
    int? NormalRate,
    int? FullscreenRate,
    int? InGameRate,
    bool InGameSupported,
    Func<CancellationToken, Task<int?>> ReadRateAsync,
    Func<int, CancellationToken, Task> WriteRateAsync);

public readonly record struct PollingRateOverrideSignals(bool GameRunning, bool Fullscreen);

/// <summary>
/// Owns the per-device override state. Hardware reads happen only when a
/// target enters, exits, changes target or must be re-applied after a profile
/// write; idle samples do no hardware I/O.
/// </summary>
public sealed class PollingRateOverrideEngine
{
    private static readonly TimeSpan DefaultRetryDelay = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, TargetState> _states = new(StringComparer.Ordinal);
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _retryDelay;
    private readonly object _gate = new();
    private string? _contextKey;

    public PollingRateOverrideEngine(
        TimeSpan? retryDelay = null,
        Func<DateTimeOffset>? clock = null)
    {
        _retryDelay = retryDelay ?? DefaultRetryDelay;
        _clock = clock ?? (static () => DateTimeOffset.UtcNow);
    }

    public bool IsApplied(string key)
    {
        lock (_gate)
        {
            return _states.TryGetValue(key, out var state) && state.Applied;
        }
    }

    public bool HasApplied()
    {
        lock (_gate)
        {
            return _states.Values.Any(state => state.Applied);
        }
    }

    public bool UpdateTargets(
        IReadOnlyList<PollingRateOverrideTarget> targets,
        string? contextKey = null)
    {
        var changed = false;
        var present = new HashSet<string>(StringComparer.Ordinal);
        lock (_gate)
        {
            var contextChanged = contextKey is not null &&
                !StringComparer.Ordinal.Equals(_contextKey, contextKey);
            if (contextKey is not null)
            {
                _contextKey = contextKey;
            }

            foreach (var target in targets)
            {
                present.Add(target.Key);
                var state = StateForLocked(target.Key);
                if (!state.Present)
                {
                    state.Present = true;
                    changed = true;
                }
                else if (state.NormalRate != target.NormalRate ||
                         state.FullscreenRate != target.FullscreenRate ||
                         state.InGameRate != target.InGameRate ||
                         state.InGameSupported != target.InGameSupported ||
                         !state.SupportedRates.SequenceEqual(target.SupportedRates))
                {
                    changed = true;
                }

                state.NormalRate = target.NormalRate;
                state.FullscreenRate = target.FullscreenRate;
                state.InGameRate = target.InGameRate;
                state.InGameSupported = target.InGameSupported;
                state.SupportedRates = target.SupportedRates.ToArray();
            }

            foreach (var state in _states.Values)
            {
                if (!present.Contains(state.Key))
                {
                    state.Present = false;
                }
                else if ((changed || contextChanged) && state.Applied)
                {
                    // A profile/power switch may have written the normal rate over
                    // the override, even when the resolved rate values are unchanged.
                    state.NeedsReapply = true;
                }
            }
        }

        return changed;
    }

    public bool HasPending(
        IReadOnlyList<PollingRateOverrideTarget> targets,
        PollingRateOverrideSignals signals)
    {
        var now = _clock();
        lock (_gate)
        {
            foreach (var target in targets)
            {
                var state = StateForLocked(target.Key);
                if (now >= state.NextAttemptAt && NeedsWork(target, state, signals))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public async Task SyncAsync(
        IReadOnlyList<PollingRateOverrideTarget> targets,
        PollingRateOverrideSignals signals,
        Func<Func<CancellationToken, Task>, CancellationToken, Task<bool>> runOperation,
        CancellationToken cancellationToken,
        Action<string>? log = null)
    {
        foreach (var target in targets)
        {
            TargetState state;
            lock (_gate)
            {
                state = StateForLocked(target.Key);
                if (_clock() < state.NextAttemptAt || !NeedsWork(target, state, signals))
                {
                    continue;
                }
            }

            try
            {
                var effectiveFullscreen = Supported(target, target.FullscreenRate);
                var effectiveInGame = target.InGameSupported
                    ? Supported(target, target.InGameRate)
                    : null;
                var current = await ReadRateSafeAsync(target, cancellationToken)
                    .ConfigureAwait(false);
                PollingRateOverrideDecision decision;
                lock (_gate)
                {
                    decision = PollingRateOverridePolicy.Decide(
                        signals.GameRunning,
                        signals.Fullscreen,
                        state.Applied,
                        state.ActiveKind,
                        state.AppliedRate,
                        state.NeedsReapply,
                        target.NormalRate,
                        effectiveFullscreen,
                        effectiveInGame,
                        target.InGameSupported,
                        state.Captured,
                        current);
                }

                if (decision.WriteRate is int writeRate)
                {
                    var executed = await runOperation(
                        ct => target.WriteRateAsync(writeRate, ct),
                        cancellationToken).ConfigureAwait(false);
                    if (!executed)
                    {
                        continue;
                    }

                    var action = decision.Applied
                        ? $"enter {decision.AppliedKind}"
                        : "exit";
                    log?.Invoke(
                        $"{action} 1532:{target.ProductId:X4} " +
                        $"{(current is int observed ? observed.ToString() : "unknown")} -> {writeRate} Hz");
                }

                lock (_gate)
                {
                    if (decision.CaptureCurrent)
                    {
                        state.Captured = current;
                    }

                    state.Applied = decision.Applied;
                    state.ActiveKind = decision.AppliedKind;
                    state.AppliedRate = decision.AppliedRate;
                    state.NeedsReapply = false;
                    if (!decision.Applied)
                    {
                        state.Captured = null;
                    }

                    state.NextAttemptAt = DateTimeOffset.MinValue;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    state.NextAttemptAt = _clock() + _retryDelay;
                    if (state.Applied)
                    {
                        state.NeedsReapply = true;
                    }
                }

                log?.Invoke($"1532:{target.ProductId:X4}: {exception.Message}");
            }
        }
    }

    public async Task RestoreAsync(
        IReadOnlyList<PollingRateOverrideTarget> targets,
        Func<Func<CancellationToken, Task>, CancellationToken, Task<bool>> runOperation,
        CancellationToken cancellationToken,
        Action<string>? log = null)
    {
        TargetState[] applied;
        lock (_gate)
        {
            applied = _states.Values.Where(state => state.Applied).ToArray();
        }

        if (applied.Length == 0)
        {
            return;
        }

        var byKey = targets.ToDictionary(target => target.Key, StringComparer.Ordinal);
        foreach (var state in applied)
        {
            if (!byKey.TryGetValue(state.Key, out var target) ||
                (state.Captured ?? target.NormalRate) is not int restore)
            {
                continue;
            }

            try
            {
                if (!await runOperation(
                        ct => target.WriteRateAsync(restore, ct),
                        cancellationToken).ConfigureAwait(false))
                {
                    continue;
                }

                lock (_gate)
                {
                    state.Applied = false;
                    state.ActiveKind = PollingRateOverrideKind.None;
                    state.AppliedRate = null;
                    state.Captured = null;
                    state.NeedsReapply = false;
                }

                log?.Invoke(
                    $"exit 1532:{target.ProductId:X4} unknown -> {restore} Hz");
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                log?.Invoke(
                    $"restore failed 1532:{target.ProductId:X4}: {exception.Message}");
            }
        }
    }

    private static int? Supported(PollingRateOverrideTarget target, int? rate) =>
        rate is int value && target.SupportedRates.Contains(value) ? value : null;

    private static bool NeedsWork(
        PollingRateOverrideTarget target,
        TargetState state,
        PollingRateOverrideSignals signals)
    {
        var effectiveInGame = target.InGameSupported ? Supported(target, target.InGameRate) : null;
        var effectiveFullscreen = Supported(target, target.FullscreenRate);
        var desiredKind = PollingRateOverrideKind.None;
        int? desiredRate = null;
        if (signals.GameRunning && effectiveInGame is int gameRate)
        {
            desiredKind = PollingRateOverrideKind.InGame;
            desiredRate = gameRate;
        }
        else if (signals.Fullscreen && effectiveFullscreen is int fullscreenRate)
        {
            desiredKind = PollingRateOverrideKind.Fullscreen;
            desiredRate = fullscreenRate;
        }

        if (desiredKind != PollingRateOverrideKind.None)
        {
            return !state.Applied ||
                state.NeedsReapply ||
                state.ActiveKind != desiredKind ||
                state.AppliedRate != desiredRate;
        }

        return state.Applied;
    }

    private static async Task<int?> ReadRateSafeAsync(
        PollingRateOverrideTarget target,
        CancellationToken cancellationToken)
    {
        try
        {
            return await target.ReadRateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or InvalidOperationException or
                TimeoutException or NotSupportedException or ArgumentOutOfRangeException or
                UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private TargetState StateForLocked(string key)
    {
        if (!_states.TryGetValue(key, out var state))
        {
            state = new TargetState(key);
            _states[key] = state;
        }

        return state;
    }

    private sealed class TargetState(string key)
    {
        internal string Key { get; } = key;
        internal bool Present { get; set; }
        internal bool Applied { get; set; }
        internal bool NeedsReapply { get; set; }
        internal PollingRateOverrideKind ActiveKind { get; set; }
        internal int? AppliedRate { get; set; }
        internal int? Captured { get; set; }
        internal int? NormalRate { get; set; }
        internal int? FullscreenRate { get; set; }
        internal int? InGameRate { get; set; }
        internal bool InGameSupported { get; set; }
        internal int[] SupportedRates { get; set; } = [];
        internal DateTimeOffset NextAttemptAt { get; set; }
    }
}
