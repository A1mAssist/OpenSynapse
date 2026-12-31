#if DEBUG
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.DevicePacks;
using static OpenSynapse.Windows.DevicePacks.UsbPackMouse;

namespace OpenSynapse.App;

internal static class GloriousModelDProtocolQa
{
    internal static readonly PackMatch Target = new("usb-hid", null, 0x258A, 0x0033, 0xFF00, 1, 520, 4, 1);
    internal static readonly PackDpiRange DpiRange = new(1, 6, 100, 12000, 100, true);

    // Synthetic USB response: 500 Hz, active ordinal 3 of 6. Rows 3 and 4 have equal DPI.
    internal static byte[] Baseline()
    {
        var baseline = new byte[520];
        byte[] prefix = [4, 17, 0, 0, 0, 0, 0, 0, 0, 6, 3, 0x36, 0xC0, 3, 7, 11, 11, 31, 63];
        prefix.CopyTo(baseline, 0);
        baseline[86] = 0xA5;
        return baseline;
    }

    internal static void Run()
    {
        var caps = new PackCapabilities(PackBatteryUnit.None, DpiRange, PackStageSwitch.None, true, []);
        var pack = new DevicePack("qa", "D", new(1, 0, 0), "sinowealth.model-d", 1, [Target], caps);
        Check(Supports(pack, Target) && Supports(pack with { Capabilities = caps with { Stages = null } }, Target));
        Check(!Supports(pack with { ProtocolMajor = 2 }, Target));
        foreach (var match in new[] { Target with { VendorId = 0x1532 }, Target with { ProductId = 0x0036 },
                    Target with { ReportId = 5 }, Target with { InterfaceNumber = null }, Target with { Usage = 2 },
                    Target with { FeatureReportLength = 519 } })
            Check(!Supports(pack with { Matches = [match] }, match));
        foreach (var unsupported in new[] { caps with { BatteryUnit = PackBatteryUnit.Percent }, caps with { BatteryUnit = PackBatteryUnit.Level },
                    caps with { StageSwitch = PackStageSwitch.WriteTable },
                    caps with { StageSwitch = PackStageSwitch.DedicatedCommand },
                    caps with { CurrentDpi = new(100, 12000, 100, true) },
                    caps with { PollingRates = [125] }, caps with { Stages = DpiRange with { MaxDpi = 16000 } },
                    caps with { Stages = DpiRange with { StepDpi = 50 } } })
            Check(!Supports(pack with { Capabilities = unsupported }, Target));

        var profile = UsbFeatureProfile.Find(pack, Target)!;
        Check(profile.Revision == 0x0108 && profile.Limits.Stages == DpiRange && profile.Limits.PollingRate);
        void Firmware(byte[] reply) => profile.Identify((request, reportId) =>
        {
            Check(request is [5, 1, 0, 0, 0, 0] && reportId == 5);
            return reply;
        });
        Firmware([5, 1, 86, 49, 48, 50]);
        Reject(() => Firmware([5, 1, 86, 49, 48, 51]), "firmware.version");
        Reject(() => Firmware([5, 2, 86, 49, 48, 50]), "firmware.header");
        Reject(() => profile.ReadState(caps, (request, _) => request[1] == 2
            ? [5, 2, 2, 0, 0, 0] : throw new InvalidOperationException("Wrong slot must stop before configuration")), "profile.slot");
        Reject(() => profile.ReadState(caps, (_, _) => [5, 2, 1]), "profile.length");

        (PackStageTable? Stages, int? PollingRate) DecodeConfiguration(byte[] data, PackCapabilities declared)
        {
            var step = 0;
            var state = profile.ReadState(declared, (request, id) =>
            {
                if (++step == 1)
                {
                    Check(id == 5 && request is [5, 2, 0, 0, 0, 0]);
                    return [5, 2, 1, 0, 0, 0];
                }
                Check(step == 2 && id == Target.ReportId && request is [5, 17, 0, 0, 0, 0]);
                request[1] ^= 255; // The next read must start from the immutable template.
                return data;
            });
            Check(step == 2);
            return (state.Stages, state.PollingRate);
        }

        var baseline = Baseline();
        var (table, hz) = DecodeConfiguration(baseline, caps);
        Check(hz == 500 && table?.ActiveStage == 3 && table.Stages[5].X == 6400);
        Check(DecodeConfiguration(baseline[..131], caps).Stages?.ActiveStage == 3);
        Reject(() => DecodeConfiguration(baseline[..130], caps));
        Reject(() => profile.EncodeOffline(baseline[..131]));
        var sparse = (byte[])baseline.Clone();
        (sparse[10], sparse[11], sparse[12]) = (0x84, 0x22, 0xFA);
        var (xy, rate) = DecodeConfiguration(sparse, caps);
        Check(rate == 1000 && xy?.ActiveStage == 2 && xy.Stages[1] is { Number: 2, X: 3200, Y: 6400 });
        Check(DecodeConfiguration(sparse, caps with { Stages = DpiRange with { IndependentAxes = false } }).Stages is null);
        sparse[10] = 0x85;
        Check(DecodeConfiguration(sparse, caps) is { Stages: not null, PollingRate: null });
        Reject(() => DecodeConfiguration(sparse, caps with { Stages = null }));
        var tooManyEnabled = (byte[])baseline.Clone();
        tooManyEnabled[12] = 0x80;
        Check(DecodeConfiguration(tooManyEnabled, caps) is { Stages: null, PollingRate: 500 });
        var narrow = caps with { Stages = DpiRange with { MaxDpi = 3200 } };
        Check(DecodeConfiguration(baseline, narrow) is { Stages: null, PollingRate: 500 });
        Reject(() => DecodeConfiguration(baseline[1..], caps));
        foreach (var (index, invalid) in new[] { (0, 5), (1, 18), (3, 123), (9, 8), (11, 0x76), (12, 0xC1), (13, 120) })
        {
            var bad = (byte[])baseline.Clone();
            bad[index] = (byte)invalid;
            Reject(() => DecodeConfiguration(bad, caps with { PollingRate = false }));
        }

        var expected = (byte[])baseline.Clone();
        expected[3] = 123;
        Check(profile.EncodeOffline(baseline).SequenceEqual(expected));
        expected[11] = 0x46;
        Check(profile.EncodeOffline(baseline, stage: 4).SequenceEqual(expected));
        var readback = (byte[])baseline.Clone();
        readback[11] = 0x46;
        Check(DecodeConfiguration(readback, caps).Stages?.ActiveStage == 4);
        expected[11] = 0x36;
        expected[10] = 4;
        Check(profile.EncodeOffline(baseline, hz: 1000).SequenceEqual(expected));
        expected[10] = 3;
        (expected[53], expected[57], expected[58], expected[59]) = (2, 0x12, 0x56, 0x34);
        Check(profile.EncodeOffline(baseline, color: (0x12, 0x34, 0x56)).SequenceEqual(expected));
        Check(baseline[3] == 0 && baseline[11] == 0x36 && baseline[53] == 0);
    }

    private static void Check(bool result)
    {
        if (!result) throw new InvalidOperationException("Model D protocol regression");
    }

    private static void Reject(Action action, string? reason = null)
    {
        try { action(); }
        catch (InvalidDataException error) when (reason is null || error.Message == reason) { return; }
        throw new InvalidOperationException("Invalid Model D response accepted");
    }
}
#endif
