using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly ConcurrentDictionary<string, FrameSession> _frameSessions =
        new(StringComparer.OrdinalIgnoreCase);
    private int _leviathanFrameTransaction;

    private sealed class FrameSession
    {
        internal SemaphoreSlim Gate { get; } = new(1, 1);
        internal IRazerFeatureSession? Session { get; set; }
        internal ushort ProductId { get; set; }
    }

    public async Task SetCustomFrameAsync(
        RazerHidDeviceConnection connection,
        IReadOnlyList<RazerHidColor> frame,
        CancellationToken cancellationToken = default,
        bool prepareEffect = true)
    {
        if (LightingHardwareControlDisabled || HostMappingsPaused ||
            LightingPowerSuspended?.Invoke(connection.InstanceId) == true)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(frame);
        var dimensions = connection.Definition.MatrixDimensions ??
            throw new NotSupportedException("The RazerHid device does not expose matrix dimensions.");
        if (!connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite) ||
            frame.Count != dimensions.Rows * dimensions.Columns)
        {
            throw new NotSupportedException(
                $"RazerHid device 1532:{connection.Definition.ProductId:X4} does not support this matrix frame.");
        }

        RequireReady(connection);
        if (prepareEffect && connection.Definition.ProductId == 0x00A4)
            await EnsureLightingDeviceModeAsync(connection,
                RazerHidStandardProtocol.DriverDeviceMode, cancellationToken).ConfigureAwait(false);
        if (connection.Definition.ProductId == LeviathanV2XProtocol.ProductId)
        {
            if (prepareEffect)
                await SetCustomFrameEffectAsync(connection, cancellationToken).ConfigureAwait(false);
            var region = await GetLeviathanRegionAsync(connection, cancellationToken).ConfigureAwait(false);
            for (var row = 0; row < dimensions.Rows; row++)
            {
                var rgb = new byte[dimensions.Columns * 3];
                var rowOffset = row * dimensions.Columns;
                for (var column = 0; column < dimensions.Columns; column++)
                {
                    var color = frame[rowOffset + column];
                    var rgbOffset = column * 3;
                    rgb[rgbOffset] = color.Red;
                    rgb[rgbOffset + 1] = color.Green;
                    rgb[rgbOffset + 2] = color.Blue;
                }
                await SendLeviathanFrameAsync(
                    connection,
                    LeviathanV2XProtocol.CreateSetCustomFrame(
                        LeviathanV2XProtocol.LightingProfile, region,
                        checked((byte)row), 0, rgb),
                    cancellationToken).ConfigureAwait(false);
            }
            return;
        }
        if (UsesGlitterFrames(connection))
        {
            var glitterReports = new byte[dimensions.Rows][];
            var glitterRow = new RazerHidColor[dimensions.Columns];
            for (var row = 0; row < dimensions.Rows; row++)
            {
                var rowOffset = row * dimensions.Columns;
                for (var column = 0; column < dimensions.Columns; column++)
                {
                    glitterRow[column] = frame[rowOffset + column];
                }
                glitterReports[row] = RazerGlitterLightingProtocol.CreateRow(
                    connection.Definition,
                    checked((byte)row),
                    0,
                    glitterRow);
            }
            try
            {
                if (prepareEffect && RazerHidLightingProtocol.TryCreateCustomEffectRequest(connection) is not null)
                {
                    await SetCustomFrameEffectAsync(connection, cancellationToken).ConfigureAwait(false);
                }
                foreach (var report in glitterReports)
                {
                    await SendGlitterFrameAsync(connection, report, cancellationToken).ConfigureAwait(false);
                }
                return;
            }
            catch (InvalidOperationException exception)
            {
                await RecoverGlitterLightingAsync(connection, exception).ConfigureAwait(false);
                throw;
            }
        }
        // Streaming owners prepare extended effects once; legacy matrices latch after every frame.
        var latchAfterRows = RazerHidLightingProtocol.RequiresCustomFrameLatch(connection.Definition);
        var selector = prepareEffect || latchAfterRows
            ? RazerHidLightingProtocol.TryCreateCustomEffectRequest(connection)?.Report : null;
        var offset = selector is not null && !latchAfterRows ? 1 : 0;
        var reports = new byte[dimensions.Rows + (selector is null ? 0 : 1)][];
        if (selector is not null) reports[latchAfterRows ? dimensions.Rows : 0] = selector;
        var rowBuffer = new RazerHidColor[dimensions.Columns];
        for (var row = 0; row < dimensions.Rows; row++)
        {
            var rowOffset = row * dimensions.Columns;
            for (var column = 0; column < dimensions.Columns; column++)
            {
                rowBuffer[column] = frame[rowOffset + column];
            }
            reports[row + offset] = RazerHidLightingProtocol.SetCustomRow(
                connection.Definition,
                checked((byte)row),
                0,
                rowBuffer).Report;
        }

        var sessionState = _frameSessions.GetOrAdd(
            connection.DevicePath!, static _ => new FrameSession());
        await sessionState.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (HostMappingsPaused)
            {
                await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
                return;
            }
            var session = sessionState.Session;
            if (session is null || sessionState.ProductId != connection.Definition.ProductId)
            {
                await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
                session = await _transport
                    .OpenSessionForProductAsync(
                        connection.DevicePath!, connection.Definition.ProductId, cancellationToken)
                    .ConfigureAwait(false);
                sessionState.Session = session;
                sessionState.ProductId = connection.Definition.ProductId;
            }
            // A matrix frame is six row reports. Over a wireless dongle, reading every
            // acknowledgement is the difference between the 25 fps cadence and ~10 fps.
            // The final query also drains any replies the device kept.
            await session.SendBatchFastAsync(reports, connection.Definition.DeviceWait, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
            if (selector is not null && !latchAfterRows)
            {
                await SetCustomFrameEffectAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            for (var row = 0; row < dimensions.Rows; row++)
            {
                var rowOffset = row * dimensions.Columns;
                for (var column = 0; column < dimensions.Columns; column++)
                {
                    rowBuffer[column] = frame[rowOffset + column];
                }
                await SetCustomRowAsync(
                    connection,
                    checked((byte)row),
                    0,
                    rowBuffer,
                    cancellationToken).ConfigureAwait(false);
                if (row + 1 < dimensions.Rows && RazerHidLightingProtocol.IsKeyboardMatrix(connection.Definition))
                    await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken).ConfigureAwait(false);
            }
            if (selector is not null && latchAfterRows)
                await SetCustomFrameEffectAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (RazerDeviceTimeoutException exception) when (!exception.IsRetryableBusy)
        {
            await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
            if (await IsWirelessLinkDownAsync(connection, cancellationToken).ConfigureAwait(false))
            {
                throw new RazerDeviceTimeoutException(WirelessLinkDownMessage, wirelessLinkDown: true);
            }

            throw;
        }
        catch (RazerDeviceTimeoutException)
        {
            await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
            throw;
        }
        catch (InvalidOperationException)
        {
            // A disposed handle or a mismatched reply makes this session unusable;
            // the next frame reopens it instead of failing forever.
            await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
            throw;
        }
        catch (OperationCanceledException)
        {
            await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
            throw;
        }
        catch (Exception exception) when (
            exception is Win32Exception or IOException or COMException)
        {
            await DropFrameSessionAsync(sessionState).ConfigureAwait(false);
            _endpointCache.TryRemove(connection.InstanceId, out _);
            throw;
        }
        finally
        {
            sessionState.Gate.Release();
        }
    }

    internal async Task<bool> PauseFrameSessionsAsync(CancellationToken cancellationToken = default)
    {
        var succeeded = true;
        foreach (var pair in _frameSessions.ToArray())
        {
            if (!_frameSessions.TryRemove(pair.Key, out var state)) continue;
            await state.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var session = state.Session;
                state.Session = null;
                if (session is null) continue;
                try
                {
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is IOException or Win32Exception or COMException or ObjectDisposedException)
                {
                    succeeded = false;
                    WriteDiagnostic(state.ProductId,
                        $"lighting frame suspend cleanup failed: {exception.Message}");
                }
            }
            finally { state.Gate.Release(); }
        }
        return succeeded;
    }

    private async Task SendGlitterFrameAsync(
        RazerHidDeviceConnection connection,
        ReadOnlyMemory<byte> frame,
        CancellationToken cancellationToken)
    {
        var paths = connection.FrameDevicePaths;

        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Exception? lastError = null;
        var preferred = connection.FrameDevicePath;

        async Task<bool> TryPathAsync(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !attempted.Add(path))
            {
                return false;
            }
            try
            {
                await _frameSender(path, frame, cancellationToken).ConfigureAwait(false);
                connection.FrameDevicePath = path;
                return true;
            }
            catch (Exception exception) when (
                exception is Win32Exception or IOException or COMException or TimeoutException ||
                exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                lastError = exception;
                return false;
            }
        }

        if (preferred is not null && await TryPathAsync(preferred).ConfigureAwait(false))
        {
            return;
        }
        foreach (var path in paths)
        {
            if (await TryPathAsync(path).ConfigureAwait(false))
            {
                return;
            }
        }
        var attemptedPaths = attempted.Select(RazerFeatureTransport.DescribeDevicePath);
        throw new InvalidOperationException(
            $"Could not send the Glitter lighting frame to 1532:{connection.Definition.ProductId:X4}; " +
            $"tried {attempted.Count} USB interface 1 HID collection(s) [{string.Join(",", attemptedPaths)}]" +
            (lastError is null ? "." : $": {lastError.Message}"),
            lastError);
    }

    private static bool UsesGlitterFrames(RazerHidDeviceConnection connection) =>
        RazerGlitterLightingProtocol.IsGlitterDevice(connection.Definition.ProductId);

    private async Task RecoverGlitterLightingAsync(
        RazerHidDeviceConnection connection,
        InvalidOperationException exception)
    {
        WriteDiagnostic(connection.Definition.ProductId,
            $"Glitter lighting frame failed; restoring fallback effect: {exception.Message}");
        try
        {
            if (!await RazerHidLightingBaseline.ApplyExitEffectAsync(
                    this, connection, CancellationToken.None).ConfigureAwait(false))
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    "Glitter fallback effect is unavailable.");
            }
        }
        catch (Exception recoveryException)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"Glitter fallback effect restore failed: {recoveryException.Message}");
        }
    }

    private static async Task DropFrameSessionAsync(FrameSession state)
    {
        var session = state.Session;
        state.Session = null;
        if (session is null) return;
        try
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or Win32Exception or COMException or ObjectDisposedException)
        {
            // A timed-out native call can make the handle unusable; reopening is the recovery.
        }
    }

    /// <summary>
    /// NoaT3 frame rows are write-only: the middleware sends them with
    /// checkUSBTransferIn=false and never reads a feature reply back.
    /// </summary>
    private async Task SendLeviathanFrameAsync(
        RazerHidDeviceConnection connection,
        byte[] request,
        CancellationToken cancellationToken)
    {
        RequireReady(connection);
        var path = connection.DevicePath ??
            throw new NotSupportedException("The Leviathan feature collection path is unavailable.");
        request[0] = LeviathanV2XProtocol.ReportId;
        request[2] = RazerFeatureTransport.NextLeviathanTransactionId(ref _leviathanFrameTransaction);
        await _frameSender(path, request, cancellationToken).ConfigureAwait(false);
    }
}
