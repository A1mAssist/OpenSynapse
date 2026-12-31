using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    internal const string WirelessLinkDownMessage =
        "The device is asleep or powered off (receiver online).";

    private const string WirelessLinkProbe = "razer_device_get_multiple_wireless_connection_status_v2";
    // A refresh asks this after every timed-out command in the same pass. One answer per
    // half minute is enough to keep the classification stable without extra polling.
    private static readonly TimeSpan WirelessLinkProbeLifetime = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, (bool Down, DateTimeOffset ExpiresAt)>
        _wirelessLinkProbeCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _disconnectedCalibrationLinks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, long> _calibrationLinkGenerations = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _unavailableCalibrationLinkProbes = new(StringComparer.OrdinalIgnoreCase);

    internal long GetCalibrationConnectionGeneration(RazerHidDeviceConnection connection) =>
        _calibrationLinkGenerations.GetValueOrDefault(CalibrationLinkKey(connection));

    internal bool IsCalibrationLinkDown(RazerHidDeviceConnection connection) =>
        _disconnectedCalibrationLinks.ContainsKey(CalibrationLinkKey(connection));

    private bool HasCurrentLink(RazerHidDeviceConnection connection, long generation) =>
        !connection.IsDisconnected && !IsCalibrationLinkDown(connection) && generation == GetCalibrationConnectionGeneration(connection);

    private static string CalibrationLinkKey(RazerHidDeviceConnection connection) =>
        $"{connection.Definition.ProductId:X4}:{connection.InstanceId}:{connection.DevicePath}";

    internal async Task<bool?> ReadCalibrationLinkAsync(RazerHidDeviceConnection connection, CancellationToken token)
    {
        var key = CalibrationLinkKey(connection);
        if (_unavailableCalibrationLinkProbes.ContainsKey(key)) return null;
        try
        {
            var statuses = await GetMultipleDeviceWirelessConnectionStatusV2Async(connection, token).ConfigureAwait(false);
            var status = statuses.FirstOrDefault(item => item.ProductId == connection.Definition.ProductId);
            if (status.ProductId != connection.Definition.ProductId) return null;
            var connected = status.Status == RazerPairingProtocol.WirelessLinkConnected;
            if (!connected)
            {
                connection.ForgetDpi();
                _disconnectedCalibrationLinks.TryAdd(key, 0);
            }
            else if (_disconnectedCalibrationLinks.TryRemove(key, out _))
                _calibrationLinkGenerations.AddOrUpdate(key, 1, static (_, value) => value + 1);
            _wirelessLinkProbeCache[key] = (!connected, DateTimeOffset.UtcNow + WirelessLinkProbeLifetime);
            return connected;
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidDataException)
        {
            _unavailableCalibrationLinkProbes.TryAdd(key, 0);
            return null;
        }
        catch (RazerDeviceTimeoutException) { return null; }
    }

    /// <summary>
    /// Runs one command and, when it times out, asks the receiver whether the device is
    /// still linked. A sleeping or switched-off device keeps the receiver answering 0xBF,
    /// so that read is what separates the state from a firmware fault. A busy reply already
    /// proves the device is awake, so it skips the probe.
    /// </summary>
    private async Task<byte[]> ExecuteWithWirelessLinkClassificationAsync(
        RazerHidDeviceConnection connection,
        RazerHidRequest request,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _executor.ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false);
            // A receiver-status reply alone does not prove that the paired mouse has woken.
            if (!RazerPairingProtocol.IsWirelessStatusRequest(request.Report) &&
                _disconnectedCalibrationLinks.TryRemove(CalibrationLinkKey(connection), out _))
            {
                _calibrationLinkGenerations.AddOrUpdate(CalibrationLinkKey(connection), 1, static (_, value) => value + 1);
                _wirelessLinkProbeCache.TryRemove(CalibrationLinkKey(connection), out _);
            }
            return response;
        }
        catch (RazerDeviceTimeoutException exception) when (!exception.IsRetryableBusy)
        {
            if (await IsWirelessLinkDownAsync(connection, cancellationToken).ConfigureAwait(false))
            {
                connection.ForgetDpi();
                _disconnectedCalibrationLinks.TryAdd(CalibrationLinkKey(connection), 0);
                throw new RazerDeviceTimeoutException(WirelessLinkDownMessage, wirelessLinkDown: true);
            }

            throw;
        }
    }

    internal static bool IsWirelessLinkDownFailure(Exception exception) =>
        exception is RazerDeviceTimeoutException { WirelessLinkDown: true };

    internal static bool IsWirelessLinkDownMessage(string? message) =>
        string.Equals(message, WirelessLinkDownMessage, StringComparison.Ordinal);

    internal static bool IsDeferredOptionalReadFailure(Exception exception) =>
        IsWirelessLinkDownFailure(exception) ||
        exception is RazerDeviceTimeoutException or RazerReportMismatchException;

    private async Task<bool> IsWirelessLinkDownAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (connection.Definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard) ||
            connection.DevicePath is not { Length: > 0 })
        {
            return false;
        }
        var key = CalibrationLinkKey(connection);
        if (_wirelessLinkProbeCache.TryGetValue(key, out var cached) &&
            cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return cached.Down;
        }

        var down = false;
        try
        {
            var statuses = await GetMultipleDeviceWirelessConnectionStatusV2Async(
                connection, cancellationToken).ConfigureAwait(false);
            down = statuses.Any(status =>
                status.ProductId == connection.Definition.ProductId &&
                status.Status != RazerPairingProtocol.WirelessLinkConnected);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or NotSupportedException)
        {
            // A wired endpoint or an older receiver does not answer 0xBF; keep the original
            // timeout rather than guessing at a state the hardware never reported.
        }

        _wirelessLinkProbeCache[key] = (down, DateTimeOffset.UtcNow + WirelessLinkProbeLifetime);
        return down;
    }
}
