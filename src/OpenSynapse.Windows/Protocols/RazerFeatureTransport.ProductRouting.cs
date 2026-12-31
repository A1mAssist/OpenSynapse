namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    public Task<byte[]> QueryPreparedForProductAsync(
        string devicePath,
        ushort logicalProductId,
        ReadOnlyMemory<byte> request,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        var profile = ReplyProfile(devicePath, logicalProductId, session: false);
        var report = Pipeline.Snapshot(request);
        if (!Replies.ValidPreparedRequest(profile, report))
            throw new ArgumentException("Prepared HID feature request is invalid.", nameof(request));
        return ExecuteAsync(
            devicePath,
            report,
            deviceWait,
            report[0],
            cancellationToken,
            allowRemainingPacketsMismatch,
            logicalProductId);
    }
}
