#if DEBUG
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.DevicePacks;

// Only the isolated QA runner constructs this endpoint. Slot and persistence model the simulated device.
internal sealed class ReportReplayMouse(DeclarativeHidProtocol protocol, Func<byte[], byte[]> exchange) : IPackDpiWriter
{
    internal static PackEndpoint Endpoint(DevicePack pack, string instance, Func<byte[], byte[]> exchange)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")) ||
            pack.Matches is not [{ Transport: "fixture" }] || !pack.Capabilities.EncodeCurrentDpi ||
            pack.OfflineProtocol is not DeclarativeHidProtocol { CanReplayDpiWrite: true } protocol) throw new InvalidOperationException("report-replay fixture required");
        return FixtureMouse.Endpoint(pack.Name, instance) with { Open = () => new ReportReplayMouse(protocol, exchange) };
    }

    private byte[] Exchange(byte[] frame, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return exchange(frame);
    }

    public Task<PackMouseState> ReadAsync(CancellationToken token) =>
        Task.Run(() => protocol.Replay(frame => Exchange(frame, token)) with { Slot = 1 }, token);

    public Task<bool> SetDpiAsync(int x, int y, CancellationToken token) => Task.Run(() =>
    {
        protocol.ReplayDpiWrite(frame => Exchange(frame, token), x, y);
        return true;
    }, token);

    public void Dispose() { }
}
#endif
