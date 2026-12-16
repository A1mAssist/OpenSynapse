namespace OpenSynapse.Core.Devices;

/// <summary>
/// Debounces the fullscreen and game-session signals, then drives the shared
/// polling-rate override engine. A missing game source is treated as
/// unavailable (never as "game running") and is logged once per reason.
/// </summary>
public sealed class PollingRateOverrideCoordinator
{
    private readonly PollingRateOverrideEngine _engine;
    private readonly StableSignalFilter _fullscreen = new();
    private readonly StableSignalFilter _game = new();
    private bool _hasStable;
    private bool _stableFullscreen;
    private bool _stableGame;
    private string? _lastUnavailableReason;

    public PollingRateOverrideCoordinator(
        TimeSpan? retryDelay = null,
        Func<DateTimeOffset>? clock = null)
    {
        _engine = new PollingRateOverrideEngine(retryDelay, clock);
    }

    public PollingRateOverrideEngine Engine => _engine;
    public bool HasStableSignals => _hasStable;
    public bool StableFullscreen => _hasStable && _stableFullscreen;
    public bool StableGameRunning => _hasStable && _stableGame;

    public void Reset()
    {
        _fullscreen.Reset();
        _game.Reset();
        _hasStable = false;
        _stableFullscreen = false;
        _stableGame = false;
        _lastUnavailableReason = null;
    }

    public bool IsApplied(string key) => _engine.IsApplied(key);

    public async Task<bool> TickAsync(
        Func<IReadOnlyList<PollingRateOverrideTarget>> buildTargets,
        bool rawFullscreen,
        GameSessionSnapshot gameSnapshot,
        Func<Func<CancellationToken, Task>, CancellationToken, Task<bool>> runOperation,
        CancellationToken cancellationToken,
        Action<string>? log = null,
        Func<string?>? contextKey = null)
    {
        if (!gameSnapshot.IsAvailable)
        {
            var reason = gameSnapshot.UnavailableReason ?? "game session source unavailable";
            if (!StringComparer.Ordinal.Equals(_lastUnavailableReason, reason))
            {
                _lastUnavailableReason = reason;
                log?.Invoke($"game-session unavailable: {reason}");
            }
        }
        else
        {
            _lastUnavailableReason = null;
        }

        var rawGame = gameSnapshot.IsAvailable && gameSnapshot.IsRunning;
        var fullscreen = _fullscreen.Push(rawFullscreen);
        var game = _game.Push(rawGame);
        if (fullscreen is null || game is null)
        {
            return false;
        }

        var stateChanged = !_hasStable ||
            fullscreen.Value != _stableFullscreen ||
            game.Value != _stableGame;
        _hasStable = true;
        _stableFullscreen = fullscreen.Value;
        _stableGame = game.Value;

        if (!_stableFullscreen && !_stableGame && !stateChanged && !_engine.HasApplied())
        {
            return false;
        }

        var targets = buildTargets();
        var targetsChanged = _engine.UpdateTargets(targets, contextKey?.Invoke());
        var signals = new PollingRateOverrideSignals(_stableGame, _stableFullscreen);
        if (!stateChanged && !targetsChanged && !_engine.HasPending(targets, signals))
        {
            return false;
        }

        if (stateChanged)
        {
            var gameText = gameSnapshot.IsAvailable
                ? _stableGame ? "true" : "false"
                : "unavailable";
            var gameDetail = _stableGame && !string.IsNullOrWhiteSpace(gameSnapshot.GameName)
                ? $" ({gameSnapshot.GameName})"
                : string.Empty;
            log?.Invoke(
                $"detect source={gameSnapshot.Source ?? "none"} " +
                $"fullscreen={(_stableFullscreen ? "true" : "false")} " +
                $"game={gameText}{gameDetail}");
        }

        await _engine.SyncAsync(
            targets,
            signals,
            runOperation,
            cancellationToken,
            log).ConfigureAwait(false);
        return true;
    }

    private sealed class StableSignalFilter
    {
        private bool _raw;
        private bool _hasRaw;
        private int _samples;

        internal bool? Push(bool value)
        {
            if (_hasRaw && value == _raw)
            {
                _samples++;
            }
            else
            {
                _raw = value;
                _hasRaw = true;
                _samples = 1;
            }

            return _samples >= 2 ? value : null;
        }

        internal void Reset()
        {
            _raw = false;
            _hasRaw = false;
            _samples = 0;
        }
    }
}
