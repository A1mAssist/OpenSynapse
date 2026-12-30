#if DEBUG
using OpenSynapse.Windows.Protocols;
using AudioWire = OpenSynapse.Windows.Protocols.RazerAudioFeatureProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyAudioFeatureWireData()
    {
        const ushort marci = 0x0F66;
        foreach (ushort product in new ushort[] { 0x055A, 0x055C, 0x055E, marci })
        {
            var nommo = product != marci;
            var request = GoldenFeature(0x1F, "0208020003");
            AudioWire.PrepareAudioCommand(product, request);
            AudioWire.PrepareRequest(product, request);
            Check(request[0] == (nommo ? 7 : 16) && request[9] == (nommo ? 1 : 0) &&
                AudioWire.InterfaceEvidenceRank(product, new HashSet<byte> { request[0] }) == 2 &&
                AudioWire.InterfaceEvidenceRank(product, null) == 1 &&
                AudioWire.MatchesInterface(product, 91, 0xFF14, 1) == nommo &&
                AudioWire.MatchesInterface(product, 91, 12, 1), "Feature91 audio endpoint");
            AudioWire.ValidatePreparedRequest(product, request);
            Check(AudioWire.SupportsCommand(product, 8, 7) == nommo &&
                AudioWire.SupportsCommand(product, 8, 4) != nommo &&
                AudioWire.SupportsCommand(product, 22, 0xA5) != nommo &&
                !AudioWire.SupportsCommand(product, 22, 0xFF) &&
                AudioWire.IsSupportedPreset(product, 16) != nommo &&
                AudioWire.IsSupportedPreset(product, 0) == nommo, "Feature91 audio command scope");
        }
        var frame = GoldenFeature(0x1F, "33160E");
        frame[59] = 1;
        frame[60] = 2;
        AudioWire.PrepareAudioCommand(marci, frame);
        AudioWire.PrepareRequest(marci, frame);
        Check(frame[89] == (0x33 ^ 0x16 ^ 0x0E ^ 1) &&
            RazerFeatureTransport.ClassifyResponse(frame, frame, 16, "VID_1532&PID_0F66", marci) == RazerResponseMatch.Matched &&
            AudioWire.WaitFor(marci, TimeSpan.Zero).TotalMilliseconds == 40 &&
            AudioWire.WaitFor(marci, TimeSpan.FromMilliseconds(80)).TotalMilliseconds == 80, "Marci checksum range and delay");
        AudioWire.ValidatePreparedRequest(marci, frame);
        frame[59] ^= 1;
        try { AudioWire.ValidatePreparedRequest(marci, frame); }
        catch (ArgumentException) { return; }
        throw new InvalidOperationException("Marci checksum mismatch accepted.");
    }
}
#endif
