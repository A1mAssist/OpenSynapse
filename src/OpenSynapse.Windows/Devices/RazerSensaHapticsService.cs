using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Kraken V4 X Sensa HD's dedicated haptics endpoint. The main audio channel is a
/// 64-byte protocol-40 feature report; this endpoint is a separate duplex HID
/// interface (MI_04) with report id 2 and a 64-byte input report id 1.
/// </summary>
public sealed class RazerSensaHapticsService : IAsyncDisposable
{
    private readonly RazerHeadsetHidTransport _transport;
    private readonly Action<string>? _diagnostic;
    private byte _transaction;
    private bool _disposed;

    private RazerSensaHapticsService(
        string devicePath,
        Action<string>? diagnostic,
        int inputReportLength)
    {
        _diagnostic = diagnostic;
        _transport = new RazerHeadsetHidTransport(
            devicePath,
            diagnostic,
            Math.Max(inputReportLength, RazerSensaHapticsProtocol.ReportLength));
    }

    public static async Task<RazerSensaHapticsService?> OpenAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery
            .FindVendorInterfacesAsync(0x1532, cancellationToken)
            .ConfigureAwait(false);
        var candidate = SelectInterface(interfaces);
        if (candidate is null)
        {
            diagnostic?.Invoke(
                "Sensa endpoint not found; " +
                $"enumerated={string.Join(",", interfaces.Select(item => $"{item.ProductId:X4}"))}");
            return null;
        }

        return new RazerSensaHapticsService(
            candidate.DevicePath, diagnostic, candidate.InputReportByteLength);
    }

    private static WindowsHidDiscovery.HidInterfaceDescriptor? SelectInterface(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces)
    {
        var matches = interfaces
            .Where(item =>
                item.ProductId == RazerSensaHapticsProtocol.ProductId &&
                item.Access == DeviceAccessState.Available &&
                item.InputReportByteLength >= RazerSensaHapticsProtocol.ReportLength &&
                item.OutputReportByteLength >= RazerSensaHapticsProtocol.ReportLength)
            .ToArray();
        return matches.FirstOrDefault(item =>
                   item.DevicePath.Contains("&mi_04", StringComparison.OrdinalIgnoreCase)) ??
               matches.FirstOrDefault(item =>
                   item.DevicePath.Contains("&mi_4", StringComparison.OrdinalIgnoreCase)) ??
               (matches.Length == 1 ? matches[0] : null);
    }

    public async Task<byte> ReadModeAsync(CancellationToken cancellationToken = default)
    {
        var transaction = NextTransaction();
        var request = RazerSensaHapticsProtocol.CreateGetMode(transaction);
        var response = await QueryAsync(
            request,
            data => RazerSensaHapticsProtocol.IsModeResponse(
                data, transaction, RazerSensaHapticsProtocol.GetModeCommand),
            "read mode",
            cancellationToken).ConfigureAwait(false);
        var mode = RazerSensaHapticsProtocol.ReadMode(response);
        if (mode > 3)
        {
            throw new InvalidDataException($"Sensa reported an unknown mode {mode}.");
        }

        return mode;
    }

    public async Task SetModeAsync(byte mode, CancellationToken cancellationToken = default)
    {
        if (mode > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Sensa modes are 0..3.");
        }

        var transaction = NextTransaction();
        await QueryAsync(
            RazerSensaHapticsProtocol.CreateSetMode(transaction, mode),
            data => RazerSensaHapticsProtocol.IsModeResponse(
                        data, transaction, RazerSensaHapticsProtocol.SetModeCommand) &&
                    data[5] == mode,
            "set mode",
            cancellationToken).ConfigureAwait(false);
    }

    public async Task SetGainAsync(
        byte mode,
        ushort bodyPart,
        ushort gain,
        CancellationToken cancellationToken = default)
    {
        if (mode > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "Sensa modes are 0..3.");
        }
        if (gain > RazerSensaHapticsProtocol.MaxGain)
        {
            throw new ArgumentOutOfRangeException(nameof(gain), gain, "Sensa gain is 0..100.");
        }

        var transaction = NextTransaction();
        await QueryAsync(
            RazerSensaHapticsProtocol.CreateSetGain(transaction, mode, bodyPart, gain),
            data => RazerSensaHapticsProtocol.IsGainResponse(data, transaction) &&
                    data[5] == mode &&
                    (ushort)(data[6] | (data[7] << 8)) == bodyPart &&
                    (ushort)(data[8] | (data[9] << 8)) == gain,
            "set gain",
            cancellationToken).ConfigureAwait(false);
    }

    public Task SendStreamAsync(
        ReadOnlySpan<byte> frame,
        CancellationToken cancellationToken = default)
    {
        var transaction = NextTransaction();
        var report = RazerSensaHapticsProtocol.CreateStream(transaction, frame);
        return _transport.SendAsync(report, cancellationToken);
    }

    private async Task<byte[]> QueryAsync(
        byte[] request,
        Func<byte[], bool> isMatch,
        string label,
        CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var response = await _transport
            .QueryAsync(request, isMatch, cancellationToken)
            .ConfigureAwait(false);
        if (response is null)
        {
            _diagnostic?.Invoke($"Sensa {label} timed out.");
            throw new IOException($"Sensa {label} timed out.");
        }

        return response;
    }

    private byte NextTransaction()
    {
        _transaction = _transaction >= 255 ? (byte)1 : (byte)(_transaction + 1);
        return _transaction;
    }

    public ValueTask DisposeAsync()
    {
        _disposed = true;
        return _transport.DisposeAsync();
    }
}
