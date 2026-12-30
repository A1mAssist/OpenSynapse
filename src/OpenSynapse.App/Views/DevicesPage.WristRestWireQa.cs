#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Wrist = OpenSynapse.Windows.Protocols.RazerHidWristRestProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyWristRestWireData()
    {
        var device = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x028D)!;
        var request = Wrist.CreateSetColorRequest(device, new(10, 20, 30));
        Check(request.BuilderName == "razer_chroma_extended_matrix_set_custom_frame" &&
            request.Report.SequenceEqual(GoldenFeature(0x1F, "470F030000070013" + string.Concat(Enumerable.Repeat("0A141E", 20)))),
            "BlackWidow V4 Pro wrist row covers columns 0..19 only");
        Check(Wrist.Supports(Matrix(0x028D, 8, 20)) && !Wrist.Supports(Matrix(0x028D, 7, 20)) &&
            !Wrist.Supports(Matrix(0x028D, 8, 19)) && !Wrist.Supports(Matrix(0x02A5, 8, 24)), "Wrist rest matrix and PID bounds");

        RazerHidDeviceDefinition Matrix(ushort pid, byte rows, byte columns) =>
            new(pid, device.DisplayName, device.Category, device.SourceCapabilities, null, [], new(rows, columns), TimeSpan.Zero,
                device.Transactions, device.BuilderArgumentPrefixes, device.DefaultStorage, device.DefaultLedZone, device.CommandSequences);
    }
}
#endif
