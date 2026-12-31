#if DEBUG
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyMatrixWireData()
    {
        const string standardRow = "razer_chroma_standard_matrix_set_custom_frame";
        const string extendedRow = "razer_chroma_extended_matrix_set_custom_frame";
        const string standard = "razer_chroma_standard_matrix_effect_";
        const string extended = "razer_chroma_extended_matrix_effect_";
        const string mouse = "razer_chroma_mouse_extended_matrix_effect_";
        RazerHidColor[] colors = [new(0x10, 0x20, 0x30), new(0x41, 0x52, 0x63)];
        var legacy = Matrix(1, standardRow, extendedRow, extendedRow + "2", standard + "custom_frame",
            standard + "starlight_dual", standard + "reactive");
        var full = Matrix(1, extendedRow, extended + "custom_frame", extended + "wave", extended + "wheel",
            extended + "breathing_dual");
        var sized = Matrix(0x02A5, extendedRow, extended + "custom_frame", extended + "static",
            "razer_chroma_extended_matrix_get_brightness", "razer_chroma_extended_matrix_brightness");
        var frame2 = Matrix(1, extendedRow, extendedRow + "2");
        var mouseDevice = Matrix(1, mouse + "breathing_single");
        Row(legacy, standardRow, "46030BFF020304102030415263");
        Row(full, extendedRow, "470F030000020304102030415263");
        Row(sized, extendedRow, "0B0F030000020304102030415263");
        Row(frame2, extendedRow + "2", "0B0F030000020304102030415263");
        var maximum = new RazerHidColor[25];
        maximum[^1] = colors[1];
        Verify(RazerHidLightingProtocol.SetCustomRow(legacy, 0, 0, maximum).Report, 0x33,
            "46030BFF000018" + new string('0', 144) + "415263");
        Verify(RazerHidLightingProtocol.SetCustomRow(full, 0, 0, maximum).Report, 0x33,
            "470F030000000018" + new string('0', 144) + "415263");

        Effect(legacy, RazerHidLightingEffect.Custom, "02030A0501");
        Effect(full, RazerHidLightingEffect.Custom, "0C0F02000008000000000000000000");
        Effect(sized, RazerHidLightingEffect.Custom, "060F02000008000000");
        Effect(legacy, RazerHidLightingEffect.StarlightDual, "01030A190203102030415263");
        Effect(legacy, RazerHidLightingEffect.Reactive, "05030A0200102030");
        Effect(full, RazerHidLightingEffect.Wave, "060F02010504032800");
        Effect(full, RazerHidLightingEffect.Wheel, "060F0201050C010000");
        Effect(full, RazerHidLightingEffect.BreathingDual, "0C0F02010502020002102030415263");
        Effect(sized, RazerHidLightingEffect.Static, "090F02010001000001102030");
        Effect(mouseDevice, RazerHidLightingEffect.BreathingSingle, "0A030D01050301102030000000");
        Verify(RazerHidLightingProtocol.GetBrightness(sized, null, null).Report, 0x33, "030F840105");
        Verify(RazerHidLightingProtocol.SetBrightness(sized, null, null, 0x82).Report, 0x33, "030F04010082");
        Check(RazerHidLightingProtocol.RequiresCustomFrameLatch(legacy) && !RazerHidLightingProtocol.RequiresCustomFrameLatch(full) &&
            RazerHidLightingProtocol.UsesSoftwareBrightness(0x00AA) && !RazerHidLightingProtocol.UsesSoftwareBrightness(0x02A5),
            "row precedence and independent software brightness policy");
        var options = Matrix(1, standard + "static", extended + "static", mouse + "static");
        var common = options.WithCapabilitiesAndTransactions(new HashSet<string> { "set_static_effect" }, options.Transactions);
        var setting = new RazerHidLightingSettings(RazerHidLightingEffect.Static, Primary: colors[0]);
        Check(RazerHidLightingProtocol.CreateEffect(common, setting).BuilderName == standard + "static", "default family priority");
        var pair = common.WithCapabilitiesAndTransactions(common.SourceCapabilities,
            common.Transactions.Where(x => x.Key != standard + "static").ToDictionary());
        Check(RazerHidLightingProtocol.CreateEffect(pair, setting).BuilderName == mouse + "static", "second family priority");
        Unsupported(() => RazerHidLightingProtocol.CreateEffect(pair, setting with { Zone = RazerHidLedZone.Backlight }));
        Unsupported(() => RazerHidLightingProtocol.CreateEffect(options, setting));
        Unsupported(() => RazerHidLightingProtocol.CreateEffect(full, new(RazerHidLightingEffect.Custom, Zone: RazerHidLedZone.Logo)));
        Unsupported(() => RazerHidLightingProtocol.CreateEffect(legacy, new(RazerHidLightingEffect.Custom, Storage: RazerHidStorage.Temporary)));
        const string led = "razer_chroma_standard_set_led_";
        var classic = Matrix(1, led + "state", led + "rgb", led + "effect");
        classic = classic.WithCapabilitiesAndTransactions(common.SourceCapabilities, classic.Transactions);
        var steps = RazerHidLightingProtocol.CreateEffectRequests(classic, setting with { Brightness = 0 });
        Check(steps.Count == 3, "classic state/color/effect sequence");
        Verify(steps[0].Report, 0x33, "030300010501");
        Verify(steps[1].Report, 0x33, "0503010105102030");
        Verify(steps[2].Report, 0x33, "030302010500");
        Unsupported(() => RazerHidLightingProtocol.CreateEffectRequests(classic, setting with { Zone = RazerHidLedZone.Logo }));
        Verify(LeviathanV2XProtocol.CreateSetCustomFrame(2, 10, 1, 4, [10, 20, 30]), 0, "080F03020A0104040A141E");
        Verify(LeviathanV2XProtocol.CreateEffect(10, RazerHidLightingEffect.Custom, 1, default, default), 0, "060F02000A08000000");
        Verify(LeviathanV2XProtocol.CreateSetEffect(2, 10, 5, 1, 3, [10, 20, 30]), 0, "090F02020A050103010A141E");
        Verify(RazerLegacyChromaProtocol.SetMatrixEffect(0x12, RazerChromaEffect.Breathing, [1, 2, 3], 7),
            0x12, "05030A0307010203");

        RazerRgb[] pixels = [new(1, 2, 3), new(4, 5, 6), new(7, 8, 9), new(10, 11, 12)];
        var reports = BladeLightingProtocol.CreateMatrixFrameRequests(pixels, 2, 2);
        Check(reports.Length == 3, "Blade two rows and latch");
        Verify(reports[0], 1, "0A030BFF000001010203040506");
        Verify(reports[1], 2, "0A030BFF0100010708090A0B0C");
        Verify(reports[2], 3, "02030A0500");
        byte transaction = 12;
        var blade2 = BladeLightingLedMatrixBladeProtocol.CreateMatrixFrameRequests(pixels, 2, 2, () => transaction++);
        Check(transaction == 15 && blade2.Length == 3, "Blade2 transaction sequence");
        for (var i = 0; i < reports.Length; i++)
        {
            reports[i][2] = (byte)(12 + i);
            Check(reports[i].SequenceEqual(blade2[i]), $"Blade2 frame request {i}");
        }
        Verify(BladeLightingProtocol.CreateLightingEngineGateRequest(0xFF), 0xFF, "060F02000008000000");
        Verify(BladeLightingProtocol.CreateReactiveRequest(4, pixels[0]), 0xFF, "05030A0204010203");
        Verify(BladeLightingLedMatrixBladeProtocol.CreateReactiveRequest(4, 2, pixels[0]), 4, "05030A0202010203");
        var starlight = BladeLightingProtocol.CreateStarlightSingleRequest(2, pixels[0]);
        Verify(starlight, 0xFF, "09030A190102010203000000");
        BladeLightingProtocol.ValidatePreparedStarlightRequest(starlight);
        var route = BladeWire.Matrix.Describe(starlight);
        Check(route is { Transaction: 255, Prepared: true, ReplayOnMismatch: true } &&
            route.Arguments.Span.SequenceEqual(starlight.AsSpan(9, 9)) &&
            BladeWire.Matrix.Wait == TimeSpan.FromMilliseconds(1) && BladeWire.Matrix.ReplayDelay == TimeSpan.FromMilliseconds(25),
            "Blade prepared effect and replay timing");
        Check(reports.All(frame => BladeWire.Matrix.Describe(frame) is { Prepared: false, ReplayOnMismatch: true }) &&
            BladeWire.Matrix.Describe(RazerFeatureReport.CreateRequest(1, 1, 3, 10, [25])) is { Prepared: false, ReplayOnMismatch: true } &&
            BladeWire.Matrix.Describe(RazerFeatureReport.CreateRequest(1, 9, 3, 10, [24])) is { Prepared: false, ReplayOnMismatch: true } &&
            !BladeWire.Matrix.Describe(BladeLightingProtocol.CreateLightingEngineGateRequest(1)).ReplayOnMismatch &&
            !BladeWire.Matrix.Describe(BladeDeviceModeProtocol.CreateSetSoftwareRequest(1)).ReplayOnMismatch,
            "Blade reopens only for matrix rows or effects; only full Starlight uses a prepared request");
        Check(BladeLightingProtocol.CreateCustomFrameEffectRequest(30)[2] == 30, "Blade last valid transaction");
        Check(!BladeWire.Matrix.HasBrightness([0, 0, 0, 0, 0, 0, 1]) && BladeWire.Matrix.HasBrightness([0, 0, 0, 0, 0, 0, 2]),
            "Blade path probe brightness minimum");
        Reject(() => RazerHidLightingProtocol.SetCustomRow(full, 3, 0, colors));
        Reject(() => RazerHidLightingProtocol.SetCustomRow(full, 0, 24, colors));
        Reject(() => RazerHidLightingProtocol.SetCustomRow(full, 0, 0, new RazerHidColor[26]));
        Reject(() => LeviathanV2XProtocol.CreateSetCustomFrame(0, 10, 0, 0, [1, 2]));
        Reject(() => BladeLightingProtocol.CreateMatrixFrameRequests(pixels, 2, 3));
        Reject(() => BladeLightingProtocol.CreateMatrixRowRequest(31, 0, 0, pixels));
        Reject(() => BladeLightingProtocol.CreateMatrixRowRequest(1, 0, 15, pixels));

        static RazerHidDeviceDefinition Matrix(ushort product, params string[] builders) =>
            new(product, "Matrix QA", DeviceCategory.Keyboard, new HashSet<string> { "set_custom_effect" }, null,
                [], new(3, 25), TimeSpan.Zero, builders.ToDictionary(builder => builder, _ => (byte)0x33),
                builders.ToDictionary(builder => builder, _ => (IReadOnlyList<ReadOnlyMemory<byte>>)[new byte[] { 1, 5 }]),
                RazerHidStorage.Persistent, RazerHidLedZone.Backlight, new Dictionary<string, IReadOnlyList<RazerHidCommandStep>>(),
                waveAxis: RazerWaveDirectionAxis.UpDown);

        void Row(RazerHidDeviceDefinition device, string builder, string wire)
        {
            var request = RazerHidLightingProtocol.SetCustomRow(device, 2, 3, colors);
            Check(request.BuilderName == builder, builder);
            Verify(request.Report, 0x33, wire);
        }

        void Effect(RazerHidDeviceDefinition device, RazerHidLightingEffect effect, string wire) =>
            Verify(RazerHidLightingProtocol.CreateEffect(device, new(effect, Speed: 9, Direction: 1,
                Primary: colors[0], Secondary: colors[1], Zone: RazerHidLedZone.Backlight)).Report, 0x33, wire);

        static void Verify(byte[] actual, byte transaction, string wire)
        {
            var expected = new byte[91];
            expected[2] = transaction;
            Convert.FromHexString(wire).CopyTo(expected, 6);
            for (var i = 3; i < 89; i++) expected[89] ^= expected[i];
            Check(actual.SequenceEqual(expected), $"Matrix request {wire}, got {Convert.ToHexString(actual)}");
        }

        static void Unsupported(Action action)
        {
            try { action(); }
            catch (NotSupportedException) { return; }
            Check(false, "unsupported matrix route accepted");
        }

        static void Reject(Action action)
        {
            try { action(); }
            catch (ArgumentException) { return; }
            Check(false, "invalid matrix input accepted");
        }
    }
}
#endif
