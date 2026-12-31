using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerDockState(
    bool DockSync,
    bool ChargingEffect,
    bool HasDockSync,
    bool HasChargingEffect,
    string? Error);

/// <summary>
/// Mouse Dock V2 Pro's switches; dock sync carries profile/LED selectors in the payload.
/// </summary>
internal static class RazerDockAccessoryProtocol
{
    internal const ushort ProductId = 0x00F1;
    private static readonly PackJson Layout = RazerAccessoryWire.Data["dock"].Object("transactionPrefix", "transactionCount",
        "profile", "led", "syncFields", "chargingField", "sync", "setSync", "charging", "setCharging");
    private static readonly HidFeatureCommand Sync = HidFeatureCommand.Parse(Layout["sync"]), SetSync = HidFeatureCommand.Parse(Layout["setSync"]),
        Charging = HidFeatureCommand.Parse(Layout["charging"]), SetCharging = HidFeatureCommand.Parse(Layout["setCharging"]);
    private static readonly int[] SyncFields = RazerAccessoryWire.Fields(Layout["syncFields"], 3, Sync.Size);
    private static readonly int[] ChargingFields = [Layout["chargingField"].Integer(0, Charging.Size - 1)];
    private static readonly byte Prefix = Layout["transactionPrefix"].Byte();
    private static readonly uint Count = (uint)Layout["transactionCount"].Integer(1, 256 - Prefix);
    internal static readonly byte Profile = Layout["profile"].Byte(), Led = Layout["led"].Byte();

    static RazerDockAccessoryProtocol()
    {
        if (SetSync.Size != Sync.Size || SetCharging.Size != Charging.Size ||
            Enumerable.Range(0, (int)Count).Any(i => (Prefix & i) != 0))
            throw Layout.Error("invalid-dock-layout");
    }

    internal static byte Transaction(int index) => (byte)(Prefix | (unchecked((uint)index) % Count));

    internal static byte[] CreateGetDockSync(byte profileId, byte ledId, byte transactionId) =>
        RazerAccessoryWire.Encode(transactionId, Sync, SyncFields, [profileId, ledId]);

    internal static byte[] CreateSetDockSync(byte profileId, byte ledId, bool enabled, byte transactionId) =>
        RazerAccessoryWire.Encode(transactionId, SetSync, SyncFields, [profileId, ledId, enabled ? (byte)1 : (byte)0]);

    // Charging is global: unlike sync, neither profile nor LED is sent.
    internal static byte[] CreateGetChargingEffect(byte profileId, byte transactionId) =>
        RazerFeatureReport.CreateRequest(transactionId, Charging);

    internal static byte[] CreateSetChargingEffect(byte profileId, bool enabled, byte transactionId) =>
        RazerAccessoryWire.Encode(transactionId, SetCharging, ChargingFields, [enabled ? (byte)1 : (byte)0]);

    internal static bool ReadDockSync(byte[] response, byte profileId = 0, byte ledId = 0)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < Sync.Size || data[SyncFields[0]] != profileId || data[SyncFields[1]] != ledId)
            throw new InvalidDataException("Dock sync response has invalid selectors or length.");
        return data[SyncFields[2]] != 0;
    }

    internal static bool ReadEnabled(byte[] response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length < Charging.Size) throw new InvalidDataException("Dock charging-effect response is empty.");
        return data[ChargingFields[0]] != 0;
    }
}
