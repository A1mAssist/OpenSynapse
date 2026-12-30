#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyAudioBleWireData()
    {
        var ap = RazerApBleProtocol.CreateFrame(3, 5, RazerApBleProtocol.VolumeSet, [3, 1, 70]);
        Require(ap.AsSpan().SequenceEqual(new byte[] { 0, 0x63, 0, 5, 0, 3, 0x18, 3, 3, 1, 70, 0x59, 0 }), "AP write frame");
        List<byte> apBuffer = [0xFF, 2, 0x63, 0, 5, 0, 3, 0x18, 3, 3];
        Require(!RazerApBleProtocol.TryTakeResponse(apBuffer, out _), "AP fragmented body");
        apBuffer.AddRange([1, 70, 0x59, 0, 10, 0x63, 0, 0, 0, 0, 7, 0x80]);
        Require(RazerApBleProtocol.TryTakeResponse(apBuffer, out var response) &&
            RazerApBleProtocol.IsReplyForRequest(response, ap) && RazerApBleProtocol.ReadVolume(response.Payload) == 70,
            "AP reply and optional trailer");
        Require(RazerApBleProtocol.TryTakeResponse(apBuffer, out response) &&
            !RazerApBleProtocol.IsReplyForRequest(response, ap) && apBuffer.Count == 0, "AP unsolicited reply");
        Require(RazerApBleProtocol.ReadAnc([0, 1]) == (1, 0) && RazerApBleProtocol.ReadVoicePrompt([0, 1]),
            "AP compact control replies");
        for (var level = 0; level <= 12; level++)
            Require(RazerApBleProtocol.DecodeEqLevel(RazerApBleProtocol.EncodeEqLevel(level)) == level, "AP EQ level");

        Require(RazerAwBleProtocol.CreateBatteryRequest().AsSpan().SequenceEqual(new byte[] { 0x21, 0, 0 }), "AW battery request");
        var aw = RazerAwBleProtocol.CreateWriteRequest(RazerAwBleProtocol.DndSetCommand, 1);
        Require(aw.AsSpan().SequenceEqual(new byte[] { 0xA7, 0, 1, 1 }), "AW DND write");
        var payload = Enumerable.Range(1, 255).Select(value => (byte)value).ToArray();
        var largest = RazerAwBleProtocol.CreateWriteRequest(0x91, payload);
        Require(largest.AsSpan(0, 3).SequenceEqual(new byte[] { 0x91, 0, 255 }) &&
            largest.AsSpan(3).SequenceEqual(payload), "AW maximum one-byte payload size");
        try
        {
            RazerAwBleProtocol.CreateWriteRequest(0x91, new byte[256]);
            throw new InvalidOperationException("AW payload length wrapped to zero");
        }
        catch (ArgumentOutOfRangeException error) when (error.ParamName == "payload") { }
        List<byte> awBuffer = [.. aw, 0x21, 2, 2, 77];
        Require(WindowsRazerAwBleTransport.TryTakeFrame(awBuffer, out var awReply) && awReply.Length == 0, "AW skips request echo");
        Require(!WindowsRazerAwBleTransport.TryTakeFrame(awBuffer, out _), "AW fragmented notification");
        awBuffer.Add(88);
        Require(WindowsRazerAwBleTransport.TryTakeFrame(awBuffer, out awReply) &&
            RazerAwBleProtocol.TryParseBattery(awReply, out var battery) && battery == new RazerAwBatteryState(null, 77, 88),
            "AW pair battery notification");
        Require(RazerAwBleProtocol.TryParseAutoPowerOff([0x2C, 1, 1, 4], out var minutes) && minutes == 45 &&
            !RazerAwBleProtocol.TryParseAutoPowerOff([0x2C, 2, 1, 6], out _), "AW power-off option validation");
        Require(!RazerAwBleProtocol.TryParseBattery([0x21, 0, 1, 99], out _), "AW request is not a reply");
        Require(RazerAwBleProtocol.SidetonePercentToRaw(RazerAwBleProtocol.SidetoneRawToPercent(8)) == 8, "AW sidetone replay");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
