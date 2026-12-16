namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Local-network control for the seven Razer IoT products implemented by
/// rzDeviceIoT. Discovery and transport go through the installed IoTNative.dll;
/// no Razer account or cloud endpoint is required after the device is on the LAN.
/// </summary>
public sealed class RazerIotService : IDisposable
{
    private const int DefaultScanMilliseconds = 8000;
    private const int ConnectTimeoutMilliseconds = 10000;
    private static readonly TimeSpan DefaultCommandTimeout = TimeSpan.FromSeconds(10);

    private readonly IRazerIotNative _native;
    private readonly Action<string>? _diagnostic;
    private readonly TimeSpan _commandTimeout;
    private readonly int _connectTimeoutMilliseconds;
    private readonly TimeSpan _connectResponseTimeout;
    private readonly SemaphoreSlim _scanGate = new(1, 1);
    private readonly Dictionary<string, SemaphoreSlim> _hostGates = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _initializeGate = new();
    private readonly object _eventGate = new();
    private readonly Dictionary<string, TaskCompletionSource<RazerIotNativeEvent>> _pendingCommands =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TaskCompletionSource<RazerIotNativeEvent>> _pendingConnects =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, RazerIotDevice> _knownDevices = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _connectedHosts = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, RazerIotDevice>? _scanAccumulator;
    private RazerIotAvailability _availability = RazerIotAvailability.NotInitialized;
    private bool _initializeAttempted;
    private bool _disposed;

    public RazerIotService(
        IRazerIotNative? native = null,
        Action<string>? diagnostic = null,
        TimeSpan? commandTimeout = null,
        TimeSpan? connectTimeout = null)
    {
        _diagnostic = diagnostic;
        _native = native ?? RazerIotNative.Load(diagnostic);
        _commandTimeout = commandTimeout ?? DefaultCommandTimeout;
        if (_commandTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(commandTimeout));
        }

        var resolvedConnectTimeout = connectTimeout ?? TimeSpan.FromMilliseconds(ConnectTimeoutMilliseconds);
        if (resolvedConnectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(connectTimeout));
        }

        _connectTimeoutMilliseconds = Math.Max(1, checked((int)Math.Ceiling(resolvedConnectTimeout.TotalMilliseconds)));
        _connectResponseTimeout = resolvedConnectTimeout +
                                  (resolvedConnectTimeout < TimeSpan.FromSeconds(1)
                                      ? TimeSpan.FromMilliseconds(50)
                                      : TimeSpan.FromSeconds(1));
        _native.RawEvent += OnRawEvent;
    }

    public RazerIotAvailability Availability
    {
        get
        {
            lock (_initializeGate)
            {
                return _availability;
            }
        }
    }

    public RazerIotAvailability Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_initializeGate)
        {
            if (_initializeAttempted)
            {
                return _availability;
            }

            _initializeAttempted = true;
            if (!_native.IsLoaded)
            {
                _availability = new RazerIotAvailability(
                    RazerIotReadiness.NativeMissing,
                    _native.LoadFailure ?? "IoTNative.dll was not found.",
                    _native.DllPath);
                return _availability;
            }

            RazerIotNativeInitResult result;
            try
            {
                result = _native.Initialize();
            }
            catch (Exception exception)
            {
                result = new RazerIotNativeInitResult(
                    false,
                    -1,
                    $"IoTNative Init threw {exception.GetType().Name}: {exception.Message}");
            }

            if (!result.Success)
            {
                var callbackFailure = result.Message?.Contains("NodeFFI", StringComparison.OrdinalIgnoreCase) == true ||
                                      result.Message?.Contains("callback", StringComparison.OrdinalIgnoreCase) == true;
                _availability = new RazerIotAvailability(
                    callbackFailure ? RazerIotReadiness.CallbackRegistrationFailed : RazerIotReadiness.InitializationFailed,
                    result.Message ?? $"IoTNative Init returned {result.NativeCode}.",
                    _native.DllPath,
                    _native.DllVersion);
                _diagnostic?.Invoke(_availability.Message!);
                return _availability;
            }

            _availability = new RazerIotAvailability(
                RazerIotReadiness.Ready,
                null,
                _native.DllPath,
                _native.DllVersion);
            return _availability;
        }
    }

    public async Task<IReadOnlyList<RazerIotDevice>> DiscoverAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        EnsureReady();
        var scanTimeout = timeout ?? TimeSpan.FromMilliseconds(DefaultScanMilliseconds);
        if (scanTimeout <= TimeSpan.Zero || scanTimeout > TimeSpan.FromMinutes(1))
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Discovery timeout must be within (0, 60s].");
        }

        await _scanGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var accumulator = new Dictionary<string, RazerIotDevice>(StringComparer.OrdinalIgnoreCase);
        var started = false;
        try
        {
            lock (_eventGate)
            {
                _scanAccumulator = accumulator;
            }

            int durationMs = Math.Max(1, checked((int)Math.Ceiling(scanTimeout.TotalMilliseconds)));
            try
            {
                started = _native.StartMdnsScan(durationMs);
            }
            catch (Exception exception)
            {
                throw new RazerIotException(
                    $"Starting mDNS discovery threw {exception.GetType().Name}: {exception.Message}",
                    RazerIotFailureKind.TransportRejected,
                    exception);
            }

            if (!started)
            {
                throw new RazerIotException(
                    "IoTNative rejected the mDNS scan request.",
                    RazerIotFailureKind.TransportRejected);
            }

            await Task.Delay(scanTimeout, cancellationToken).ConfigureAwait(false);
            lock (_eventGate)
            {
                return accumulator.Values
                    .OrderBy(device => device.MacAddress ?? device.Host, StringComparer.OrdinalIgnoreCase)
                    .ToArray();
            }
        }
        finally
        {
            lock (_eventGate)
            {
                if (ReferenceEquals(_scanAccumulator, accumulator))
                {
                    _scanAccumulator = null;
                }
            }

            if (started)
            {
                try
                {
                    if (!_native.StopMdnsScan())
                    {
                        _diagnostic?.Invoke("IoTNative StopMdnsDeviceScan returned false.");
                    }
                }
                catch (Exception exception)
                {
                    _diagnostic?.Invoke($"IoTNative StopMdnsDeviceScan threw: {exception.Message}");
                }
            }

            _scanGate.Release();
        }
    }

    public async Task ConnectAsync(RazerIotDevice device, CancellationToken cancellationToken = default)
    {
        var host = ValidateKnownDevice(device);
        await WithHostGateAsync(
            host,
            async () =>
            {
                EnsureReady();
                await EnsureConnectedLockedAsync(host, cancellationToken).ConfigureAwait(false);
                return 0;
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> DisconnectAsync(RazerIotDevice device, CancellationToken cancellationToken = default)
    {
        var host = ValidateKnownDevice(device);
        return await WithHostGateAsync(
            host,
            () =>
            {
                EnsureReady();
                int result;
                try
                {
                    result = _native.DisconnectNetDevice(host);
                }
                catch (Exception exception)
                {
                    throw new RazerIotException(
                        $"Disconnecting {host} failed: {exception.Message}",
                        RazerIotFailureKind.TransportRejected,
                        exception);
                }

                lock (_eventGate)
                {
                    _connectedHosts.Remove(host);
                }

                if (result == int.MinValue)
                {
                    throw new RazerIotException(
                        "IoTNative was not initialized for disconnect.",
                        RazerIotFailureKind.NativeUnavailable);
                }

                _diagnostic?.Invoke($"IoTNative IOT_DisconnectNetDevice({host}) returned {result}.");
                return Task.FromResult(result);
            },
            cancellationToken).ConfigureAwait(false);
    }

    public Task<RazerIotRegionInfo> GetRegionInfoAsync(
        RazerIotDevice device,
        CancellationToken cancellationToken = default) =>
        ExecuteCommandAsync(
            device,
            async host =>
            {
                var data = await SendFw25LockedAsync(
                    host,
                    RazerIotProtocol.GetChromaRegionIds,
                    RazerIotProtocol.BuildRegionInfoRequest(),
                    isUdp: false,
                    cancellationToken).ConfigureAwait(false);
                return RazerIotProtocol.ParseRegionInfo(data);
            },
            cancellationToken);

    public Task<RazerIotEffectIdInfo> GetEffectIdsAsync(
        RazerIotDevice device,
        CancellationToken cancellationToken = default) =>
        ExecuteCommandAsync(
            device,
            async host =>
            {
                var data = await SendFw25LockedAsync(
                    host,
                    RazerIotProtocol.GetChromaEffectIds,
                    RazerIotProtocol.BuildEffectIdsRequest(),
                    isUdp: false,
                    cancellationToken).ConfigureAwait(false);
                return RazerIotProtocol.ParseEffectIds(data);
            },
            cancellationToken);

    public Task<RazerIotBrightnessState> GetBrightnessAsync(
        RazerIotDevice device,
        byte profileId,
        byte regionId,
        CancellationToken cancellationToken = default) =>
        ExecuteCommandAsync(
            device,
            host => GetBrightnessLockedAsync(host, device.ProductId, profileId, regionId, cancellationToken),
            cancellationToken);

    public Task SetBrightnessAsync(
        RazerIotDevice device,
        byte profileId,
        byte regionId,
        int brightnessPercent,
        CancellationToken cancellationToken = default)
    {
        if (brightnessPercent is < 0 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(brightnessPercent), "Brightness must be between 0 and 100.");
        }

        var targetRaw = checked((byte)RazerIotProtocol.PercentToRaw(brightnessPercent));
        return ExecuteCommandAsync(
            device,
            async host =>
            {
                var before = await GetBrightnessLockedAsync(
                    host,
                    device.ProductId,
                    profileId,
                    regionId,
                    cancellationToken).ConfigureAwait(false);
                try
                {
                    var payload = RazerIotProtocol.BuildSetBrightnessRequest(profileId, regionId, brightnessPercent);
                    var ackData = await SendFw25LockedAsync(
                        host,
                        RazerIotProtocol.SetChromaBrightness,
                        payload,
                        isUdp: false,
                        cancellationToken).ConfigureAwait(false);
                    var ack = RazerIotProtocol.ParseBrightnessResponse(
                        device.ProductId,
                        profileId,
                        regionId,
                        ackData);
                    if (ack.RawBrightness != targetRaw)
                    {
                        throw new RazerIotException(
                            $"SetChromaBrightness acknowledged raw brightness {ack.RawBrightness}, expected {targetRaw}.",
                            RazerIotFailureKind.VerificationFailed);
                    }

                    var after = await GetBrightnessLockedAsync(
                        host,
                        device.ProductId,
                        profileId,
                        regionId,
                        cancellationToken).ConfigureAwait(false);
                    if (after.RawBrightness != targetRaw)
                    {
                        throw new RazerIotException(
                            $"Brightness readback was {after.RawBrightness}, expected {targetRaw}.",
                            RazerIotFailureKind.VerificationFailed);
                    }

                    return 0;
                }
                catch (RazerIotException exception)
                {
                    var rollback = await TryRestoreBrightnessLockedAsync(
                        host,
                        profileId,
                        regionId,
                        before.RawBrightness,
                        CancellationToken.None).ConfigureAwait(false);
                    throw exception.WithRollback(attempted: true, rollback);
                }
                catch (OperationCanceledException)
                {
                    await TryRestoreBrightnessLockedAsync(
                        host,
                        profileId,
                        regionId,
                        before.RawBrightness,
                        CancellationToken.None).ConfigureAwait(false);
                    throw;
                }
            },
            cancellationToken);
    }

    public Task<RazerIotEffectState> GetEffectAsync(
        RazerIotDevice device,
        CancellationToken cancellationToken = default) =>
        ExecuteCommandAsync(
            device,
            host => GetEffectLockedAsync(host, device.ProductId, cancellationToken),
            cancellationToken);

    public Task SetEffectAsync(
        RazerIotDevice device,
        RazerIotEffectRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Validate before taking a snapshot so invalid caller input cannot touch hardware.
        var payload = RazerIotProtocol.BuildEffectPayload(request);
        return ExecuteCommandAsync(
            device,
            async host =>
            {
                var before = await GetEffectLockedAsync(host, device.ProductId, cancellationToken).ConfigureAwait(false);
                try
                {
                    var ackData = await SendFw25LockedAsync(
                        host,
                        RazerIotProtocol.SetChromaEffect,
                        payload,
                        isUdp: false,
                        cancellationToken).ConfigureAwait(false);
                    var ack = RazerIotProtocol.ParseEffectResponse(
                        device.ProductId,
                        ackData,
                        request.ProfileId,
                        request.RegionId);
                    EnsureEffectMatches(ack, request.ProfileId, request.RegionId, request.EffectId,
                        request.Flags, request.Rate, request.Colors, "acknowledgement");

                    var after = await GetEffectLockedAsync(host, device.ProductId, cancellationToken).ConfigureAwait(false);
                    EnsureEffectMatches(after, request.ProfileId, request.RegionId, request.EffectId,
                        request.Flags, request.Rate, request.Colors, "readback");
                    return 0;
                }
                catch (RazerIotException exception)
                {
                    if (before.Colors.Count > RazerIotProtocol.MaxChromaEffectColorBytes ||
                        before.Colors.Count % 3 != 0)
                    {
                        throw exception.WithRollback(attempted: false, succeeded: false);
                    }

                    var rollback = await TryRestoreEffectLockedAsync(host, before, CancellationToken.None)
                        .ConfigureAwait(false);
                    throw exception.WithRollback(attempted: true, rollback);
                }
                catch (OperationCanceledException)
                {
                    if (before.Colors.Count <= RazerIotProtocol.MaxChromaEffectColorBytes &&
                        before.Colors.Count % 3 == 0)
                    {
                        await TryRestoreEffectLockedAsync(host, before, CancellationToken.None)
                            .ConfigureAwait(false);
                    }

                    throw;
                }
            },
            cancellationToken);
    }

    public Task SendFrameAsync(
        RazerIotDevice device,
        RazerIotFrame frame,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(frame);
        var product = ValidateDeviceProduct(device);
        byte[] payload;
        string command;
        if (product.UsesLegacyFrameCommand)
        {
            payload = RazerIotProtocol.BuildLegacyFramePayload(product, frame);
            command = RazerIotProtocol.SetChromaFrame;
        }
        else
        {
            payload = RazerIotProtocol.BuildFrameV2Payload(product, frame);
            command = RazerIotProtocol.SetChromaFrameV2;
        }

        return ExecuteCommandAsync(
            device,
            async host =>
            {
                await SendFw25LockedAsync(host, command, payload, isUdp: true, cancellationToken)
                    .ConfigureAwait(false);
                return 0;
            },
            cancellationToken);
    }

    public Task<string> GetFirmwareVersionAsync(
        RazerIotDevice device,
        CancellationToken cancellationToken = default) =>
        ExecuteCommandAsync(
            device,
            async host =>
            {
                var data = await SendFw25LockedAsync(
                    host,
                    RazerIotProtocol.GetFirmwareVersion,
                    ReadOnlyMemory<byte>.Empty,
                    isUdp: false,
                    cancellationToken).ConfigureAwait(false);
                return RazerIotProtocol.ParseFirmwareVersion(data);
            },
            cancellationToken);

    public Task<string> GetSerialNumberAsync(
        RazerIotDevice device,
        CancellationToken cancellationToken = default) =>
        ExecuteCommandAsync(
            device,
            async host =>
            {
                var data = await SendFw25LockedAsync(
                    host,
                    RazerIotProtocol.GetSerialNumber,
                    ReadOnlyMemory<byte>.Empty,
                    isUdp: false,
                    cancellationToken).ConfigureAwait(false);
                return RazerIotProtocol.ParseSerialNumber(data);
            },
            cancellationToken);

    public void Dispose()
    {
        List<string> hosts;
        bool ready;
        lock (_eventGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            hosts = _connectedHosts.ToList();
        }

        lock (_eventGate)
        {
            var exception = new ObjectDisposedException(nameof(RazerIotService));
            foreach (var waiter in _pendingCommands.Values)
            {
                waiter.TrySetException(exception);
            }

            foreach (var waiter in _pendingConnects.Values)
            {
                waiter.TrySetException(exception);
            }

            _pendingCommands.Clear();
            _pendingConnects.Clear();
            _connectedHosts.Clear();
            ready = _availability.IsReady;
        }

        _native.RawEvent -= OnRawEvent;
        if (ready)
        {
            try
            {
                _native.StopMdnsScan();
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"IoTNative StopMdnsDeviceScan during dispose threw: {exception.Message}");
            }

            foreach (var host in hosts)
            {
                try
                {
                    _native.DisconnectNetDevice(host);
                }
                catch (Exception exception)
                {
                    _diagnostic?.Invoke($"IoTNative disconnect {host} during dispose threw: {exception.Message}");
                }
            }
        }

        _native.Dispose();
    }

    private void EnsureReady()
    {
        var availability = Initialize();
        if (!availability.IsReady)
        {
            throw new RazerIotException(
                $"{availability.Readiness}: {availability.Message ?? "IoT native transport is unavailable."}",
                RazerIotFailureKind.NativeUnavailable);
        }
    }

    private string ValidateKnownDevice(RazerIotDevice device)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(device);
        ValidateDeviceProduct(device);
        var host = RazerIotEventParser.NormalizeHost(device.Host) ??
                   throw new RazerIotException("Device host is invalid.", RazerIotFailureKind.InvalidArgument);
        var key = string.IsNullOrWhiteSpace(device.MacAddress) ? host : device.MacAddress;
        lock (_eventGate)
        {
            if (!_knownDevices.TryGetValue(key, out var known) ||
                known.ProductId != device.ProductId ||
                known.VendorId != device.VendorId ||
                !string.Equals(known.Host, host, StringComparison.OrdinalIgnoreCase))
            {
                throw new RazerIotException(
                    "Only devices discovered by this service session can be controlled.",
                    RazerIotFailureKind.InvalidArgument);
            }
        }

        return host;
    }

    private static RazerIotProduct ValidateDeviceProduct(RazerIotDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (device.VendorId != RazerIotCatalog.RazerVendorId ||
            device.Product is null ||
            !RazerIotCatalog.TryGet(device.ProductId, out var product) ||
            device.Product.ProductId != product.ProductId)
        {
            throw new RazerIotException(
                $"Device 0x{device.VendorId:X4}:0x{device.ProductId:X4} is not admitted.",
                RazerIotFailureKind.InvalidArgument);
        }

        return product;
    }

    private async Task<T> ExecuteCommandAsync<T>(
        RazerIotDevice device,
        Func<string, Task<T>> action,
        CancellationToken cancellationToken)
    {
        var host = ValidateKnownDevice(device);
        return await WithHostGateAsync(
            host,
            async () =>
            {
                EnsureReady();
                await EnsureConnectedLockedAsync(host, cancellationToken).ConfigureAwait(false);
                return await action(host).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<T> WithHostGateAsync<T>(
        string host,
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        SemaphoreSlim gate;
        lock (_eventGate)
        {
            if (!_hostGates.TryGetValue(host, out gate!))
            {
                gate = new SemaphoreSlim(1, 1);
                _hostGates[host] = gate;
            }
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return await action().ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task EnsureConnectedLockedAsync(string host, CancellationToken cancellationToken)
    {
        bool isConnected;
        try
        {
            isConnected = _native.IsNetDeviceConnected(host);
        }
        catch (Exception exception)
        {
            throw new RazerIotException(
                $"Checking connection to {host} failed: {exception.Message}",
                RazerIotFailureKind.TransportRejected,
                exception);
        }

        if (isConnected)
        {
            lock (_eventGate)
            {
                _connectedHosts.Add(host);
            }

            return;
        }

        var waiter = NewWaiter();
        lock (_eventGate)
        {
            if (!_pendingConnects.TryAdd(host, waiter))
            {
                throw new RazerIotException(
                    $"A connection attempt to {host} is already pending.",
                    RazerIotFailureKind.TransportRejected);
            }
        }

        try
        {
            int nativeResult;
            try
            {
                nativeResult = _native.ConnectNetDevice(host, _connectTimeoutMilliseconds);
            }
            catch (Exception exception)
            {
                throw new RazerIotException(
                    $"Connecting to {host} threw: {exception.Message}",
                    RazerIotFailureKind.ConnectionFailed,
                    exception);
            }

            _diagnostic?.Invoke($"IoTNative IOT_ConnectNetDevice({host}, {_connectTimeoutMilliseconds}) returned {nativeResult}.");
            if (nativeResult == int.MinValue)
            {
                throw new RazerIotException(
                    "IoTNative was not initialized for connect.",
                    RazerIotFailureKind.NativeUnavailable);
            }

            var response = await WaitForEventAsync(
                waiter,
                _connectResponseTimeout,
                cancellationToken,
                $"connect {host}").ConfigureAwait(false);
            if (response.StatusCode != 0)
            {
                throw new RazerIotException(
                    $"Connection to {host} failed ({(response.StatusName ?? response.StatusCode.ToString())}).",
                    RazerIotFailureKind.ConnectionFailed,
                    nativeStatus: response.StatusCode);
            }

            lock (_eventGate)
            {
                _connectedHosts.Add(host);
            }
        }
        catch (Exception exception) when (
            exception is TimeoutException or OperationCanceledException ||
            exception is RazerIotException { Kind: RazerIotFailureKind.Timeout })
        {
            _diagnostic?.Invoke($"Connection to {host} ended without success ({exception.GetType().Name}); disconnecting best effort.");
            try
            {
                _native.DisconnectNetDevice(host);
            }
            catch
            {
            }

            throw;
        }
        finally
        {
            lock (_eventGate)
            {
                if (_pendingConnects.TryGetValue(host, out var current) && ReferenceEquals(current, waiter))
                {
                    _pendingConnects.Remove(host);
                }
            }
        }
    }

    private async Task<byte[]> SendFw25LockedAsync(
        string host,
        string commandName,
        ReadOnlyMemory<byte> payload,
        bool isUdp,
        CancellationToken cancellationToken)
    {
        var payloadJson = RazerIotProtocol.SerializePayload(payload.Span);
        TaskCompletionSource<RazerIotNativeEvent>? waiter = null;
        var key = PendingKey(host, commandName);
        if (!isUdp)
        {
            waiter = NewWaiter();
            lock (_eventGate)
            {
                if (!_pendingCommands.TryAdd(key, waiter))
                {
                    throw new RazerIotException(
                        $"A {commandName} request for {host} is already pending.",
                        RazerIotFailureKind.TransportRejected);
                }
            }
        }

        try
        {
            int nativeResult;
            try
            {
                // The native API takes the decoded byte count, not the JSON string length.
                nativeResult = _native.RunCmdFw25(host, commandName, payloadJson, payload.Length, isUdp);
            }
            catch (Exception exception)
            {
                throw new RazerIotException(
                    $"Sending {commandName} to {host} threw: {exception.Message}",
                    RazerIotFailureKind.TransportRejected,
                    exception);
            }

            if (nativeResult <= 0)
            {
                throw new RazerIotException(
                    $"IoTNative rejected {commandName} for {host} (result {nativeResult}).",
                    RazerIotFailureKind.TransportRejected,
                    nativeStatus: nativeResult);
            }

            if (isUdp)
            {
                return [];
            }

            RazerIotNativeEvent response;
            try
            {
                response = await WaitForEventAsync(
                    waiter!,
                    _commandTimeout,
                    cancellationToken,
                    $"{commandName} on {host}").ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException ||
                exception is RazerIotException { Kind: RazerIotFailureKind.Timeout })
            {
                // NodeFFI responses carry only Host + CommandName, not a request id.
                // A fresh link prevents a late reply from the abandoned request from
                // being delivered to the next command under the same name.
                ResetConnectionAfterAbandonedCommand(host);
                throw;
            }
            if (!RazerIotEventParser.IsSuccessfulCommand(response))
            {
                var status = response.StatusName ?? (response.StatusCode?.ToString() ?? "unknown status");
                throw new RazerIotException(
                    $"{commandName} failed on {host}: {status}.",
                    RazerIotFailureKind.CommandFailed,
                    nativeStatus: response.StatusCode);
            }

            try
            {
                return RazerIotEventParser.ParseCommandData(response.CommandDataJson);
            }
            catch (Exception exception) when (exception is FormatException or System.Text.Json.JsonException)
            {
                throw new RazerIotException(
                    $"{commandName} returned malformed CommandData: {exception.Message}",
                    RazerIotFailureKind.MalformedResponse,
                    exception,
                    response.StatusCode);
            }
        }
        finally
        {
            if (waiter is not null)
            {
                lock (_eventGate)
                {
                    if (_pendingCommands.TryGetValue(key, out var current) && ReferenceEquals(current, waiter))
                    {
                        _pendingCommands.Remove(key);
                    }
                }
            }
        }
    }

    private async Task<RazerIotBrightnessState> GetBrightnessLockedAsync(
        string host,
        ushort productId,
        byte profileId,
        byte regionId,
        CancellationToken cancellationToken)
    {
        var data = await SendFw25LockedAsync(
            host,
            RazerIotProtocol.GetChromaBrightness,
            RazerIotProtocol.BuildGetBrightnessRequest(profileId, regionId),
            isUdp: false,
            cancellationToken).ConfigureAwait(false);
        return RazerIotProtocol.ParseBrightnessResponse(productId, profileId, regionId, data);
    }

    private async Task<bool> TryRestoreBrightnessLockedAsync(
        string host,
        byte profileId,
        byte regionId,
        byte rawBrightness,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureConnectedLockedAsync(host, cancellationToken).ConfigureAwait(false);
            await SendFw25LockedAsync(
                host,
                RazerIotProtocol.SetChromaBrightness,
                new byte[] { profileId, regionId, rawBrightness },
                isUdp: false,
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Brightness rollback on {host} failed: {exception.Message}");
            return false;
        }
    }

    private async Task<RazerIotEffectState> GetEffectLockedAsync(
        string host,
        ushort productId,
        CancellationToken cancellationToken)
    {
        var data = await SendFw25LockedAsync(
            host,
            RazerIotProtocol.GetChromaEffect,
            RazerIotProtocol.BuildGetEffectRequest(),
            isUdp: false,
            cancellationToken).ConfigureAwait(false);
        return RazerIotProtocol.ParseEffectResponse(productId, data);
    }

    private async Task<bool> TryRestoreEffectLockedAsync(
        string host,
        RazerIotEffectState before,
        CancellationToken cancellationToken)
    {
        try
        {
            await EnsureConnectedLockedAsync(host, cancellationToken).ConfigureAwait(false);
            var request = new RazerIotEffectRequest(
                before.ProfileId,
                before.RegionId,
                before.EffectId,
                before.Flags,
                before.Rate,
                before.Colors);
            await SendFw25LockedAsync(
                host,
                RazerIotProtocol.SetChromaEffect,
                RazerIotProtocol.BuildEffectPayload(request),
                isUdp: false,
                cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Effect rollback on {host} failed: {exception.Message}");
            return false;
        }
    }

    private static void EnsureEffectMatches(
        RazerIotEffectState state,
        byte profileId,
        byte regionId,
        byte effectId,
        byte flags,
        byte rate,
        IReadOnlyList<byte> colors,
        string stage)
    {
        if (state.ProfileId != profileId ||
            state.RegionId != regionId ||
            state.EffectId != effectId ||
            state.Flags != flags ||
            state.Rate != rate ||
            !state.Colors.SequenceEqual(colors))
        {
            throw new RazerIotException(
                $"Chroma effect {stage} did not match the requested effect, flags, rate and colors.",
                RazerIotFailureKind.VerificationFailed);
        }
    }

    private async Task<RazerIotNativeEvent> WaitForEventAsync(
        TaskCompletionSource<RazerIotNativeEvent> waiter,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        string operation)
    {
        try
        {
            return await waiter.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new RazerIotException(
                $"Timed out waiting for {operation} after {timeout.TotalSeconds:0.#}s.",
                RazerIotFailureKind.Timeout,
                exception);
        }
    }

    private void OnRawEvent(string json)
    {
        RazerIotNativeEvent callback;
        try
        {
            callback = RazerIotEventParser.Parse(json);
        }
        catch (Exception exception) when (exception is FormatException or System.Text.Json.JsonException)
        {
            _diagnostic?.Invoke($"Ignoring malformed IoT callback: {exception.Message}");
            return;
        }

        if (callback.EventKind == RazerIotNativeEventKind.Mdns)
        {
            if (!RazerIotEventParser.TryParseDiscoveredDevice(callback, out var device, out var rejection))
            {
                if (callback.StatusCode == 12)
                {
                    _diagnostic?.Invoke($"Ignoring mDNS device: {rejection}");
                }

                return;
            }

            var key = device.IdentityKey;
            lock (_eventGate)
            {
                _knownDevices[key] = device;
                if (_scanAccumulator is not null)
                {
                    _scanAccumulator[key] = device;
                }
            }

            return;
        }

        var host = RazerIotEventParser.NormalizeHost(callback.Host);
        if (host is null)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(callback.CommandName))
        {
            // The middleware's _eventNetV25Parser ignores these callbacks; they are
            // delivery notifications, not the command's terminal response.
            if (string.Equals(callback.CommandName, "KeepAlive", StringComparison.Ordinal) ||
                string.Equals(callback.StatusName, "NET_SEND_COMPLETE", StringComparison.Ordinal) ||
                (callback.CommandType == 0 && callback.StatusCode == 4))
            {
                return;
            }

            var key = PendingKey(host, callback.CommandName!);
            TaskCompletionSource<RazerIotNativeEvent>? waiter;
            lock (_eventGate)
            {
                _pendingCommands.TryGetValue(key, out waiter);
            }

            waiter?.TrySetResult(callback);
            return;
        }

        if (callback.StatusCode is 0 or 1)
        {
            TaskCompletionSource<RazerIotNativeEvent>? waiter;
            lock (_eventGate)
            {
                _pendingConnects.TryGetValue(host, out waiter);
            }

            waiter?.TrySetResult(callback);
            return;
        }

        if (callback.StatusCode == 14)
        {
            lock (_eventGate)
            {
                _connectedHosts.Remove(host);
            }
        }
    }

    private static TaskCompletionSource<RazerIotNativeEvent> NewWaiter() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private static string PendingKey(string host, string commandName) =>
        string.Concat(host, "\n", commandName);

    private void ResetConnectionAfterAbandonedCommand(string host)
    {
        lock (_eventGate)
        {
            _connectedHosts.Remove(host);
        }

        try
        {
            _diagnostic?.Invoke($"Resetting IoT connection to {host} after an abandoned command.");
            _native.DisconnectNetDevice(host);
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"IoT connection reset for {host} threw: {exception.Message}");
        }
    }
}
