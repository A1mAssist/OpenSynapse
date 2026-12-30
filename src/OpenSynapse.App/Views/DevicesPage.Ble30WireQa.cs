#if DEBUG
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyBle30WireData()
    {
        Check(RazerBleProtocol30.ServiceUuid == new Guid("52401523-f97c-7f90-0e7f-6c6f4e36db1c") &&
            RazerBleProtocol30.WriteCharacteristicUuid == new Guid("52401524-f97c-7f90-0e7f-6c6f4e36db1c") &&
            RazerBleProtocol30.NotifyCharacteristicUuid == new Guid("52401525-f97c-7f90-0e7f-6c6f4e36db1c"), "BLE 30 GATT endpoints");
        CheckBle30Bytes(RazerBleProtocol30.CreateSetTimeToDim(31, new(true, 0x1234, 19), 5, 7),
            "1F040000050A050701341213", "nonzero header parameters and 16-bit seconds");
        CheckBle30Bytes(RazerBleProtocol30.CreateGetRegionIds(1), "0100000010800001", "default command parameter");
        RejectBle30<ArgumentOutOfRangeException>(() => RazerBleProtocol30.CreateFrame(32, 1, 2), "transaction beyond 31");
        RejectBle30<ArgumentOutOfRangeException>(() => RazerBleProtocol30.CreateFrame(1, 1, 2, payload: new byte[255]), "255-byte request payload");

        VerifyBle30ReplyHeaders();
        VerifyBle30DpiAndLighting();
        VerifyBle30Mappings();
    }

    private static void VerifyBle30ReplyHeaders()
    {
        var longReply = Ble30Reply("0702000001850002000000000000000000000000A5B6");
        var shortReply = Ble30Reply("0702000001850002A5B6");
        var zeroLengthReply = Ble30Reply("0700000001850002000000000000000000000000A5B6");
        Check(longReply is {HeaderLength: 20, TransactionId: 7, CommandClass: 1, CommandId: 0x85, IsSuccess: true} &&
            shortReply.HeaderLength == 8 && zeroLengthReply.HeaderLength == 20 &&
            longReply.Payload.SequenceEqual(Convert.FromHexString("A5B6")) && shortReply.Payload.SequenceEqual(longReply.Payload) &&
            zeroLengthReply.Payload.SequenceEqual(longReply.Payload), "BLE 30 standard, compact and undeclared-length responses");
        Check(Ble30Reply("0700000001850005").IsUnsupported && Ble30Reply("0700000001850009").IsUnsupported &&
            !Ble30Reply("0700000001850003").IsUnsupported, "BLE 30 unsupported response status codes");
        RejectBle30<InvalidOperationException>(() => Ble30Reply("0703000001850002000000000000000000000000A5B6"), "mismatched reply length");
        RejectBle30<InvalidOperationException>(() => Ble30Reply("07020000018500"), "truncated reply header");
    }

    private static void VerifyBle30DpiAndLighting()
    {
        RazerBleDpiStage[] stages = [new(1, 800, 900, 0x1234), new(2, 1600, 1700, 0x5678)];
        CheckBle30Bytes(RazerBleProtocol30.CreateSetDpiStages(9, 3, new(2, stages)),
            "091100000B040300020200200384033412014006A406785600", "DPI SET zero-based records and retained trailer");
        var dpi = RazerBleProtocol30.ReadDpiStages(Ble30Reply("091000000B840002020201200384033412024006A4067856"));
        Check(dpi.ActiveStage == 2 && dpi.Stages.SequenceEqual(stages), "BLE 30 DPI GET one-based stage records and Z values");
        RejectBle30<InvalidOperationException>(() => RazerBleProtocol30.ReadDpiStages(
            Ble30Reply("091000000B840002020200200384033412024006A4067856")), "DPI GET zero-based start");

        RazerBleSnapTapPair[] pairs = [new(4, 7, 2)];
        CheckBle30Bytes(RazerBleProtocol30.CreateSetSnapTap(2, 5, true, pairs),
            "02100000070A050001010407020000000000000000000000", "Snap Tap padded 16-byte SET");
        var snapTap = RazerBleProtocol30.ReadSnapTap(Ble30Reply("02060000078A0002050101040702"));
        Check(snapTap.ProfileId == 5 && snapTap.Enabled && snapTap.Pairs.SequenceEqual(pairs), "BLE 30 Snap Tap reply layout");

        byte[] colors = [0xFE, 0x30, 0x07, 0x21, 0x14, 0xCC];
        CheckBle30Bytes(RazerBleProtocol30.CreateSetEffect(5, 2, 6, RazerBleLightingEffect.Breathing, 3, 4, colors),
            "050A00001003020602030402FE30072114CC", "Chroma SET with two RGB triples");
        var effect = RazerBleProtocol30.ReadEffect(Ble30Reply("050A00001083000202030402FE30072114CC"), 6);
        Check(effect is {RegionId: 6, EffectId: 2, Direction: 3, Rate: 4} && effect.Colors.SequenceEqual(colors),
            "BLE 30 Chroma reply with two RGB triples");
    }

    private static void VerifyBle30Mappings()
    {
        byte[] data = [0xAA, 0xBB];
        CheckBle30Bytes(RazerBleProtocol30.CreateSetButtonAssignment(4, 2, 5, 1, 0x11, data),
            "04070000080402050205011102AABB", "mouse mapping SET");
        var mouse = RazerBleProtocol30.ReadButtonAssignment(Ble30Reply("040A00000884000205300711010270AA71BB"), 1);
        Check(mouse is {ButtonId: 5, Mode: 1, FunctionId: 0x11} && mouse.Data.SequenceEqual(data),
            "BLE 30 alternate mouse layer and strided response data");
        RejectBle30<InvalidOperationException>(() => RazerBleProtocol30.ReadButtonAssignment(
            Ble30Reply("040900000884000205300711010270AA71"), 1), "truncated mouse mapping");
        RejectBle30<InvalidOperationException>(() => RazerBleProtocol30.ReadButtonAssignment(
            Ble30Reply("040A00000885000205300711010270AA71BB"), 1), "wrong mouse mapping command echo");

        CheckBle30Bytes(RazerBleProtocol30.CreateSetKeyAssignment(4, 2, 5, 0, 0x11, data),
            "040300000701020511AABB", "normal-layer keyboard mapping SET");
        var key = RazerBleProtocol30.ReadKeyAssignment(Ble30Reply("04040000078100020011AABB"), 5, 0);
        Check(key is {ButtonId: 5, Mode: 0, FunctionId: 0x11} && key.Data.SequenceEqual(data),
            "BLE 30 keyboard mapping reply uses the requested key");
        RejectBle30<InvalidOperationException>(() => RazerBleProtocol30.ReadKeyAssignment(
            Ble30Reply("04040000078100020111AABB"), 5, 0), "wrong keyboard mapping mode echo");
        RejectBle30<InvalidOperationException>(() => RazerBleProtocol30.ReadKeyAssignment(
            Ble30Reply("040100000781000200"), 5, 0), "truncated keyboard mapping");
        RejectBle30<NotSupportedException>(() => RazerBleProtocol30.CreateGetKeyAssignment(4, 2, 5, 1), "unverified alternate keyboard layer");
    }

    private static RazerBleResponse Ble30Reply(string hex) => RazerBleProtocol30.ParseResponse(Convert.FromHexString(hex));

    private static void CheckBle30Bytes(byte[] actual, string expected, string description) =>
        Check(actual.SequenceEqual(Convert.FromHexString(expected)), $"BLE 30 {description}: {Convert.ToHexString(actual)}");

    private static void RejectBle30<TException>(Action action, string description) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"BLE 30 accepted {description}.");
    }
}
#endif
