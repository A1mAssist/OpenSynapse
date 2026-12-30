using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Raw feature-report exchange for standalone accessories. Protocol-25 accessories use
/// 65-byte reports, while the 91-byte family keeps the legacy layout; both are sent with
/// HidD_SetFeature/HidD_GetFeature because their response headers are not guaranteed to
/// match the request verbatim.
/// </summary>
internal sealed class RazerAccessoryHidTransport(string devicePath)
{
    private static readonly TimeSpan ExchangeTimeout = HidFeatureIo.ShortFeature.Timeout;
    private readonly SemaphoreSlim _gate = RazerFeatureTransport.EndpointGate(devicePath);

    public async Task<byte[]> QueryAsync(
        byte[] request,
        Func<byte[], bool> isMatch,
        bool validateStatus,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(isMatch);
        if (request.Length is not (64 or 65 or 91))
        {
            throw new ArgumentException("An accessory feature report must be 64, 65 or 91 bytes.", nameof(request));
        }

        if (!await _gate.WaitAsync(ExchangeTimeout, cancellationToken).ConfigureAwait(false))
            throw new TimeoutException("The accessory channel is still occupied by a pending HID call.");
        try
        {
            RazerFeatureTransport.ThrowIfNativeCallPending(devicePath);
            return await CancellableNativeCall.RunAsync(
                token => QueryCore(request, isMatch, validateStatus, token), ExchangeTimeout,
                cancellationToken, task => RazerFeatureTransport.TrackPendingCall(devicePath, task))
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Sends a feature report that the firmware does not answer (for example the
    /// Interhaptics 51-byte preview frame). The endpoint gate is still held until
    /// the native write finishes or cancellation releases it.
    /// </summary>
    public async Task SendFeatureAsync(byte[] request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Length is not (64 or 65 or 91))
        {
            throw new ArgumentException(
                "An accessory feature report must be 64, 65 or 91 bytes.",
                nameof(request));
        }

        if (!await _gate.WaitAsync(ExchangeTimeout, cancellationToken).ConfigureAwait(false))
            throw new TimeoutException("The accessory channel is still occupied by a pending HID call.");
        try
        {
            RazerFeatureTransport.ThrowIfNativeCallPending(devicePath);
            await CancellableNativeCall.RunAsync(
                token => SendCore(request, token), ExchangeTimeout,
                cancellationToken, task => RazerFeatureTransport.TrackPendingCall(devicePath, task))
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool SendCore(byte[] request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var handle = HidFeatureIo.OpenReadWrite(devicePath, "Could not open the accessory feature channel.");
        cancellationToken.ThrowIfCancellationRequested();
        HidFeatureIo.Write(handle, request, "Accessory feature write failed.");

        return true;
    }

    private byte[] QueryCore(byte[] request, Func<byte[], bool> isMatch,
        bool validateStatus, CancellationToken cancellationToken) =>
        HidFeatureIo.Query(devicePath, request,
            response => isMatch(response) && IsSuccessfulResponse(request, response, validateStatus) ? new(response) : HidReply.ReadAgain,
            "Could not open the accessory feature channel.", "Accessory feature write failed.", "Accessory feature read failed.",
            (error, _) => error ?? "The accessory did not return a matching feature report.", cancellationToken);

    internal static bool IsSuccessfulResponse(byte[] request, byte[] response, bool validateStatus = true) =>
        RazerAccessoryProtocol.AcceptsReply(request, response, validateStatus);
}
