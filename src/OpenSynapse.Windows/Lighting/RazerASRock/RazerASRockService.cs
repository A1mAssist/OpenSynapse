using System.Management;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Native ASRock Chroma adapter for the three Razer Edition boards in the official
/// ASROCK_EDITION_TO_NAME_MAP. It uses the installed RzASRock.dll client against an
/// already-running RzDLLService; it never installs or starts services. Writes carry
/// no hardware-readback API in this FFI, so rollback uses this session's last
/// confirmed write and is explicitly marked unavailable when no snapshot exists.
/// </summary>
public sealed class RazerASRockService : IDisposable
{
    private readonly Func<(string? Product, string? Error)> _boardQuery;
    private readonly Func<IRazerASRockNative?> _nativeLoader;
    private readonly Action<string>? _diagnostic;
    private readonly TimeProvider _timeProvider;
    private readonly object _initializeGate = new();
    private readonly object _operationGate = new();
    private readonly Dictionary<RazerASRockChannel, int> _lastBrightness = new();
    private readonly Dictionary<RazerASRockChannel, AppliedStaticEffect> _lastStatic = new();
    private IRazerASRockNative? _native;
    private RazerASRockAvailability _availability = RazerASRockAvailability.NotInitialized;
    private bool _initializeAttempted;
    private bool _nativeInitialized;
    private bool _deviceInitialized;
    private bool _disposed;
    private DateTimeOffset _nextCustomFrameAllowedAt;

    public RazerASRockService(Action<string>? diagnostic = null)
        : this(QueryBoardProduct, static () => RazerASRockNative.Load(), diagnostic, TimeProvider.System)
    {
    }

    internal RazerASRockService(
        Func<(string? Product, string? Error)> boardQuery,
        Func<IRazerASRockNative?> nativeLoader,
        Action<string>? diagnostic = null,
        TimeProvider? timeProvider = null)
    {
        _boardQuery = boardQuery;
        _nativeLoader = nativeLoader;
        _diagnostic = diagnostic;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public RazerASRockAvailability Availability
    {
        get
        {
            lock (_initializeGate)
            {
                return _availability;
            }
        }
    }

    public RazerASRockAvailability Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_initializeGate)
        {
            if (_initializeAttempted)
            {
                return _availability;
            }

            _initializeAttempted = true;
            string? boardProduct;
            string? queryError;
            try
            {
                (boardProduct, queryError) = _boardQuery();
            }
            catch (Exception exception)
            {
                boardProduct = null;
                queryError = exception.Message;
            }

            if (!string.IsNullOrWhiteSpace(queryError) || string.IsNullOrWhiteSpace(boardProduct))
            {
                _availability = new RazerASRockAvailability(
                    RazerASRockStatus.BoardQueryFailed,
                    queryError ?? "Win32_BaseBoard did not return a Product value.",
                    boardProduct);
                _diagnostic?.Invoke(_availability.Message!);
                return _availability;
            }

            boardProduct = boardProduct.Trim();
            if (!RazerASRockBoardCatalog.TryResolve(boardProduct, out var expectedEdition))
            {
                _availability = new RazerASRockAvailability(
                    RazerASRockStatus.UnsupportedMainboard,
                    $"Mainboard '{boardProduct}' is not one of the three ASRock Taichi Razer Edition boards.",
                    boardProduct);
                return _availability;
            }

            IRazerASRockNative? native;
            try
            {
                native = _nativeLoader();
            }
            catch (Exception exception)
            {
                _availability = new RazerASRockAvailability(
                    RazerASRockStatus.NativeLoadFailed,
                    $"Loading RzASRock.dll threw {exception.GetType().Name}: {exception.Message}",
                    boardProduct,
                    expectedEdition);
                _diagnostic?.Invoke(_availability.Message!);
                return _availability;
            }

            if (native is null)
            {
                _availability = new RazerASRockAvailability(
                    RazerASRockStatus.NativeMissing,
                    "RzASRock.dll was not found.",
                    boardProduct,
                    expectedEdition);
                return _availability;
            }

            if (!native.IsLoaded)
            {
                _availability = new RazerASRockAvailability(
                    RazerASRockStatus.NativeLoadFailed,
                    native.LoadFailure ?? "RzASRock.dll could not be loaded.",
                    boardProduct,
                    expectedEdition,
                    native.DllPath,
                    native.DllVersion);
                native.Dispose();
                return _availability;
            }

            _native = native;
            try
            {
                if (!native.IsServerRunning())
                {
                    return FailAndDispose(new RazerASRockAvailability(
                        RazerASRockStatus.ServiceUnavailable,
                        "RzDLLService is not running. Start the installed Razer service and retry; OpenSynapse does not launch it.",
                        boardProduct,
                        expectedEdition,
                        native.DllPath,
                        native.DllVersion));
                }

                if (!native.Initialize())
                {
                    return FailAndDispose(new RazerASRockAvailability(
                        RazerASRockStatus.InitializeFailed,
                        "RzASRock Initialize failed.",
                        boardProduct,
                        expectedEdition,
                        native.DllPath,
                        native.DllVersion));
                }

                _nativeInitialized = true;
                if (!native.DeviceInit())
                {
                    return FailAndDispose(new RazerASRockAvailability(
                        RazerASRockStatus.DeviceInitFailed,
                        "RzASRock DeviceInit failed.",
                        boardProduct,
                        expectedEdition,
                        native.DllPath,
                        native.DllVersion));
                }

                _deviceInitialized = true;
                var edition = native.GetEdition();
                if (edition < 0 ||
                    !Enum.IsDefined(typeof(RazerASRockBoardEdition), edition) ||
                    (RazerASRockBoardEdition)edition != expectedEdition)
                {
                    return FailAndDispose(new RazerASRockAvailability(
                        RazerASRockStatus.UnsupportedEdition,
                        $"Baseboard '{boardProduct}' expects edition {(int)expectedEdition}, but RzASRock reported {edition}.",
                        boardProduct,
                        expectedEdition,
                        native.DllPath,
                        native.DllVersion));
                }

                _availability = new RazerASRockAvailability(
                    RazerASRockStatus.Ready,
                    null,
                    boardProduct,
                    expectedEdition,
                    native.DllPath,
                    native.DllVersion);
                return _availability;
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"ASRock initialization threw: {exception.Message}");
                return FailAndDispose(new RazerASRockAvailability(
                    RazerASRockStatus.NativeFailure,
                    $"ASRock initialization failed: {exception.Message}",
                    boardProduct,
                    expectedEdition,
                    native.DllPath,
                    native.DllVersion));
            }
        }
    }

    public void SetBrightness(RazerASRockChannel channel, int brightnessPercent)
    {
        lock (_operationGate)
        {
            var native = EnsureReady();
            var validatedChannel = RazerASRockProtocol.ValidateChannel(channel);
            ValidatePercent(brightnessPercent, nameof(brightnessPercent), "Brightness");
            var hasPrevious = _lastBrightness.TryGetValue(validatedChannel, out var previous);
            try
            {
                if (native.SetBrightness((int)validatedChannel, brightnessPercent))
                {
                    _lastBrightness[validatedChannel] = brightnessPercent;
                    return;
                }

                throw new InvalidOperationException("RzASRock SetBrightness returned false.");
            }
            catch (Exception exception)
            {
                bool attempted = false;
                bool succeeded = false;
                if (hasPrevious)
                {
                    attempted = true;
                    try
                    {
                        succeeded = native.SetBrightness((int)validatedChannel, previous);
                    }
                    catch (Exception rollbackException)
                    {
                        _diagnostic?.Invoke($"ASRock brightness rollback failed: {rollbackException.Message}");
                    }
                }

                throw new RazerASRockException(
                    $"Setting brightness on {validatedChannel} failed: {exception.Message}",
                    exception,
                    attempted,
                    succeeded);
            }
        }
    }

    /// <summary>
    /// Applies one static/pattern effect using the middleware's Chroma-id mapping.
    /// Missing color follows the official default red (255, 0, 0).
    /// </summary>
    public void ApplyChromaEffect(
        RazerASRockChannel channel,
        int chromaEffectId,
        RazerASRockColor? color = null,
        int rate = 100)
    {
        var validatedChannel = RazerASRockProtocol.ValidateChannel(channel);
        var effect = RazerASRockProtocol.MapChromaEffectId(chromaEffectId);
        ValidatePercent(rate, nameof(rate), "Effect rate");
        var effectiveColor = color ?? RazerASRockColor.DefaultRed;
        lock (_operationGate)
        {
            var native = EnsureReady();
            var next = new AppliedStaticEffect(
                (int)effect,
                effectiveColor.Red,
                effectiveColor.Green,
                effectiveColor.Blue,
                rate);
            var hasPrevious = _lastStatic.TryGetValue(validatedChannel, out var previous);
            try
            {
                if (native.SetStaticEffect(
                        (int)validatedChannel,
                        next.Effect,
                        next.Red,
                        next.Green,
                        next.Blue,
                        next.Speed))
                {
                    _lastStatic[validatedChannel] = next;
                    return;
                }

                throw new InvalidOperationException("RzASRock SetStaticEffect returned false.");
            }
            catch (Exception exception)
            {
                bool attempted = false;
                bool succeeded = false;
                if (hasPrevious)
                {
                    attempted = true;
                    try
                    {
                        succeeded = native.SetStaticEffect(
                            (int)validatedChannel,
                            previous.Effect,
                            previous.Red,
                            previous.Green,
                            previous.Blue,
                            previous.Speed);
                    }
                    catch (Exception rollbackException)
                    {
                        _diagnostic?.Invoke($"ASRock effect rollback failed: {rollbackException.Message}");
                    }
                }

                throw new RazerASRockException(
                    $"Setting Chroma effect {chromaEffectId} (ASRock {(int)effect}) on {validatedChannel} failed: {exception.Message}",
                    exception,
                    attempted,
                    succeeded);
            }
        }
    }

    /// <summary>
    /// Sends a frame at the middleware's 20 FPS ceiling. Calls arriving before the
    /// next 50 ms slot are skipped and return false, matching rzASRock's frame flag.
    /// </summary>
    public bool ApplyCustomizedFrame(RazerASRockChannel channel, int columns, ReadOnlySpan<byte> frame)
    {
        var validatedChannel = RazerASRockProtocol.ValidateChannel(channel);
        var maxLeds = RazerASRockProtocol.MaxLedCount(validatedChannel);
        if (columns < 1 || columns > maxLeds)
        {
            throw new ArgumentOutOfRangeException(nameof(columns));
        }

        if (frame.IsEmpty || frame.Length % 3 != 0)
        {
            throw new ArgumentException("Frame must contain complete RGB triplets.", nameof(frame));
        }

        var ledCount = frame.Length / 3;
        if (ledCount > maxLeds || columns > ledCount)
        {
            throw new ArgumentException(
                $"Frame has {ledCount} LEDs/columns={columns}; {validatedChannel} supports at most {maxLeds}.",
                nameof(frame));
        }

        lock (_operationGate)
        {
            var native = EnsureReady();
            var now = _timeProvider.GetUtcNow();
            if (now < _nextCustomFrameAllowedAt)
            {
                return false;
            }

            _nextCustomFrameAllowedAt = now + TimeSpan.FromMilliseconds(50);
            var hasPrevious = _lastStatic.TryGetValue(validatedChannel, out var previous);
            try
            {
                if (native.SetCustomizedEffect((int)validatedChannel, columns, frame))
                {
                    // A streaming frame replaces any previously cached static effect.
                    _lastStatic.Remove(validatedChannel);
                    return true;
                }

                throw new InvalidOperationException("RzASRock SetCustomizedEffect returned false.");
            }
            catch (Exception exception)
            {
                bool attempted = false;
                bool succeeded = false;
                if (hasPrevious)
                {
                    attempted = true;
                    try
                    {
                        succeeded = native.SetStaticEffect(
                            (int)validatedChannel,
                            previous.Effect,
                            previous.Red,
                            previous.Green,
                            previous.Blue,
                            previous.Speed);
                    }
                    catch (Exception rollbackException)
                    {
                        _diagnostic?.Invoke($"ASRock frame rollback failed: {rollbackException.Message}");
                    }
                }

                throw new RazerASRockException(
                    $"Sending custom frame to {validatedChannel} failed: {exception.Message}",
                    exception,
                    attempted,
                    succeeded);
            }
        }
    }

    public void ApplyDefaultEffect()
    {
        lock (_operationGate)
        {
            var native = EnsureReady();
            try
            {
                if (!native.SetDefaultEffect())
                {
                    throw new InvalidOperationException("RzASRock SetDefaultEffect returned false.");
                }
            }
            catch (Exception exception)
            {
                throw new RazerASRockException(
                    $"Restoring the default ASRock effect failed: {exception.Message}",
                    exception);
            }

            _lastStatic.Clear();
            _lastBrightness.Clear();
        }
    }

    public void BlackoutAllChannels()
    {
        lock (_operationGate)
        {
            var native = EnsureReady();
            if (!native.SupportsAllChannelBlackout)
            {
                throw new NotSupportedException(
                    "This installed RzASRock.dll does not export SetAllChannelEffectToBlack.");
            }

            try
            {
                if (!native.SetAllChannelEffectToBlack())
                {
                    throw new InvalidOperationException("RzASRock SetAllChannelEffectToBlack returned false.");
                }
            }
            catch (Exception exception)
            {
                throw new RazerASRockException(
                    $"Turning all ASRock channels off failed: {exception.Message}",
                    exception);
            }

            _lastStatic.Clear();
            _lastBrightness.Clear();
        }
    }

    public void Dispose()
    {
        lock (_operationGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CleanupNative();
        }
    }

    private IRazerASRockNative EnsureReady()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var availability = Initialize();
        if (!availability.IsReady)
        {
            throw new RazerASRockException(
                $"ASRock Chroma is unavailable ({availability.Status}): {availability.Message}");
        }

        return _native!;
    }

    private RazerASRockAvailability FailAndDispose(RazerASRockAvailability availability)
    {
        _availability = availability;
        _diagnostic?.Invoke(availability.Message ?? availability.Status.ToString());
        CleanupNative();
        return availability;
    }

    private void CleanupNative()
    {
        var native = _native;
        _native = null;
        if (native is null)
        {
            return;
        }

        if (_deviceInitialized)
        {
            try
            {
                native.DeviceTerminate();
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"RzASRock DeviceTerminate failed: {exception.Message}");
            }

            _deviceInitialized = false;
        }

        if (_nativeInitialized)
        {
            try
            {
                native.Terminate();
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"RzASRock Terminate failed: {exception.Message}");
            }

            _nativeInitialized = false;
        }

        native.Dispose();
        _lastStatic.Clear();
        _lastBrightness.Clear();
        _nextCustomFrameAllowedAt = default;
    }

    private static void ValidatePercent(int value, string parameter, string label)
    {
        if (value is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(parameter, value, $"{label} must be between 0 and 100.");
        }
    }

    private static (string? Product, string? Error) QueryBoardProduct()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Product FROM Win32_BaseBoard");
            foreach (var result in searcher.Get())
            {
                using var item = result as ManagementObject;
                var product = item?["Product"]?.ToString();
                if (!string.IsNullOrWhiteSpace(product))
                {
                    return (product.Trim(), null);
                }
            }

            return (null, "Win32_BaseBoard returned no Product value.");
        }
        catch (Exception exception)
        {
            return (null, $"Reading Win32_BaseBoard failed: {exception.Message}");
        }
    }

    private readonly record struct AppliedStaticEffect(int Effect, int Red, int Green, int Blue, int Speed);
}
