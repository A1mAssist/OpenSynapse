using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerCoolingPadConnection(
    string DevicePath,
    ushort ProductId,
    ushort FeatureReportByteLength);

/// <summary>
/// Fan control for the Razer Laptop Cooling Pad (1532:0F43). The pad exposes one
/// thermal fan; speed is read and written through the existing rzDevice25 thermal
/// commands, and every write is verified by a read-back before it is reported.
/// </summary>
public sealed partial class RazerCoolingPadService
{
    public const string DeviceName = "Razer Laptop Cooling Pad";
    public static readonly TimeSpan DefaultDeviceWait = TimeSpan.FromMilliseconds(500);

    private readonly IRazerFeatureTransport _transport;
    private readonly TimeSpan _deviceWait;
    private readonly Action<string>? _diagnostic;

    internal RazerCoolingPadService(
        IRazerFeatureTransport transport,
        string devicePath,
        TimeSpan deviceWait,
        Action<string>? diagnostic = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        DevicePath = string.IsNullOrWhiteSpace(devicePath)
            ? throw new ArgumentException("A HID device path is required.", nameof(devicePath))
            : devicePath;
        _deviceWait = deviceWait;
        _diagnostic = diagnostic;
    }

    public string DevicePath { get; }

    public ushort ProductId => RazerCoolingPadProtocol.ProductId;

    /// <summary>Compatibility entry point. 0D:81 reads the target, not fan rotation.</summary>
    public Task<int> ReadSpeedRpmAsync(CancellationToken cancellationToken = default) =>
        ReadTargetRpmAsync(cancellationToken);

    // Only the explicit page refresh requests this optional sample. Keep it out
    // of discovery, profile replay and the control loop until its scale is known.
    internal async Task LogFanSampleAsync(CancellationToken cancellationToken)
    {
        if (_diagnostic is null) return;
        try
        {
            var response = await QueryAsync(RazerCoolingPadProtocol.CreateGetCurrentSpeedRequest(),
                "read Fan1 sample", cancellationToken).ConfigureAwait(false);
            var raw = RazerCoolingPadProtocol.ParseCurrentSpeedRaw(response);
            _diagnostic($"cooling pad Fan1 0D:88 raw=0x{raw:X2} (scale unknown)");
        }
        catch (Exception exception) when (IsExpected(exception) || exception is TimeoutException)
        {
            _diagnostic($"cooling pad Fan1 0D:88 unavailable: {exception.Message}");
        }
    }

    public async Task<int> ReadTargetRpmAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await QueryAsync(
                RazerCoolingPadProtocol.CreateGetSpeedRequest(),
                "read target",
                cancellationToken).ConfigureAwait(false);
            return RazerCoolingPadProtocol.ParseTargetRpm(response);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            throw new InvalidOperationException($"Cooling pad target read failed: {exception.Message}", exception);
        }
    }

    public async Task<int> SetSpeedRpmAsync(int rpm, CancellationToken cancellationToken = default)
    {
        // Validate the target before reading the device so an invalid value touches nothing.
        var request = RazerCoolingPadProtocol.CreateSetSpeedRequest(rpm);
        int? original = null;
        try
        {
            original = await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
            return await WriteAndVerifyTargetAsync(request, rpm, "set speed", cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (original is > 0 and int restore && restore != rpm)
            {
                try
                {
                    await WriteAndVerifyTargetAsync(
                        RazerCoolingPadProtocol.CreateSetSpeedRequest(restore),
                        restore,
                        "restore speed",
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception restoreException) when (IsExpected(restoreException))
                {
                    _diagnostic?.Invoke($"cooling pad speed restore failed: {restoreException.Message}");
                }
            }

            throw new InvalidOperationException($"Cooling pad speed update failed: {exception.Message}", exception);
        }
    }

    private async Task<int> WriteAndVerifyTargetAsync(
        byte[] request, int targetRpm, string label, CancellationToken cancellationToken)
    {
        await QueryAsync(request, label, cancellationToken).ConfigureAwait(false);
        var readback = await ReadTargetRpmAsync(cancellationToken).ConfigureAwait(false);
        if (readback != targetRpm)
        {
            throw new InvalidOperationException(
                $"Cooling pad target readback mismatch: wrote {targetRpm}, read {readback} RPM.");
        }

        _diagnostic?.Invoke($"cooling pad {label}: verified target {readback} RPM");
        return readback;
    }

    public static async Task<RazerCoolingPadConnection?> FindAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorFeatureInterfacesAsync(
            RazerCoolingPadProtocol.VendorId,
            RazerFeatureReport.Length,
            cancellationToken).ConfigureAwait(false);
        var chosen = interfaces
            .Where(item => item.ProductId == RazerCoolingPadProtocol.ProductId)
            .OrderByDescending(item => item.Access == DeviceAccessState.Available)
            .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
        if (chosen is null)
        {
            diagnostic?.Invoke(
                "cooling pad found no admitted 91-byte interface; " +
                $"enumerated={string.Join(",", interfaces.Select(item => $"{item.ProductId:X4}"))}");
            return null;
        }

        diagnostic?.Invoke(
            $"cooling pad selected pid={chosen.ProductId:X4} path={RazerFeatureTransport.DescribeDevicePath(chosen.DevicePath)} " +
            $"usage=0x{chosen.UsagePage:X4}:0x{chosen.Usage:X4} access={chosen.Access}");
        return new RazerCoolingPadConnection(
            chosen.DevicePath,
            chosen.ProductId,
            chosen.FeatureReportByteLength);
    }

    public static async Task<RazerCoolingPadService?> ConnectAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var connection = await FindAsync(diagnostic, cancellationToken).ConfigureAwait(false);
        return connection is null
            ? null
            : new RazerCoolingPadService(
                new RazerFeatureTransport(),
                connection.DevicePath,
                DefaultDeviceWait,
                diagnostic);
    }

    private async Task<byte[]> QueryAsync(
        byte[] request,
        string label,
        CancellationToken cancellationToken)
    {
        _diagnostic?.Invoke(
            $"cooling pad {label}: size={request[6]}, class=0x{request[7]:X2}, command=0x{request[8]:X2}");
        return await _transport.QueryPreparedAsync(
            DevicePath,
            request,
            _deviceWait,
            cancellationToken).ConfigureAwait(false);
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException or ArgumentException;
}
