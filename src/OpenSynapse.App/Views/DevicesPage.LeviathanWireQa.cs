#if DEBUG
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Soundbar = OpenSynapse.Windows.Protocols.LeviathanV2XProtocol;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyLeviathanWireData()
    {
        byte[] bands = [0, 1, 2, 3, 4, 5, 6, 7, 8, 10];
        var requests = new (byte[] Report, string Tuple)[]
        {
            (Soundbar.CreateGetEqPreset(), "02088200"),
            (Soundbar.CreateSetEqPreset(LeviathanV2XEqPreset.Custom), "0208020010"),
            (Soundbar.CreateGetEqBands(), "0B088400"),
            (Soundbar.CreateGetEqBands(Soundbar.AudioWriteProfile), "0B088401"),
            (Soundbar.CreateSetEqBands(bands), "0B0804010001020304050607080A"),
            (Soundbar.CreateGetBass(), "02088700"),
            (Soundbar.CreateGetBass(Soundbar.AudioWriteProfile), "02088701"),
            (Soundbar.CreateSetBass(7), "0208070107"),
            (Soundbar.CreateGetInputSource(2), "02088A02"),
            (Soundbar.CreateGetAudioIoStatus(), "05088B"),
            (Soundbar.CreateGetAutoSleep(), "0207880000"),
            (Soundbar.CreateSetAutoSleep(true), "0207080001"),
            (Soundbar.CreateGetRegionIds(), "500F80"),
            (Soundbar.CreateGetEffect(2, 10), "500F82020A"),
            (Soundbar.CreateSetEffect(2, 10, 5, 1, 3, [1, 2, 3]), "090F02020A05010301010203"),
            (Soundbar.CreateEffect(10, RazerHidLightingEffect.Wave, 1, default, default), "060F02000A04022800"),
            (Soundbar.CreateEffect(10, RazerHidLightingEffect.Wave, 2, default, default), "060F02000A04012800"),
            (Soundbar.CreateEffect(10, RazerHidLightingEffect.BreathingDual, 0, new(1, 2, 3), new(4, 5, 6)), "0C0F02000A02020002010203040506"),
            (Soundbar.CreateSetCustomFrame(2, 10, 1, 4, [1, 2, 3, 4, 5, 6]), "0B0F03020A010405010203040506"),
            (Soundbar.CreateGetFirmware(), "020081"),
            (Soundbar.CreateGetEditionInfo(), "030086"),
        };
        foreach (var (report, tuple) in requests)
            Check(report.SequenceEqual(Frame(tuple, 0)), $"prepared request {tuple}");

        // The service must honor the manifest transaction before the transport rotates it.
        Check(Soundbar.ReportId == 7 && Soundbar.LightingRegionId == 10, "054A report and region");
        Check(Soundbar.CreateGetEditionInfo(Definition(true)).SequenceEqual(Frame("030086", 0, 0x1D)), "edition transaction");
        Reject<NotSupportedException>(() => Soundbar.CreateGetEditionInfo(Definition(false)), "unadmitted edition query");
        Check(Soundbar.ReadEditionInfo(Frame("030086018402")) == (1, 132, 2) &&
            Soundbar.ReadFirmware(Frame("0200810304")) == new Version(3, 4), "identity reply");
        Check(Soundbar.ReadEqPreset(Frame("0208820210"), out var profile) == 16 && profile == 2 &&
            Soundbar.ReadEqBands(Frame("0B0884010001020304050607080A"), out profile).SequenceEqual(bands) && profile == 1,
            "EQ reply profiles");
        Check(Soundbar.ReadBass(Frame("0208870106"), out profile) == 6 && profile == 1 &&
            Soundbar.ReadInputSource(Frame("02088A0204"), out profile) == LeviathanV2XInputSource.Usb && profile == 2,
            "bass and source profiles");
        Check(Soundbar.ReadAudioIoStatus(Frame("03088B010001")) == new LeviathanV2XAudioIoStatus(true, false, true, false, false) &&
            Soundbar.ReadAudioIoStatus(Frame("06088B0001000101FF")) == new LeviathanV2XAudioIoStatus(false, true, false, true, true),
            "compact and extended I/O");
        Check(Soundbar.ReadFirstRegion(Frame("010F800A")) == 10 &&
            Soundbar.ReadEffect(Frame("030F82020A08"), out profile, out var region) == 8 && profile == 2 && region == 10,
            "short lighting replies");
        var sleep = Frame("0207880001", 1);
        sleep[89] ^= 0x42;
        Check(Soundbar.ReadAutoSleepEnabled(sleep), "054A checksum tolerance");
        Reject<InvalidDataException>(() => Soundbar.ReadAutoSleepEnabled(Frame("0207880002")), "unknown auto-sleep state");
        Reject<InvalidDataException>(() => Soundbar.ReadEqPreset(Frame("0208820005"), out _), "unknown EQ preset");
        Reject<InvalidDataException>(() => Soundbar.ReadInputSource(Frame("02088A00FF"), out _), "unknown source");
        Reject<InvalidDataException>(() => Soundbar.ReadFirmware(Frame("0200810304", 5)), "unsupported status");
        Reject<InvalidDataException>(() => Soundbar.ReadEqBands(Frame("0A0884"), out _), "short bands");
        Reject<InvalidDataException>(() => Soundbar.ReadEditionInfo(Frame("020086")), "short edition");
        Reject<InvalidDataException>(() => Soundbar.ReadEffect(Frame("510F82"), out _, out _), "oversized effect reply");
        Reject<InvalidDataException>(() => Soundbar.ReadFirstRegion(new byte[65]), "wrong envelope");
        Reject<ArgumentOutOfRangeException>(() => Soundbar.CreateSetEqPreset((LeviathanV2XEqPreset)5), "unsupported preset");
        Reject<ArgumentException>(() => Soundbar.CreateSetEqBands(new byte[8]), "eight-band EQ");
        Reject<ArgumentOutOfRangeException>(() => Soundbar.CreateSetEqBands([0, 1, 2, 3, 4, 5, 6, 7, 8, 11]), "EQ level");
        Reject<ArgumentOutOfRangeException>(() => Soundbar.CreateSetBass(8), "bass level");
        Reject<NotSupportedException>(() => Soundbar.CreateEffect(10, RazerHidLightingEffect.Reactive, 0, default, default), "unavailable effect");
        Reject<ArgumentOutOfRangeException>(() => Soundbar.CreateSetCustomFrame(0, 10, 0, 255, [1, 2, 3, 4, 5, 6]), "column overflow");
        Reject<ArgumentException>(() => Soundbar.CreateSetCustomFrame(0, 10, 0, 0, new byte[78]), "oversized row");

        if (OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled) return;
        var transport = new RegionalLightingQaTransport();
        var sent = new List<byte[]>();
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var definition = catalog.Find(RazerHidDeviceDefinition.VendorId, Soundbar.ProductId)!;
        RazerHidDeviceConnection Connect() => new(definition, "qa-lighting", "qa-lighting", RazerHidEndpointState.Resolved,
            RazerHidDeviceService.GetCapabilities(definition), RazerHidDeviceService.GetLightingZoneCapabilities(definition), null);
        var service = new RazerHidDeviceService(catalog, transport, frameSender: (_, report, _) =>
        {
            sent.Add(report.ToArray());
            return Task.CompletedTask;
        });
        var connection = Connect();
        Check(service.GetBrightnessAsync(connection).GetAwaiter().GetResult() == 123, "regional brightness read");
        service.SetBrightnessAsync(connection, 32).GetAwaiter().GetResult();
        service.SetLightingAsync(connection, new(RazerHidLightingEffect.Static, Primary: new(1, 2, 3))).GetAwaiter().GetResult();
        service.SetCustomFrameEffectAsync(connection).GetAwaiter().GetResult();
        service.SetCustomRowAsync(connection, 0, 2, [new(1, 2, 3)]).GetAwaiter().GetResult();
        Check(service.GetLedEffectAsync(connection, RazerHidStorage.Temporary, RazerHidLedZone.All).GetAwaiter().GetResult()
            == RazerHidLightingEffect.Custom, "regional effect reply");
        // Reconnecting must resolve the region again, not reuse the first device's address.
        transport.Region = 13;
        service.SetCustomRowAsync(Connect(), 0, 2, [new(1, 2, 3)]).GetAwaiter().GetResult();
        string[] expected = ["500F80", "030F84000B", "030F04000B20", "090F02000B01000001010203", "060F02000B08000000", "500F82000B", "500F80"];
        Check(transport.Queries.Count == expected.Length && transport.Queries.Select((r, i) => r.SequenceEqual(Frame(expected[i], 0))).All(ok => ok),
            "single region lookup per connection, brightness, effects and reconnect order");
        var firstRow = Frame("080F03000B000202010203", 0, 1);
        var nextRow = Frame("080F03000D000202010203", 0, 2);
        firstRow[0] = nextRow[0] = 7;
        Check(sent.Count == 2 && sent[0].SequenceEqual(firstRow) && sent[1].SequenceEqual(nextRow), "write-only row stream");

        static RazerHidDeviceDefinition Definition(bool admitted) => new(
            0x054A, "Leviathan QA", DeviceCategory.Accessory, new HashSet<string>(), null, [], new(1, 14), TimeSpan.Zero,
            admitted ? new Dictionary<string, byte> { ["razer_standard_get_edition_info"] = 0x1D } : new Dictionary<string, byte>(),
            new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>(), RazerHidStorage.Temporary, RazerHidLedZone.All,
            new Dictionary<string, IReadOnlyList<RazerHidCommandStep>>());

        static byte[] Frame(string tuple, byte status = 2, byte transaction = 0)
        {
            var frame = new byte[91];
            if (status != 0) frame[0] = 7;
            frame[1] = status;
            frame[2] = transaction;
            Convert.FromHexString(tuple).CopyTo(frame, 6);
            foreach (var value in frame.AsSpan(3, 86)) frame[89] ^= value;
            return frame;
        }
        static void Check(bool valid, string name)
        {
            if (!valid) throw new InvalidOperationException($"Leviathan QA failed: {name}.");
        }
        static void Reject<T>(Action action, string name) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            throw new InvalidOperationException($"Leviathan QA accepted {name}.");
        }
    }

    private sealed class RegionalLightingQaTransport : IRazerFeatureTransport
    {
        internal byte Region = 11;
        internal List<byte[]> Queries { get; } = [];

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass, byte commandId,
            ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false) => throw new InvalidOperationException("Expected prepared queries.");

        public Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request, TimeSpan deviceWait,
            CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
        {
            Queries.Add(request.ToArray());
            var reply = request.ToArray();
            reply[1] = 2;
            switch (reply[8])
            {
                case 0x80: reply[6] = 1; reply[9] = Region; break;
                case 0x82: reply[6] = 3; reply[11] = 8; break;
                case 0x84: reply[11] = 123; break;
            }
            reply[89] = RazerFeatureReport.CalculateCrc(reply);
            return Task.FromResult(reply);
        }
    }
}
#endif
