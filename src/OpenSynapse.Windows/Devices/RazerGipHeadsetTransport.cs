using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerGipHeadsetTransport : IAsyncDisposable
{
    Task<byte[]> QueryAsync(
        byte[] frame, Func<byte[], bool> matches, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// HID adapter for collections that expose the GIP payload as report id 0x0F.
/// Native Xbox controllers use WindowsGipHeadsetEndpoint instead.
/// The transport only moves frames; retry and status handling live in the protocol service.
/// </summary>
internal sealed class RazerGipHeadsetTransport : IRazerGipHeadsetTransport
{
    private readonly HidDuplexSession _session;
    private readonly int _prefixLength;

    internal RazerGipHeadsetTransport(string devicePath, int outputReportByteLength,
        Func<string, int, IHidDuplexChannel>? open = null)
    {
        // Windows counts the report ID. An exact payload-sized descriptor has an implicit ID.
        _prefixLength = outputReportByteLength > RazerGipHeadsetProtocol.FrameLength ? 1 : 0;
        _session = new(devicePath, RazerGipHeadsetProtocol.FrameLength + _prefixLength, "GIP headset input stream closed.",
            RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, open);
    }

    public async Task<byte[]> QueryAsync(byte[] frame, Func<byte[], bool> matches, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        byte[]? Extract(byte[] report)
        {
            if (report.Length < RazerGipHeadsetProtocol.FrameLength + _prefixLength ||
                (_prefixLength > 0 && report[0] != RazerGipHeadsetProtocol.ReportId)) return null;
            var reply = report.AsSpan(_prefixLength, RazerGipHeadsetProtocol.FrameLength).ToArray();
            return matches(reply) ? reply : null;
        }
        return await _session.QueryAsync(WithReportId(frame), Extract, timeout, cancellationToken).ConfigureAwait(false)
            ?? throw new TimeoutException("GIP command did not answer before the deadline.");
    }

    internal Task SendAsync(byte[] frame, CancellationToken cancellationToken) =>
        _session.ExchangeAsync(WithReportId(frame), cancellationToken);

    private byte[] WithReportId(byte[] frame) =>
        _prefixLength == 0 ? frame : [RazerGipHeadsetProtocol.ReportId, .. frame];

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}
