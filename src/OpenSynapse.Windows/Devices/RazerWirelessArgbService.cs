using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed record RazerWirelessArgbConnection(
    string DevicePath,
    ushort ProductId,
    string? ControlPath = null)
{
    internal string FeaturePath => string.IsNullOrWhiteSpace(ControlPath) ? DevicePath : ControlPath;
}

internal sealed record RazerWirelessArgbLayout(
    IReadOnlyList<int> LedCounts,
    IReadOnlyDictionary<int, IReadOnlyList<RazerHidColor>> Frames);

/// <summary>
/// GlitterWireless ARGB control for 0F2C/0F2E. The 381-byte frame collection and the
/// 91-byte class-0F control collection are different HID interfaces, so LED counts are
/// read on the control path and frames are written on the frame path.
/// </summary>
internal sealed class RazerWirelessArgbService
{
    private static readonly TimeSpan DeviceWait = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan RestoreTimeout = TimeSpan.FromSeconds(10);
    private readonly IRazerFeatureTransport _featureTransport;
    private readonly Func<string, ReadOnlyMemory<byte>, CancellationToken, Task> _frameSender;
    private readonly Action<string>? _diagnostic;
    private readonly Dictionary<string, RazerWirelessArgbLayout> _lastValidLayouts =
        new(StringComparer.OrdinalIgnoreCase);
    private byte _transactionId = 0x1F;

    internal RazerWirelessArgbService(Action<string>? diagnostic = null)
        : this(
            new RazerFeatureTransport(),
            new HidOutputTransport(RazerPeripheralFirmwareMaintenance.EnterEndpointOperation).SendFeatureAsync,
            diagnostic)
    {
    }

    internal RazerWirelessArgbService(
        IRazerFeatureTransport featureTransport,
        Func<string, ReadOnlyMemory<byte>, CancellationToken, Task> frameSender,
        Action<string>? diagnostic = null)
    {
        _featureTransport = featureTransport ?? throw new ArgumentNullException(nameof(featureTransport));
        _frameSender = frameSender ?? throw new ArgumentNullException(nameof(frameSender));
        _diagnostic = diagnostic;
    }

    internal static async Task<RazerWirelessArgbConnection?> FindAsync(
        RazerChromaDeviceConnection connection,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
            RazerHidDeviceDefinition.VendorId,
            cancellationToken).ConfigureAwait(false);
        var candidate = SelectInterface(interfaces, connection);
        if (candidate is null)
        {
            diagnostic?.Invoke(
                $"wireless-argb 1532:{connection.ProductId:X4} found no matching {RazerWirelessArgbProtocol.ReportLength}-byte feature collection; " +
                $"seen={string.Join(",", interfaces.Where(item => item.ProductId == connection.ProductId)
                    .Select(item => $"{item.FeatureReportByteLength}/{item.Access}"))}");
            return null;
        }

        diagnostic?.Invoke(
            $"wireless-argb 1532:{connection.ProductId:X4} path={RazerFeatureTransport.DescribeDevicePath(candidate.DevicePath)}");
        return new RazerWirelessArgbConnection(
            candidate.DevicePath,
            connection.ProductId,
            connection.DevicePath);
    }

    internal static WindowsHidDiscovery.HidInterfaceDescriptor? SelectInterface(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces,
        RazerChromaDeviceConnection connection)
    {
        var control = interfaces.FirstOrDefault(item =>
            item.ProductId == connection.ProductId &&
            string.Equals(item.DevicePath, connection.DevicePath, StringComparison.OrdinalIgnoreCase));
        if (control is null) return null;

        return interfaces
            .Where(item =>
                item.ProductId == connection.ProductId &&
                string.Equals(item.PhysicalDeviceKey, control.PhysicalDeviceKey, StringComparison.OrdinalIgnoreCase) &&
                item.FeatureReportByteLength == RazerWirelessArgbProtocol.ReportLength &&
                item.Access == DeviceAccessState.Available)
            .OrderBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    internal async Task<int[]> ReadLedCountsAsync(
        RazerWirelessArgbConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var request = RazerWirelessArgbProtocol.CreateGetLedCounts(NextTransactionId());
        var response = await QueryFeatureAsync(
            connection, request, "read LED counts", cancellationToken).ConfigureAwait(false);
        return RazerWirelessArgbProtocol.ReadLedCounts(response);
    }

    internal async Task SetLedCountsAsync(
        RazerWirelessArgbConnection connection,
        IReadOnlyList<int> counts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(counts);
        ValidateCounts(counts);
        var previous = await ReadLedCountsAsync(connection, cancellationToken).ConfigureAwait(false);
        if (previous.SequenceEqual(counts)) return;

        try
        {
            await WriteLedCountsCoreAsync(connection, counts, cancellationToken).ConfigureAwait(false);
            var actual = await ReadLedCountsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (!actual.SequenceEqual(counts))
            {
                throw new InvalidOperationException(
                    $"Wireless ARGB LED counts read back as {string.Join(",", actual)}; " +
                    $"expected {string.Join(",", counts)}.");
            }

            // The previous frame cache no longer describes the device's current
            // layout once a standalone count update succeeds.
            _lastValidLayouts.Remove(connection.DevicePath);
        }
        catch (Exception updateException) when (
            updateException is OperationCanceledException || IsExpected(updateException))
        {
            try
            {
                using var timeout = new CancellationTokenSource(RestoreTimeout);
                await WriteLedCountsCoreAsync(connection, previous, timeout.Token).ConfigureAwait(false);
                var restored = await ReadLedCountsAsync(connection, timeout.Token).ConfigureAwait(false);
                if (!restored.SequenceEqual(previous))
                {
                    throw new InvalidOperationException("Previous LED counts did not read back.");
                }
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    "Wireless ARGB LED count update failed and the previous counts could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    internal async Task SetPortColorAsync(
        RazerWirelessArgbConnection connection,
        byte port,
        RazerHidColor color,
        CancellationToken cancellationToken = default)
    {
        await SetPortColorsAsync(connection, port, [color], cancellationToken).ConfigureAwait(false);
    }

    internal async Task SetPortColorsAsync(
        RazerWirelessArgbConnection connection,
        byte port,
        IReadOnlyList<RazerHidColor> colors,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await SendFrameCoreAsync(connection, port, colors, cancellationToken).ConfigureAwait(false);
        _lastValidLayouts.Remove(connection.DevicePath);
    }

    /// <summary>
    /// Applies the port LED counts and complete multi-LED frames. The previous valid
    /// output stays untouched until every port succeeds; on an update failure or
    /// cancellation the pre-existing counts and the last output this session actually
    /// sent are restored.
    /// </summary>
    internal async Task ApplyLayoutAsync(
        RazerWirelessArgbConnection connection,
        IReadOnlyList<int> counts,
        IReadOnlyDictionary<int, IReadOnlyList<RazerHidColor>> frames,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(frames);
        RazerWirelessArgbProtocol.ValidateFrameCounts(counts, frames);
        var desiredCounts = counts.ToArray();
        var desiredFrames = CloneFrames(frames);
        var previousCounts = await ReadLedCountsAsync(connection, cancellationToken).ConfigureAwait(false);
        _lastValidLayouts.TryGetValue(connection.DevicePath, out var previousLayout);
        var countsWriteAttempted = false;
        var frameWriteAttempted = false;

        try
        {
            if (!desiredCounts.SequenceEqual(previousCounts))
            {
                countsWriteAttempted = true;
                await WriteLedCountsCoreAsync(connection, desiredCounts, cancellationToken)
                    .ConfigureAwait(false);
                var actual = await ReadLedCountsAsync(connection, cancellationToken).ConfigureAwait(false);
                if (!actual.SequenceEqual(desiredCounts))
                {
                    throw new InvalidOperationException(
                        $"Wireless ARGB LED counts read back as {string.Join(",", actual)}; " +
                        $"expected {string.Join(",", desiredCounts)}.");
                }
            }

            for (var port = 0; port < RazerWirelessArgbProtocol.PortCount; port++)
            {
                if (desiredCounts[port] == 0) continue;
                frameWriteAttempted = true;
                await SendFrameCoreAsync(
                    connection,
                    (byte)port,
                    desiredFrames[port],
                    cancellationToken).ConfigureAwait(false);
            }

            _lastValidLayouts[connection.DevicePath] =
                new RazerWirelessArgbLayout(desiredCounts, CloneFrames(desiredFrames));
        }
        catch (Exception updateException) when (
            updateException is OperationCanceledException || IsExpected(updateException))
        {
            try
            {
                using var timeout = new CancellationTokenSource(RestoreTimeout);
                if (countsWriteAttempted)
                {
                    await WriteLedCountsCoreAsync(connection, previousCounts, timeout.Token)
                        .ConfigureAwait(false);
                    var restoredCounts = await ReadLedCountsAsync(connection, timeout.Token)
                        .ConfigureAwait(false);
                    if (!restoredCounts.SequenceEqual(previousCounts))
                    {
                        throw new InvalidOperationException("Previous LED counts did not read back.");
                    }
                }

                if ((countsWriteAttempted || frameWriteAttempted) && previousLayout is not null &&
                    previousLayout.LedCounts.SequenceEqual(previousCounts))
                {
                    for (var port = 0; port < RazerWirelessArgbProtocol.PortCount; port++)
                    {
                        if (previousCounts[port] == 0) continue;
                        await SendFrameCoreAsync(
                            connection,
                            (byte)port,
                            previousLayout.Frames[port],
                            timeout.Token).ConfigureAwait(false);
                    }
                }
                else if (countsWriteAttempted || frameWriteAttempted)
                {
                    _diagnostic?.Invoke(
                        "wireless-argb layout rollback could not restore prior frames: no previous valid layout was captured.");
                }
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    "Wireless ARGB update failed and the previous output could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    internal bool TryGetLastValidLayout(
        RazerWirelessArgbConnection connection,
        out RazerWirelessArgbLayout? layout)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (_lastValidLayouts.TryGetValue(connection.DevicePath, out var stored))
        {
            layout = new RazerWirelessArgbLayout(
                stored.LedCounts.ToArray(),
                CloneFrames(stored.Frames));
            return true;
        }

        layout = null;
        return false;
    }

    private async Task<byte[]> QueryFeatureAsync(
        RazerWirelessArgbConnection connection,
        byte[] request,
        string label,
        CancellationToken cancellationToken)
    {
        _diagnostic?.Invoke(
            $"wireless-argb 1532:{connection.ProductId:X4} {label} " +
            $"class={request[7]:X2} command={request[8]:X2}");
        var response = await _featureTransport.QueryPreparedAsync(
            connection.FeaturePath,
            request,
            DeviceWait,
            cancellationToken).ConfigureAwait(false);
        if (response.Length != RazerWirelessArgbProtocol.FeatureReportLength ||
            response[7] != request[7] ||
            response[8] != request[8])
        {
            throw new InvalidDataException(
                $"Wireless ARGB {label} returned an unexpected feature report.");
        }

        if (!RazerFeatureReport.IsAcceptedStatus(response[1]))
        {
            throw new InvalidOperationException(
                $"Wireless ARGB {label} failed with status 0x{response[1]:X2}.");
        }

        return response;
    }

    private async Task WriteLedCountsCoreAsync(
        RazerWirelessArgbConnection connection,
        IReadOnlyList<int> counts,
        CancellationToken cancellationToken)
    {
        var request = RazerWirelessArgbProtocol.CreateSetLedCounts(NextTransactionId(), counts);
        await QueryFeatureAsync(connection, request, "set LED counts", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task SendFrameCoreAsync(
        RazerWirelessArgbConnection connection,
        byte port,
        IReadOnlyList<RazerHidColor> colors,
        CancellationToken cancellationToken)
    {
        var frame = RazerWirelessArgbProtocol.Create(port, colors);
        _diagnostic?.Invoke(
            $"wireless-argb 1532:{connection.ProductId:X4} port={port} " +
            $"region={frame[0]} leds={colors.Count} report={frame.Length}");
        await _frameSender(connection.DevicePath, frame, cancellationToken).ConfigureAwait(false);
    }

    private byte NextTransactionId()
    {
        if (_transactionId >= 0x1F)
        {
            _transactionId = 0;
        }
        else
        {
            _transactionId++;
        }

        return _transactionId;
    }

    private static void ValidateCounts(IReadOnlyList<int> counts)
    {
        if (counts.Count != RazerWirelessArgbProtocol.PortCount)
        {
            throw new ArgumentException("Wireless ARGB needs exactly three LED counts.", nameof(counts));
        }

        foreach (var count in counts)
        {
            if (count is < 0 or > RazerWirelessArgbProtocol.MaxColorsPerPort)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(counts),
                    count,
                    $"Wireless ARGB LED counts must be 0..{RazerWirelessArgbProtocol.MaxColorsPerPort}.");
            }
        }
    }

    private static Dictionary<int, IReadOnlyList<RazerHidColor>> CloneFrames(
        IReadOnlyDictionary<int, IReadOnlyList<RazerHidColor>> frames) =>
        frames.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<RazerHidColor>)pair.Value.ToArray());

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
