using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerHeadsetHidTransport : IAsyncDisposable
{
    Task<byte[]?> QueryAsync(
        byte[] report,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken);

    Task SendAsync(byte[] report, CancellationToken cancellationToken);
}

// Only the host's response matcher knows whether an audio or haptics report is an acknowledgement.
internal sealed class RazerHeadsetHidTransport : IRazerHeadsetHidTransport
{
    private static readonly PackJson Plan = HidDuplexSettings.Data["audio"]
        .Object("minimumReply", "beforeWriteMs", "replyTimeoutMs", "rejectionSamples");
    private static readonly int MinimumReply = Plan["minimumReply"].Integer(1, 1024),
        BeforeWriteMs = Plan["beforeWriteMs"].Integer(1, 100), RejectionSamples = Plan["rejectionSamples"].Integer(0, 10);
    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(Plan["replyTimeoutMs"].Integer(1, 5000));
    private readonly HidDuplexSession _session;
    private readonly Action<string>? _diagnostic;

    internal RazerHeadsetHidTransport(string devicePath, Action<string>? diagnostic = null, int inputReportLength = 0,
        Func<string, int, IHidDuplexChannel>? open = null)
    {
        var length = Math.Max(inputReportLength, MinimumReply);
        _session = new(devicePath, length, "The headset HID input channel closed while awaiting a response.",
            RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, open,
            beforeWriteMs: BeforeWriteMs);
        _diagnostic = diagnostic;
        _diagnostic?.Invoke($"Headset HID opened: duplex=overlapped inputLength={length} path={devicePath}");
    }

    public async Task<byte[]?> QueryAsync(byte[] report, Func<byte[], bool> isMatch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(isMatch);
        var rejected = 0;
        byte[]? Extract(byte[] data)
        {
            if (data.Length >= MinimumReply && isMatch(data)) return data;
            if (++rejected <= RejectionSamples)
                _diagnostic?.Invoke($"Headset HID rejected response: tx={Convert.ToHexString(report)} rx={Convert.ToHexString(data)}");
            return null;
        }
        try
        {
            var reply = await _session.QueryAsync(report, Extract, Timeout, cancellationToken).ConfigureAwait(false);
            if (reply is null) _diagnostic?.Invoke($"Headset HID timeout: tx={Convert.ToHexString(report)} rejected={rejected}");
            return reply;
        }
        catch (IOException exception)
        {
            _diagnostic?.Invoke($"Headset HID query failed: {exception.Message}");
            throw;
        }
    }

    public async Task SendAsync(byte[] report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        await _session.ExchangeAsync(report, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}
