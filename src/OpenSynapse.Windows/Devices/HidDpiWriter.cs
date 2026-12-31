using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// The caller owns the exclusive session, the pre-write snapshot and the rollback decision.
internal sealed class HidDpiWriter(
    RazerHidDeviceService service, RazerHidDeviceConnection connection, byte slot,
    Func<bool> connected, Func<byte, CancellationToken, Task<bool>> slotIsActive)
{
    private void CheckConnection(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!connected()) throw new RazerReportMismatchException("DPI connection changed.");
    }

    internal async Task CheckTargetAsync(CancellationToken token)
    {
        CheckConnection(token);
        if (!await slotIsActive(slot, token))
            throw new RazerReportMismatchException("DPI onboard slot changed.");
        CheckConnection(token);
    }

    internal async Task WriteTableAsync(RazerHidDpiStages table, CancellationToken token)
    {
        await CheckTargetAsync(token);
        await service.SetDpiStagesAsync(connection, table, token, slot);
        CheckConnection(token);
        var reported = await service.GetDpiStagesAsync(connection, token, log: false, profileId: slot);
        CheckConnection(token);
        if (!table.Matches(reported))
            throw new RazerReportMismatchException("DPI stage read-back did not match the requested table.");
    }

    internal async Task<(int X, int Y, bool Verified)> WriteLiveAsync((int X, int Y) value, CancellationToken token)
    {
        await CheckTargetAsync(token);
        if (!connection.Definition.SupportsIndependentDpi) value.Y = value.X;
        var reported = await service.SetDpiAsync(connection, value.X, value.Y, token, slot);
        CheckConnection(token);
        if (reported.HasValue && reported != value)
            throw new RazerReportMismatchException($"DPI read-back was {reported}, expected {value}.");
        return (value.X, value.Y, reported.HasValue);
    }
}
