using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// The optional control status and multipart replies are part of one interrupt transaction.
internal sealed class RazerMxicHeadsetTransport : IHidReportTransport
{
    private static readonly PackJson Plan = HidDuplexSettings.Data["control"]
        .Object("readDelayMs", "statusTimeoutMs", "replyTimeoutMs", "sends", "backoffMs");
    private static readonly TimeSpan ReplyTimeout = TimeSpan.FromMilliseconds(Plan["replyTimeoutMs"].Integer(1, 5000)),
        StatusTimeout = TimeSpan.FromMilliseconds(Plan["statusTimeoutMs"].Integer(1, 5000));
    private static readonly int ReadDelayMs = Plan["readDelayMs"].Integer(1, 100),
        BackoffMs = Plan["backoffMs"].Integer(1, 100), Sends = Plan["sends"].Integer(1, 5);
    private readonly HidDuplexSession _session;
    private readonly string _devicePath;
    private readonly bool _useControlStatusReport;
    private readonly Action<string>? _diagnostic;

    internal RazerMxicHeadsetTransport(string devicePath, int inputReportLength, bool useControlStatusReport = true,
        Action<string>? diagnostic = null, Func<string, int, IHidDuplexChannel>? open = null)
    {
        _devicePath = devicePath;
        _useControlStatusReport = useControlStatusReport;
        _diagnostic = diagnostic;
        _session = new(devicePath, Math.Max(inputReportLength, RazerMxicHeadsetProtocol.ReportLength),
            "MXIC headset input stream closed.",
            RazerPeripheralFirmwareMaintenance.EnterEndpointOperation, open);
    }

    public Task SendAsync(byte[] report, CancellationToken cancellationToken) =>
        ExecuteAsync(report, null, null, cancellationToken);

    public Task<byte[]?> QueryAsync(byte[] report, byte[] expectedHeader, CancellationToken cancellationToken) =>
        ExecuteAsync(report, expectedHeader, null, cancellationToken);

    public async Task<byte?> SendAndReadStatusAsync(byte[] report, CancellationToken cancellationToken)
    {
        var response = await _session.ExchangeAsync(report, cancellationToken, async (request, _) =>
        {
            var status = await ReadStatusAsync(request, cancellationToken).ConfigureAwait(false);
            return new(status.HasValue ? [status.Value] : null);
        }).ConfigureAwait(false);
        return response?[0];
    }

    // Lighting uses a flat reply, not a PI frame. It never needs the optional status read or a resend.
    public Task<byte[]?> QueryRawAsync(byte[] report, Func<byte[], bool> matches, CancellationToken cancellationToken) =>
        ExecuteAsync(report, null, matches, cancellationToken);

    private Task<byte[]?> ExecuteAsync(byte[] source, byte[]? expectedHeader, Func<byte[], bool>? rawMatches,
        CancellationToken token)
    {
        expectedHeader = expectedHeader?.ToArray();
        var multipart = expectedHeader is not null && source[0] == RazerMxicHeadsetProtocol.MabelT1ReportId;
        var attempts = expectedHeader is not null && (_useControlStatusReport || multipart) ? Sends : 1;
        async ValueTask<HidReply> AfterWrite(byte[] report, int attempt)
        {
            _diagnostic?.Invoke($"mxic output attempt={attempt}/{attempts} " +
                $"path={RazerFeatureTransport.DescribeDevicePath(_devicePath)} " +
                $"length={report.Length} header={Convert.ToHexString(report.AsSpan(0, Math.Min(16, report.Length)))}");
            if (expectedHeader is null && rawMatches is null) return default;
            if (expectedHeader is not null && _useControlStatusReport)
            {
                var status = await ReadStatusAsync(report, token).ConfigureAwait(false);
                if (status is not null && status != RazerMxicHeadsetProtocol.StatusOk)
                {
                    _diagnostic?.Invoke($"mxic control status=0x{status:X2} attempt={attempt}/{attempts}");
                    await Task.Delay(BackoffMs * attempt, token).ConfigureAwait(false);
                    return HidReply.SendAgain;
                }
            }

            // A continuation belongs to this send only. A retry must discard any previous partial value.
            byte[]? pending = null, last = null;
            int remaining = 0, received = 0;
            byte[]? Extract(byte[] data)
            {
                received++;
                last = data;
                if (rawMatches is not null) return rawMatches(data) ? data : null;
                if (multipart)
                {
                    if (pending is not null && RazerMxicWire.TryContinue(data, pending, remaining, out var completed))
                        return completed;
                    if (RazerMxicHeadsetProtocol.TryReadMabelT1Value(data, expectedHeader!, out var value, out var left))
                    {
                        if (left == 0) return value;
                        pending = value;
                        remaining = left;
                    }
                    return null;
                }
                if (expectedHeader!.Length == 0)
                    return RazerProtocol40HeadsetProtocol.TryReadValue(data, report, out var protocol40) ? protocol40 : null;
                return RazerMxicHeadsetProtocol.TryReadValue(data, report[0], expectedHeader, out var parsed) ? parsed : null;
            }

            await Task.Delay(ReadDelayMs, token).ConfigureAwait(false);
            var result = await _session.ReceiveAsync(Extract, ReplyTimeout, token).ConfigureAwait(false);
            if (result is not null) return new(result);
            _diagnostic?.Invoke($"mxic reply timeout attempt={attempt}/{attempts} reportId={report[0]} received={received} " +
                $"lastLength={last?.Length ?? 0} lastHeader=" +
                (last is null ? "none" : Convert.ToHexString(last.AsSpan(0, Math.Min(24, last.Length)))));
            return multipart ? HidReply.SendAgain : default;
        }
        return _session.ExchangeAsync(source, token, AfterWrite, attempts);
    }

    private async ValueTask<byte?> ReadStatusAsync(byte[] report, CancellationToken token)
    {
        await Task.Delay(ReadDelayMs, token).ConfigureAwait(false);
        if (!_useControlStatusReport) return null;
        var input = await _session.ReadControlAsync(report[0], StatusTimeout, token).ConfigureAwait(false);
        return input is not null && input.Length > RazerMxicWire.StatusOffset ? input[RazerMxicWire.StatusOffset] : null;
    }

    public ValueTask DisposeAsync() => _session.DisposeAsync();
}
