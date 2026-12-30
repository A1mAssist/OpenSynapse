#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using DeathAdder = OpenSynapse.Windows.Protocols.RazerHidDeathAdder35GProtocol;
using LegacyMouse = OpenSynapse.Windows.Protocols.RazerLegacyMouseMappingProtocol;
using Ouroboros = OpenSynapse.Windows.Protocols.RazerOuroborosMappingProtocol;
using Orochi = OpenSynapse.Windows.Protocols.RazerLegacyMouseHardwareProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyLegacyMouseWireData()
    {
        var defaults = RazerHidDeathAdder35GState.Default;
        Check(DeathAdder.RequestType == 0x21 && DeathAdder.Request == 9 && DeathAdder.Value == 16 && DeathAdder.Index == 0 &&
            DeathAdder.Encode(defaults).SequenceEqual(Convert.FromHexString("01010103")), "DeathAdder 3.5G control setup and defaults");
        foreach (var (code, hz) in new (byte, int)[] { (1, 1000), (2, 500), (3, 125) })
            Check(DeathAdder.WithPollingRate(defaults, hz).Poll == code && DeathAdder.Decode([code, 1, 1, 3]).PollingRate == hz, "3.5G poll codes");
        foreach (var (code, dpi) in new (byte, int)[] { (1, 3500), (2, 1800), (3, 900), (4, 450) })
            Check(DeathAdder.WithDpi(defaults, dpi).Dpi == code && DeathAdder.Decode([1, code, 1, 3]).DpiValue == dpi, "3.5G DPI codes");
        Check(DeathAdder.WithPollingRate(defaults, 250).Poll == 2 && DeathAdder.WithDpi(defaults, 1600).Dpi == 1 &&
            DeathAdder.Decode([0, 0, 1, 3]) is { PollingRate: 0, DpiValue: 0 } &&
            DeathAdder.Encode(DeathAdder.WithLed(defaults, RazerHidDeathAdder35GLeds.Logo, false)).SequenceEqual(Convert.FromHexString("01010102")),
            "3.5G legacy fallbacks and independent LEDs");
        Reject<ArgumentException>(() => DeathAdder.Decode([1, 1, 1]));
        Reject<ArgumentOutOfRangeException>(() => DeathAdder.WithLed(defaults, (RazerHidDeathAdder35GLeds)3, true));

        Check(RazerLegacyMouseMappingCatalog.Products.Count == 25 && RazerLegacyMouseMappingCatalog.Products.Sum(p => p.Inputs.Count) == 371,
            "legacy product and source inventory");
        foreach (var product in RazerLegacyMouseMappingCatalog.Products)
        {
            var protocol = LegacyMouse.ForProduct(product.ProductId);
            var snapshot = protocol.EncodeSnapshot([]);
            var original = protocol.DecodeSnapshot(snapshot);
            Check(original.Count == product.Inputs.Count && protocol.EncodeSnapshot(original) == snapshot, "legacy recovery source order");
            foreach (var input in product.Inputs)
            {
                var record = protocol.Source(input.ButtonId);
                var assignment = protocol.DecodeNative(record);
                Check(assignment is not null && assignment.ButtonId == input.ButtonId && assignment.FunctionId == input.DefaultFunctionId &&
                    assignment.Data.SequenceEqual(input.DefaultData), "legacy default decoding");
            }
        }
        Check(LegacyMouse.ForProduct(0x0015).DefaultAssignment(0x43).Data.SequenceEqual(new byte[] { 0, 31 }) &&
            LegacyMouse.ForProduct(0x0036).DefaultAssignment(0x75).Data.SequenceEqual(new byte[] { 0, 94 }) &&
            LegacyMouse.ForProduct(0x0040).DefaultAssignment(0x34).FunctionId == 0xFE &&
            LegacyMouse.ForProduct(0x0039).DefaultAssignment(0x20).Data.Single() == 2, "Naga banks, preserved tilt and Orochi 2013");
        Reject<ArgumentOutOfRangeException>(() => LegacyMouse.ForProduct(0xFFFF));
        Reject<NotSupportedException>(() => Ouroboros.ValidateInput(1, 1));
        Reject<NotSupportedException>(() => LegacyMouse.ForProduct(0x0033).ValidateAssignment(new(1, 0, 6, [5, 3, 32, 3, 32])));
        Reject<NotSupportedException>(() => Ouroboros.ValidateAssignment(new(1, 0, 6, [5, 32, 9, 3, 32])));

        var wheel = Record("32000000010000000F00000008000000");
        var armed = Record("3200000005000000000000002000000000000018");
        Check(Ouroboros.Source(9).SequenceEqual(wheel) && Ouroboros.Armed(0x20).SequenceEqual(armed), "Ouroboros native source and notify bits");
        foreach (var (mode, native) in new (byte, byte)[] { (1,1), (2,2), (6,11), (7,12) })
        {
            var dpi = Record("3200000005000000040000002000000000000018");
            dpi[32] = native;
            Check(Ouroboros.ManagedRecord(new(0x20, 0, 6, [mode])).SequenceEqual(dpi) && Ouroboros.IsManagedRecord(dpi, 0x20) &&
                Ouroboros.DecodeNative(dpi)?.Data.Single() == mode, "rzudd native DPI mapping");
        }
        var nativeButton = Record("32000000010000000100000001000000");
        foreach (var (code, function, value) in new (byte, byte, byte)[] { (4,1,5), (5,1,4), (6,1,9), (7,1,10), (9,6,1), (10,6,2), (11,11,1) })
        {
            nativeButton[32] = code;
            var decoded = Ouroboros.DecodeNative(nativeButton);
            Check(decoded?.FunctionId == function && decoded.Data.Single() == value, "rzudd button native action");
        }
        var key = Record("32000000010000000500000001000000");
        key[32] = 0x4D;
        key[34] = 2;
        key[36] = 4;
        Check(Ouroboros.DecodeNative(key)?.Data.SequenceEqual(new byte[] { 4,79 }) == true, "rzudd extended key");
        key[34] = 3;
        Check(Ouroboros.DecodeNative(key) is null, "rzudd unknown extended flags");
        Check(Ouroboros.ParseInput(Record("32000000050000000D0000802000010000000080")).Single() ==
            new BladeMappingInputEvent(BladeMappingInputKind.MouseButton, 32, false) &&
            Ouroboros.ParseInput(Record("32000000010000000D0000800800000000000040")).Single() ==
            new BladeMappingInputEvent(BladeMappingInputKind.MouseButton, 9, true) &&
            Ouroboros.ParseInput(Record("32000000010000000D0000800800010000000040")).Count == 0 &&
            Ouroboros.ParseInput(Record("33000000010000000D0000800800000000000040")).Count == 0,
            "rzudd break mask only applies to keyboard/DKM; PID must match");
        Reject<InvalidDataException>(() => Ouroboros.ParseInput(new byte[63]));

        var get = Convert.FromHexString("000000000000000003000000220000000002000000000000");
        var set = new byte[32792];
        Convert.FromHexString("0000000000000000030000000100000001000000").CopyTo(set, 0);
        armed.CopyTo(set, 20);
        var reply = new byte[12 + 64];
        reply[8] = 1;
        armed.CopyTo(reply, 12);
        Check(Ouroboros.GetMappingsRequest().SequenceEqual(get) && Ouroboros.SetMappingsRequest([armed]).SequenceEqual(set) &&
            Ouroboros.ParseMappings(reply).Single().SequenceEqual(armed), "rzudd table framing");
        Reject<ArgumentException>(() => Ouroboros.SetMappingsRequest([]));
        Reject<ArgumentException>(() => Ouroboros.SetMappingsRequest(Enumerable.Repeat(armed, 513).ToArray()));
        Reject<InvalidDataException>(() => Ouroboros.ParseMappings(reply[..^1]));
        Reject<InvalidDataException>(() => Ouroboros.Find([armed, armed], 32));
        Reject<ArgumentException>(() => Ouroboros.EncodeOwnedMappings([armed, armed]));
        Reject<ArgumentException>(() => Ouroboros.DecodeOwnedMappings(Convert.ToBase64String(wheel)));
        var own = Ouroboros.DecodeOwnedMappings(Ouroboros.EncodeOwnedMappings([armed]));
        var initial = Ouroboros.Source(32);
        Check(Ouroboros.Table.SelectRestoreRecords([initial], [armed], null, own).Single().SequenceEqual(initial) &&
            Ouroboros.Table.SelectRestoreRecords([initial], [initial], null, own).Count == 0, "release only exact owned mappings");
        var calls = 0;
        var driver = new RazerOuroborosMappingControl(new(1, 0x32), (_, request, capacity, code) =>
        {
            var writing = calls++ % 2 == 0;
            Check(code == 0x88883004 && capacity == (writing ? 16 : 32784) && request.SequenceEqual(writing ? set : get),
                "legacy driver request and readback capacity");
            return writing ? new byte[16] : reply;
        });
        driver.Set([armed]);
        reply[44] = 1;
        Reject<IOException>(() => driver.Set([armed]));
        Check(calls == 4, "legacy driver requires readback");
        reply[3] = 0x80;
        Reject<IOException>(() => Ouroboros.ParseMappings(reply));

        var orochi = LegacyMouse.ForProduct(0x13);
        var data = Enumerable.Repeat((byte)0xAA, 72).ToArray();
        data[0] = 3;
        var before = new RazerLegacyMouseHardwareSnapshot(0x13, 3, data);
        var plan = Orochi.Prepare(before, orochi.ButtonIds.Select(id => orochi.Armed(id)).ToArray());
        Orochi.ValidatePlan(plan);
        var expected = data.ToArray();
        Convert.FromHexString("AA010000AA020000AA030000AA040000AA050000AA318800AA318700AA080000AA090000").CopyTo(expected, 20);
        Check(plan.After.Data.SequenceEqual(expected) && plan.Before.Data.SequenceEqual(data) && Orochi.Field(0x14, 4) == (36, 4) &&
            Orochi.SourceForButton(0x13, 9) == 8 && Orochi.Field(0x13, 32) == (44, 4), "Orochi row swaps and immutable source byte");
        var saved = Orochi.EncodeSnapshot(before);
        Check(Convert.FromBase64String(saved).AsSpan(0, 4).SequenceEqual(Convert.FromHexString("01130003")) &&
            Orochi.DecodeSnapshot(saved).Data.SequenceEqual(data), "Orochi v1 recovery snapshot");
        Reject<ArgumentException>(() => Orochi.Prepare(before, [orochi.Armed(1), orochi.Armed(1)]));
        Reject<ArgumentException>(() => Orochi.Prepare(before, [armed]));
        Reject<ArgumentException>(() => Orochi.Prepare(before, [orochi.Source(1, 0, 1)]));
        Reject<ArgumentException>(() => Orochi.ValidateRecovery(before, plan.After, [1, 1]));
        Reject<ArgumentException>(() => Orochi.Validate(before with { ProductId = 0x39 }));
        var altered = expected.ToArray();
        altered[20] ^= 1;
        Reject<ArgumentException>(() => Orochi.ValidatePlan(plan with { After = plan.After with { Data = altered } }));
        Reject<ArgumentException>(() => Orochi.ValidatePlan(plan with { Sources = [1] }));

        static byte[] Record(string prefix)
        {
            var bytes = new byte[64];
            Convert.FromHexString(prefix).CopyTo(bytes, 0);
            return bytes;
        }
        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            Check(false, $"Legacy mouse accepted invalid data; expected {typeof(T).Name}");
        }
    }
}
#endif
