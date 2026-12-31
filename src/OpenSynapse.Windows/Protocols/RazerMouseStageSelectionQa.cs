#if DEBUG
namespace OpenSynapse.Windows.Protocols;

// Encoding a private stage report never grants the caller device-mode ownership.
internal static class RazerMouseStageSelectionQa
{
    internal static void Verify()
    {
        var layout = RazerHidMouseProtocol.StageLayout;
        foreach (var product in new ushort[] { 0x00A6, 0x00E5, 0x00E6 })
        {
            var compact = product != 0x00A6;
            var selection = RazerMouseExtrasWire.Selection(product);
            var read = RazerFeatureReport.CreateRequest(31, selection.Get, [selection.Storage]);
            if (Convert.ToHexString(read, 6, 4) != (compact ? "500B8401" : "50048601"))
                throw new InvalidDataException($"Unexpected stage read command for {product:X4}.");
            var data = Convert.FromHexString((compact ? "" : "01") + "090203019001C2ABCD09032003E81234");
            read[6] = compact ? (byte)0 : (byte)data.Length;
            data.CopyTo(read, 9);
            if (selection.Capture(read.AsSpan(0, 9 + data.Length - 1)) is not null ||
                selection.Capture(read) is not { } table || layout.Step(table, 1, wrap: true) is not 3)
                throw new InvalidDataException($"Invalid stage table handling for {product:X4}.");
            table[layout.ActiveOffset] = 3;
            var payload = selection.Payload(table) ?? throw new InvalidDataException("Missing stage payload.");
            var write = RazerFeatureReport.CreateRequest(31, (byte)payload.Length, selection.Set.Class, selection.Set.Id, payload);
            if (Convert.ToHexString(write, 6, 3 + payload.Length) != (compact
                ? "100B04030202019001C2ABCD08032003E81234" : "11040601030203019001C2ABCD09032003E81234"))
                throw new InvalidDataException($"Unexpected stage write command for {product:X4}.");
        }
    }
}
#endif
