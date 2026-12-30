using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerProtocol25FeatureTransport
{
    Task<byte[]> QueryAsync(byte[] request, CancellationToken cancellationToken);
}

/// <summary>
/// 64/65-byte protocol-25 audio feature transport. The bundle's
/// <c>hid.sendFeatureReport</c>/<c>hid.getFeatureReport</c> pair maps directly to
/// HidD_SetFeature/HidD_GetFeature; this is deliberately not RazerFeatureTransport,
/// whose prepared-report contract is fixed at 91 bytes.
/// </summary>
internal sealed class RazerProtocol25FeatureTransport(string devicePath)
    : IRazerProtocol25FeatureTransport
{
    private static readonly TimeSpan ExchangeTimeout = HidFeatureIo.ShortFeature.Timeout;
    private readonly SemaphoreSlim _gate = RazerFeatureTransport.EndpointGate(devicePath);

    public async Task<byte[]> QueryAsync(byte[] request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!RazerProtocol25FeatureProtocol.AcceptsLength(request.Length))
        {
            throw new ArgumentException("A protocol-25 audio request must be 64 or 65 bytes.", nameof(request));
        }
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            throw new ArgumentException("A HID device path is required.", nameof(devicePath));
        }

        if (!await _gate.WaitAsync(ExchangeTimeout, cancellationToken).ConfigureAwait(false))
            throw new TimeoutException("The audio channel is still occupied by a pending HID call.");
        try
        {
            RazerFeatureTransport.ThrowIfNativeCallPending(devicePath);
            return await CancellableNativeCall.RunAsync(token => QueryCore(request, token),
                ExchangeTimeout, cancellationToken, task => RazerFeatureTransport.TrackPendingCall(devicePath, task))
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private byte[] QueryCore(byte[] request, CancellationToken cancellationToken) =>
        HidFeatureIo.Query(devicePath, request, response =>
        {
            if (!RazerProtocol25FeatureProtocol.Matches(request, response)) return HidReply.ReadAgain;
            return RazerProtocol25FeatureProtocol.Disposition(response) switch
            {
                FeatureReplyDisposition.Success => new(response),
                FeatureReplyDisposition.ReadAgain => HidReply.ReadAgain,
                FeatureReplyDisposition.SendAgain => HidReply.SendAgain,
                FeatureReplyDisposition.Unsupported => throw new NotSupportedException("The audio device does not support this command."),
                _ => throw new InvalidOperationException(
                    $"Protocol-25 audio command failed with status 0x{RazerProtocol25FeatureProtocol.GetStatus(response):X2}."),
            };
        }, "Could not open the protocol-25 audio feature channel.", "Protocol-25 audio feature write failed.",
        "Protocol-25 audio feature read failed.", (error, last) =>
            (error ?? "The audio device did not return a matching protocol-25 response.") +
            $" Request header={Convert.ToHexString(request.AsSpan(0, 9))};" +
            $" last response header={(last is null ? "none" : Convert.ToHexString(last.AsSpan(0, 9)))}.", cancellationToken);
}
