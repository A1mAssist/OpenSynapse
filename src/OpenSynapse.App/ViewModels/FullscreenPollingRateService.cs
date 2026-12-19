using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Host-side polling-rate overrides for fullscreen applications and real game
/// sessions. Both signals share one coordinator so game, fullscreen and normal
/// rates have a deterministic priority and one restore point. The same tick
/// feeds the media-playback activity window so watching a video is not
/// mistaken for an absent user by the idle device-I/O pause.
/// </summary>
internal sealed class FullscreenPollingRateService
{
    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(2);

    private readonly Func<ProfileDocument> _getProfile;
    private readonly Func<PowerSourceKind> _currentPowerSource;
    private readonly RazerHidWorkspace _razerHid;
    private readonly UsbAccessoriesWorkspace _accessories;
    private readonly RefreshWorkspace _refresh;
    private readonly LocalDiagnosticLog _log;
    private readonly Func<IGameSessionSource> _gameSessionFactory;
    private readonly PollingRateOverrideCoordinator _coordinator = new();
    private readonly FullscreenGameActivityWindow _fullscreenGameActivity = new();
    private readonly MediaPlaybackActivityWindow _mediaPlaybackActivity = new();
    private readonly WindowsMediaPlaybackProbe _mediaPlayback;
    private readonly HashSet<string> _skippedRates = new(StringComparer.Ordinal);
    private readonly object _gate = new();
    private IGameSessionSource? _gameSource;
    private CancellationTokenSource? _run;
    private Task? _loop;

    internal FullscreenPollingRateService(
        Func<ProfileDocument> getProfile,
        Func<PowerSourceKind> currentPowerSource,
        RazerHidWorkspace razerHid,
        UsbAccessoriesWorkspace accessories,
        RefreshWorkspace refresh,
        LocalDiagnosticLog log,
        Func<IGameSessionSource>? gameSessionFactory = null)
    {
        _getProfile = getProfile;
        _currentPowerSource = currentPowerSource;
        _razerHid = razerHid;
        _accessories = accessories;
        _refresh = refresh;
        _refresh.IsFullscreenGameActive = () => IsFullscreenGameActive;
        _log = log;
        _mediaPlayback = new WindowsMediaPlaybackProbe(
            message => _log.TryWrite("fullscreen-polling", message));
        _refresh.IsMediaPlaybackActive = () => IsMediaPlaybackActive;
        _gameSessionFactory = gameSessionFactory ?? (static () => new WindowsGameSessionSource());
    }

    internal bool IsFullscreenGameActive => _fullscreenGameActivity.IsActive(Environment.TickCount64);
    internal bool IsMediaPlaybackActive => _mediaPlaybackActivity.IsActive(Environment.TickCount64);

    public void Start(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            if (_loop is not null)
            {
                return;
            }

            _coordinator.Reset();
            _fullscreenGameActivity.Reset();
            _mediaPlaybackActivity.Reset();
            IGameSessionSource? source = null;
            try
            {
                source = _gameSessionFactory();
                try
                {
                    source.Start();
                    _gameSource = source;
                }
                catch (Exception exception)
                {
                    _log.TryWrite(
                        "fullscreen-polling",
                        $"game session source start failed: {exception.Message}");
                    TryDispose(source, "game session source start cleanup failed");
                }
            }
            catch (Exception exception)
            {
                _log.TryWrite(
                    "fullscreen-polling",
                    $"game session source unavailable: {exception.Message}");
                TryDispose(source, "game session source cleanup failed");
            }

            _run = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _loop = RunAsync(_run.Token);
        }
    }

    public async Task StopAndRestoreAsync()
    {
        Task? loop;
        CancellationTokenSource? run;
        IGameSessionSource? gameSource;
        lock (_gate)
        {
            run = _run;
            loop = _loop;
            gameSource = _gameSource;
            _run = null;
            _loop = null;
            _gameSource = null;
        }

        run?.Cancel();
        if (loop is not null)
        {
            try
            {
                await loop.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
            }
            catch (OperationCanceledException)
            {
            }
        }
        run?.Dispose();
        TryDispose(gameSource, "game session source dispose failed");
        _fullscreenGameActivity.Reset();
        _mediaPlaybackActivity.Reset();
        await RestoreAsync().ConfigureAwait(false);
    }

    private void TryDispose(IGameSessionSource? source, string failureMessage)
    {
        if (source is null)
        {
            return;
        }

        try
        {
            source.Dispose();
        }
        catch (Exception exception)
        {
            _log.TryWrite("fullscreen-polling", $"{failureMessage}: {exception.Message}");
        }
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(SampleInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await TickAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    _log.TryWrite("fullscreen-polling", $"tick failed: {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task TickAsync(CancellationToken cancellationToken)
    {
        if (_refresh.IsDisplayAvailable)
        {
            _mediaPlaybackActivity.Observe(
                await _mediaPlayback.IsPlayingAsync(cancellationToken).ConfigureAwait(false),
                Environment.TickCount64);
        }
        if (_refresh.IsDeviceIoPaused || !_refresh.IsDisplayAvailable)
        {
            return;
        }
        var fullscreen = WindowsFullscreenState.IsFullscreen(out _);
        var game = ReadGameSession();
        _fullscreenGameActivity.Observe(
            fullscreen, game.IsAvailable, game.IsRunning, Environment.TickCount64);
        await _coordinator.TickAsync(
            BuildTargets,
            fullscreen,
            game,
            (operation, token) => _refresh.RunDeviceOperationAsync(operation, token),
            cancellationToken,
            message => _log.TryWrite("fullscreen-polling", message),
            () => $"{_getProfile().ActiveProfileName}|{_currentPowerSource()}").ConfigureAwait(false);
    }

    private GameSessionSnapshot ReadGameSession()
    {
        IGameSessionSource? source;
        lock (_gate)
        {
            source = _gameSource;
        }

        if (source is null)
        {
            return GameSessionSnapshot.Unavailable(
                "game session source not started", "none");
        }

        try
        {
            return source.Read();
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return GameSessionSnapshot.Unavailable(
                $"game session read failed: {exception.Message}", "unknown");
        }
    }

    private IReadOnlyList<PollingRateOverrideTarget> BuildTargets()
    {
        var document = _getProfile();
        var power = _currentPowerSource();
        var targets = new List<PollingRateOverrideTarget>();

        if (_razerHid.DeviceService is { } service)
        {
            foreach (var connection in _razerHid.CurrentConnections)
            {
                var category = connection.Definition.Category;
                if (!connection.IsReady ||
                    category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard) ||
                    connection.Definition.PollingRates.Count == 0 ||
                    !connection.Capabilities.Contains(RazerHidBackendCapability.PollingRateWrite))
                {
                    continue;
                }

                var descriptor = connection.ToDescriptor();
                var resolved = ProfileResolver.ResolveWithDeviceKey(
                    document,
                    descriptor,
                    power,
                    ProfileResolver.GetDeviceKey(descriptor));
                var mouse = category == DeviceCategory.Mouse;
                var key = $"hid:{connection.InstanceId}";
                var fullscreen = mouse
                    ? resolved.Viper.FullscreenPollingRateHertz
                    : resolved.Keyboard.FullscreenPollingRateHertz;
                var inGameSupported = mouse &&
                    NagaV3ProInGamePolling.Supports(connection.Definition.ProductId);
                var inGame = inGameSupported
                    ? NagaV3ProInGamePolling.ResolveRate(
                        resolved.Viper,
                        connection.Definition.ProductId)
                    : null;
                if (fullscreen is null && inGame is null && !_coordinator.IsApplied(key))
                {
                    continue;
                }

                LogUnsupportedRate(
                    key,
                    connection.Definition.ProductId,
                    fullscreen,
                    connection.EffectivePollingRates,
                    _coordinator.StableFullscreen,
                    "fullscreen");
                LogUnsupportedRate(
                    key,
                    connection.Definition.ProductId,
                    inGame,
                    connection.EffectivePollingRates,
                    _coordinator.StableGameRunning,
                    "in-game");

                targets.Add(new PollingRateOverrideTarget(
                    key,
                    connection.Definition.ProductId,
                    connection.EffectivePollingRates,
                    mouse ? resolved.Viper.PollingRateHertz : resolved.Keyboard.PollingRateHertz,
                    fullscreen,
                    inGame,
                    inGameSupported,
                    async ct => await service.GetPollingRateAsync(connection, ct)
                        .ConfigureAwait(false),
                    async (rate, ct) =>
                    {
                        var actual = await service.SetPollingRateAsync(connection, rate, ct)
                            .ConfigureAwait(false);
                        if (actual is int value && value != rate)
                        {
                            throw new InvalidOperationException(
                                $"Polling rate read back as {value} Hz, expected {rate} Hz.");
                        }
                    }));
            }
        }

        foreach (var connection in _accessories.KeyboardConnections)
        {
            var productId = RazerProductAliases.Canonical(connection.ProductId);
            var pollingRates = connection.SupportedPollingRates;
            if (pollingRates.Count == 0) continue;
            var descriptor = new DeviceDescriptor(
                connection.DevicePath,
                connection.Name,
                0x1532,
                productId,
                DeviceAccessState.Available,
                DeviceCapabilityState.PendingValidation,
                0,
                0,
                0,
                "keyboard",
                DeviceCategory.Keyboard);
            var resolved = ProfileResolver.ResolveWithDeviceKey(
                document,
                descriptor,
                power,
                $"{0x1532:X4}:{productId:X4}");
            var key = $"kb:{connection.DevicePath}";
            if (resolved.Keyboard.FullscreenPollingRateHertz is null &&
                !_coordinator.IsApplied(key))
            {
                continue;
            }

            LogUnsupportedRate(
                key,
                connection.DisplayProductId,
                resolved.Keyboard.FullscreenPollingRateHertz,
                pollingRates,
                _coordinator.StableFullscreen,
                "fullscreen");

            RazerKeyboardService? keyboard = null;
            RazerKeyboardService Service() => keyboard ??= new RazerKeyboardService(
                new RazerFeatureTransport(),
                connection.DevicePath,
                TimeSpan.FromMilliseconds(20),
                message => _log.TryWrite("fullscreen-polling", message),
                connection.DisplayProductId);
            targets.Add(new PollingRateOverrideTarget(
                key,
                connection.DisplayProductId,
                pollingRates,
                resolved.Keyboard.PollingRateHertz,
                resolved.Keyboard.FullscreenPollingRateHertz,
                null,
                false,
                ct => Service().GetPollingRateAsync(ct),
                (rate, ct) => Service().SetPollingRateAsync(rate, ct)));
        }

        return targets;
    }

    private void LogUnsupportedRate(
        string key,
        ushort productId,
        int? rate,
        IReadOnlyList<int> supportedRates,
        bool signalActive,
        string mode)
    {
        if (!signalActive || rate is not int value || supportedRates.Contains(value))
        {
            return;
        }

        if (_skippedRates.Add($"{key}:{mode}:{value}"))
        {
            _log.TryWrite(
                "fullscreen-polling",
                $"skip {mode} 1532:{productId:X4}: {value} Hz is not supported");
        }
    }

    private async Task RestoreAsync()
    {
        if (!_coordinator.Engine.HasApplied())
        {
            return;
        }

        IReadOnlyList<PollingRateOverrideTarget> targets;
        try
        {
            targets = BuildTargets();
        }
        catch (Exception exception)
        {
            _log.TryWrite(
                "fullscreen-polling",
                $"restore targets unavailable: {exception.Message}");
            return;
        }

        using var timeout = new CancellationTokenSource(RestoreTimeout);
        await _coordinator.Engine.RestoreAsync(
            targets,
            (operation, token) => _refresh.RunDeviceOperationAsync(operation, token),
            timeout.Token,
            message => _log.TryWrite("fullscreen-polling", message)).ConfigureAwait(false);
    }
}
