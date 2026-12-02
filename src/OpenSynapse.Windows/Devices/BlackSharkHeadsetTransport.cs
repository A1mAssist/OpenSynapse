using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class BlackSharkHeadsetTransport : IAsyncDisposable
{
    private readonly IRazerHeadsetHidTransport _transport;
    private readonly Action<string>? _diagnostic;

    internal BlackSharkHeadsetTransport(string devicePath, int inputReportLength, Action<string>? diagnostic = null)
        : this(new RazerHeadsetHidTransport(devicePath, diagnostic, inputReportLength), diagnostic)
    {
    }

    internal BlackSharkHeadsetTransport(IRazerHeadsetHidTransport transport, Action<string>? diagnostic = null)
    {
        _transport = transport;
        _diagnostic = diagnostic;
    }

    internal async Task<BlackSharkV3ProResponse?> SendAsync(byte[] report, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var data = await _transport.QueryAsync(report,
                candidate => BlackSharkV3ProProtocol.TryReadResponseFor(report, candidate, out _),
                cancellationToken).ConfigureAwait(false);
            if (data is null) return null;
            if (!BlackSharkV3ProProtocol.TryReadResponseFor(report, data, out var response))
                throw new InvalidDataException("BlackShark response did not match the request.");

            if (report[10] != BlackSharkV3ProProtocol.GetSerial)
                _diagnostic?.Invoke($"BlackShark response: command=0x{report[10]:X2} status={response.Status} data={Convert.ToHexString(response.Arguments)} attempt={attempt + 1}");
            if (RazerValkyrieHeadsetProtocol.IsSuccess(response.Status)) return response;
            if (RazerValkyrieHeadsetProtocol.IsResend(response.Status)) continue;
            throw new InvalidDataException($"BlackShark command 0x{report[10]:X2} failed with status {response.Status}.");
        }
        throw new IOException($"BlackShark command 0x{report[10]:X2} requested a resend three times.");
    }

    internal async Task WriteAsync(byte[] report, CancellationToken cancellationToken)
    {
        if (await SendAsync(report, cancellationToken).ConfigureAwait(false) is null)
            throw new IOException($"BlackShark command 0x{report[10]:X2} timed out waiting for acknowledgement.");
    }

    public ValueTask DisposeAsync() => _transport.DisposeAsync();
}
