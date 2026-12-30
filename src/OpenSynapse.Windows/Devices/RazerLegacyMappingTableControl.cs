using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerLegacyMappingTableControl(RazerRzUddTransport transport, RazerLegacyMappingTableProtocol protocol)
{
    internal IReadOnlyList<byte[]> Read() => RazerLegacyMappingTableProtocol.ParseMappings(transport.Control(
        RazerLegacyMappingTableProtocol.GetMappingsRequest(), RazerLegacyMappingTableProtocol.GetReplyLength, "Legacy mapping"));

    internal void Set(IReadOnlyList<byte[]> records)
    {
        if (records.Count == 0) return;
        _ = transport.Control(RazerLegacyMappingTableProtocol.SetMappingsRequest(records), RazerLegacyMappingTableProtocol.SetReplyLength, "Legacy mapping");
        protocol.VerifyReadback(records, Read());
    }

    internal void Restore(IReadOnlyList<byte[]> originals, IReadOnlyCollection<byte>? sources, IReadOnlyList<byte[]>? expectedInstalled)
    {
        if (expectedInstalled is { Count: 0 }) return;
        Set(protocol.SelectRestoreRecords(originals, Read(), sources, expectedInstalled));
    }
}
