#if DEBUG
using System.Buffers.Binary;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Billie = OpenSynapse.Windows.Protocols.RazerBillieOledProtocol;
using Keyboard = OpenSynapse.Windows.Protocols.RazerOledProtocol;
using Layla = OpenSynapse.Windows.Protocols.RazerLaylaOledProtocol;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    private static void VerifyOledWireData()
    {
        const byte tx = 0x12;
        foreach (var (actual, wire) in new (byte[] Report, string Wire)[]
        {
            (Keyboard.CreateGetBrightnessRequest(tx), "011783"),
            (Keyboard.CreateSetBrightnessRequest(tx, 255), "01170364"),
            (Keyboard.CreateGetTimeToHomeRequest(tx), "011784"),
            (Keyboard.CreateSetTimeToHomeRequest(tx, 4), "01170404"),
            (Keyboard.CreateGetLanguageRequest(tx), "011785"),
            (Keyboard.CreateSetLanguageRequest(tx, 1), "01170501"),
            (Keyboard.CreateGetTimeToDimRequest(tx), "011786"),
            (Keyboard.CreateSetTimeToDimRequest(tx, 2), "01170602"),
            (Keyboard.CreateGetHomeScreenActiveItemRequest(tx), "02178D"),
            (Keyboard.CreateSetHomeScreenActiveItemRequest(tx, 3), "02170D0303"),
            (Keyboard.CreateGetScreensaverOptionRequest(tx), "021796"),
            (Keyboard.CreateSetScreensaverOptionRequest(tx, 1, 2), "0217160102"),
            (Keyboard.CreateGetHomeScreenParameterRequest(tx, 1), "07178201"),
            (Keyboard.CreateGetHomeScreenParameterRequest(tx, 6), "13178206"),
            (Keyboard.CreateSetHomeScreenParameterRequest(tx, [2, 1, 1]), "071702020101"),
            (Keyboard.CreateSetHomeScreenParameterRequest(tx, [6, 1, 1]), "131702060101"),
            (Keyboard.CreateGetHomeScreenImageStateRequest(tx), "0A1795"),
            (Keyboard.CreateSetHomeScreenImageStateRequest(tx, [1,0,0,0,0,0,0,0,0,1]), "0A171501000000000000000001"),
            (Keyboard.CreateGetHomeScreenAnimationStateRequest(tx), "061794"),
            (Keyboard.CreateSetHomeScreenAnimationStateRequest(tx, [1,0,0,0,0,1]), "061714010000000001"),
            (Keyboard.CreateSetSystemInformationRequest(tx, new byte[40]), "281709"),
            (Keyboard.CreateSetAudioMeterRequest(tx, new byte[33]), "21170A"),
            (Keyboard.CreateGetLowBatteryWarningPercentageRequest(tx), "011792"),
            (Keyboard.CreateSetLowBatteryWarningPercentageRequest(tx, 25), "01171219"),
            (Keyboard.CreateSetUpdateVolumeRequest(tx, 39, true), "02170B2701"),
            (Keyboard.CreateGetChromaBrightnessStatusRequest(tx, 3), "03179803"),
            (Keyboard.CreateSetChromaBrightnessStatusRequest(tx, 3, 4, 1), "031718030401"),
            (Keyboard.CreateGetCommandDialActiveModeRequest(tx, 1), "04178001"),
            (Keyboard.CreateSetCommandDialActiveModeRequest(tx, 1, 2, 3, 4), "04170001020304"),
            (Keyboard.CreateGetCommandDialModeStateRequest(tx, 1), "0B178101"),
            (Keyboard.CreateSetCommandDialModeStateRequest(tx, 1, [1,0,0,0,0,0,0,0,0,1]), "0B17010101000000000000000001"),
            (Keyboard.CreateGetImageGuidRequest(tx, 9, 4), "16178F0904"),
            (Keyboard.CreateGetImageChecksumRequest(tx, 2, 5), "0717900205"),
            (Keyboard.CreateGetAnimationFpsRequest(tx, 7), "02179107"),
        })
        {
            var expected = new byte[91];
            expected[2] = tx;
            Convert.FromHexString(wire).CopyTo(expected, 6);
            for (var i = 3; i < 89; i++) expected[89] ^= expected[i];
            Check(actual.SequenceEqual(expected), $"keyboard OLED {wire}");
        }
        var get = Keyboard.CreateGetHomeScreenActiveItemRequest(tx);
        var reply = get.ToArray();
        reply[1] = 2;
        reply[9] = 1;
        reply[10] = 6;
        Check(RazerOledWire.Matches(get, reply) && Keyboard.ReadHomeScreenActiveItem(reply) == 6, "keyboard OLED active item byte 2");
        foreach (var i in new[] { 1, 7, 8 })
        {
            var wrong = reply.ToArray();
            wrong[i] = 0xFF;
            Check(!RazerOledWire.Matches(get, wrong), $"keyboard OLED mismatch at {i}");
        }
        Reject<ArgumentOutOfRangeException>(() => Keyboard.CreateSetHomeScreenParameterRequest(tx, new byte[8]));
        Reject<ArgumentException>(() => Keyboard.CreateSetCommandDialModeStateRequest(tx, 0, new byte[9]));
        Reject<InvalidDataException>(() => Keyboard.ReadImageIdentity(reply));
        Check(RazerOledWire.Name(0x0D) == "SetHomeScreenActiveItem" && RazerOledWire.Name(0x15) == "SetHomeScreenImageState",
            "keyboard OLED restore command lookup");

        var dongle = new RazerHeadsetAudioConnection("qa-billie", 0x0568, "OLED", 0,
            Transport: RazerHeadsetAudioTransport.Billie64);
        Check(RazerKrakenOledService.Open(dongle with { HasControlInterface = false }, null) is null &&
            RazerKrakenOledService.Open(dongle with { Transport = RazerHeadsetAudioTransport.Feature91 }, null) is null &&
            RazerKrakenOledService.Open(dongle with { ProductId = 0x056C }, null) is null,
            "OLED cannot substitute a different receiver for an unavailable or unsupported selection");
        var billie = Billie.CreateSetHomeScreenActiveItem(4);
        Check(billie.Length == 64 && Convert.ToHexString(billie, 0, 10) == "02006000000001170D04" &&
            !billie.AsSpan(10).ContainsAnyExcept((byte)0), "Billie single-byte active item");
        Check(Convert.ToHexString(Billie.CreateGetImageGuid(2, 5), 0, 11) == "02006000000002178F0205", "Billie GUID request");
        billie[1] = 3;
        Check(Billie.TryRead(billie, 0x0D, out var status, out var data) && status == 3 && data.SequenceEqual(new byte[] { 4 }),
            "Billie status remains separate from correlation");
        foreach (var i in new[] { 0, 2, 6, 7, 8 })
        {
            var wrong = billie.ToArray();
            wrong[i] = 0xFF;
            Check(!Billie.TryRead(wrong, 0x0D, out _, out _), $"Billie mismatch at {i}");
        }
        Check(!Billie.TryRead(billie.AsSpan(0, 63), 0x0D, out _, out _), "Billie short report");
        billie[6] = 55;
        Check(Billie.TryRead(billie, 0x0D, out _, out var longest) && longest.Length == 55, "Billie reply uses last byte");
        Reject<ArgumentException>(() => Billie.CreateSet(3, new byte[55]));
        Reject<ArgumentException>(() => Billie.CreateSetCommandDialModeState(new byte[10]));
        Check(Billie.CreateSetCommandDialModeState(new byte[9])[6] == 9, "Billie dial state width");
        Check(Billie.ReadImageChecksum([9, 9, 1, 0x12, 0x34, 0x56, 0x78]) == new RazerOledImageChecksum(9, 9, true, 0x12345678),
            "Billie image checksum");
        Reject<InvalidDataException>(() => Billie.ReadImageChecksum([2, 8, 1, 0, 0, 0, 0]));
        Reject<InvalidDataException>(() => Billie.ReadAnimationFps([8, 1]));
        Check(Convert.ToHexString(Layla.CreateSet(3, Layla.SetScreensaver, [1, 2], 4)) == "03000002170F04000102" &&
            Layla.GetTimeToDim == 0x85 && Layla.GetLanguage == 0x89 && Billie.GetLanguage == 0x85, "Layla OLED dialect");
        Check(Layla.ReadScreensaver(new(3, 0x17, 0x8F, 2, [1, 2], 8)) == (1, 2), "Layla OLED screensaver");
        Reject<InvalidDataException>(() => Layla.ReadScreensaver(new(3, 0x17, 0x96, 2, [1, 2], 8)));

        var pixels = new byte[232 * 64];
        pixels[0] = 0x10;
        pixels[1] = 0xE0;
        pixels[^1] = 0x20;
        var raw = RazerOledImageProtocol.BuildRawImageData(pixels);
        var guid = Enumerable.Range(1, 20).Select(i => (byte)i).ToArray();
        Check(Convert.ToHexString(raw, 0, 13) == "01000000E800000040000000E1" && raw[^1] == 0x20, "OLED raw image");
        Check(Billie.ReadImageIdentity([2, 7, .. guid]).Guid.SequenceEqual(guid), "Billie GUID slice");
        var stored = new RazerOledStoredImageInfo(RazerOledImageKind.HomeImage, 1, 1, true, guid, 0x101, null);
        Check(stored.Matches(guid.ToArray(), 0x101) && !stored.Matches(new byte[20], 0x101) &&
            !stored.Matches(guid, 0x102) && !(stored with { Valid = false }).Matches(guid, 0x101) &&
            !(stored with { Guid = null }).Matches(guid, 0x101), "OLED recovery needs the current slot's valid GUID and checksum");
        foreach (var animation in new[] { false, true })
        foreach (var headset in new[] { false, true })
        {
            var kind = animation ? RazerOledImageKind.Animation : RazerOledImageKind.HomeImage;
            var slot = RazerOledImageProtocol.ToHardwareSlot(kind, 1);
            var transfer = headset ? RazerBillieOledFlashProtocol.BuildTransfer(kind, slot, raw, guid, animation ? 300 : null)
                : RazerBlackWidowOledFlashProtocol.BuildTransfer(kind, slot, raw, guid, animation ? 300 : null);
            var chunk = headset ? 59 : 60;
            var stream = new byte[(animation ? 512 : 64) + 7424];
            var count = (stream.Length + chunk - 1) / chunk;
            var header = new byte[64];
            Convert.FromHexString(animation ? "04000301" : "1200010000E80040").CopyTo(header, 0);
            if (animation) BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)count);
            Check(transfer.HeaderPacket.SequenceEqual(header) && transfer.DataPackets.Count == count && transfer.Checksum == 0x101,
                $"OLED upload header {kind} Billie={headset}");
            var flash = headset ? RazerBillieOledFlashProtocol.Wire : RazerBlackWidowOledFlashProtocol.Wire;
            var output = flash.WrapReport(transfer.HeaderPacket);
            Check(output.Length == 65 && output[0] == (headset ? 10 : 0) && output.AsSpan(1).SequenceEqual(header), "OLED report ID");
            Convert.FromHexString(animation ? "0100012C" : "00E80040").CopyTo(stream, 0);
            guid.CopyTo(stream, 4);
            BinaryPrimitives.WriteUInt32BigEndian(stream.AsSpan(animation ? (headset ? 508 : 24) : 60), 0x101);
            raw.AsSpan(12).CopyTo(stream.AsSpan(animation ? 512 : 64));
            for (var index = 0; index < count; index++)
            {
                var packet = new byte[64];
                packet[0] = animation ? (byte)5 : (byte)0x13;
                packet[1] = (byte)Math.Min(chunk, stream.Length - index * chunk);
                BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)index);
                stream.AsSpan(index * chunk, packet[1]).CopyTo(packet.AsSpan(4));
                Check(transfer.DataPackets[index].SequenceEqual(packet), $"OLED packet {index} {kind} Billie={headset}");
            }
        }
        var ack = new byte[64];
        ack[0] = 5;
        ack[1] = 1;
        Check(RazerBlackWidowOledFlashProtocol.ParseResponse(ack, 5) == RazerOledFlashStatus.Busy, "keyboard OLED busy");
        Reject<InvalidDataException>(() => RazerBlackWidowOledFlashProtocol.ParseResponse(ack, 4));
        Reject<InvalidDataException>(() => RazerBlackWidowOledFlashProtocol.ParseResponse([.. ack, 0], 5));
        ack[0] = 10;
        ack[1] = 5;
        ack[2] = 2;
        Check(RazerBillieOledFlashProtocol.TryParseResponse([.. ack, 0], 5, out var accepted) && accepted == RazerOledFlashStatus.Success &&
            !RazerBillieOledFlashProtocol.TryParseResponse(ack, 4, out _), "Billie padded OLED response");
        ack[0] = 0;
        Check(!RazerBillieOledFlashProtocol.TryParseResponse(ack, 5, out _), "Billie OLED wrong report ID");
        Reject<ArgumentOutOfRangeException>(() => RazerBlackWidowOledFlashProtocol.BuildTransfer(RazerOledImageKind.Animation, 1, raw, guid, 100));
        Reject<ArgumentOutOfRangeException>(() => RazerBillieOledFlashProtocol.BuildTransfer(RazerOledImageKind.Animation, 2, raw, guid, 29));

        Check(OledFlashWire.DataRetry == new OledFlashWire.Retry(4, 20, 20) &&
            OledFlashWire.VerificationReads == 4 && OledFlashWire.RecoveryTimeoutMs == 8000, "OLED transfer limits");
        using (new OledFlashLease(OledFlashLease.For("qa-oled-a"), default))
        {
            using var other = new OledFlashLease(OledFlashLease.For("qa-oled-b"), default);
            Reject<InvalidOperationException>(() => new OledFlashLease(OledFlashLease.For("QA-OLED-A"), default));
        }
        using var reopened = new OledFlashLease(OledFlashLease.For("qa-oled-a"), default);
        foreach (var headset in new[] { false, true })
        {
            var wire = headset ? RazerBillieOledFlashProtocol.Wire : RazerBlackWidowOledFlashProtocol.Wire;
            Check(wire.HeaderRetry == (headset ? new OledFlashWire.Retry(5, 300, 200) : OledFlashWire.DataRetry) &&
                wire.VerificationDelayMs == (headset ? 100 : 60), "OLED header and verification timing");
            var image = wire.BuildTransfer(RazerOledImageKind.HomeImage, 1, raw, guid, null);
            var transfer = image with { DataPackets = [image.DataPackets[0]] };
            var replies = new Queue<(byte Command, byte? Status)>([
                (0x12, 2), (0x13, null), (0x13, 1), (0x13, 3), (0x13, 2), // timeout, busy, failed, accepted
                (0x12, 2), (0x13, 2), // fully acknowledged, readback fails
                (0x12, 5), (0x12, 2), (0x13, 1), // unsupported, then cancel during busy
            ]);
            using var stop = new CancellationTokenSource();
            var reads = 0;
            OledFlashUpload Create() => new(wire, Exchange, _ => Task.FromResult(new RazerOledStoredImageInfo(
                RazerOledImageKind.HomeImage, 1, 1, true, ++reads == 2 ? guid : new byte[20], image.Checksum, null)),
                "OLED", "OLED");
            var upload = Create();
            Check(upload.SendAndVerifyAsync(transfer, null, default).GetAwaiter().GetResult() == 2 &&
                !upload.PartialWrite && reads == 2 && replies.Count == 5, "OLED stale GUID polls without rewriting");
            Reject<InvalidDataException>(() => upload.ReadFinalAsync(transfer, default).GetAwaiter().GetResult());
            Check(reads == 3 && replies.Count == 5, "OLED changed after verification: no success or rewrite");
            var unverified = new OledFlashUpload(wire, Exchange, _ => throw new IOException(), "OLED", "OLED");
            Reject<IOException>(() => unverified.SendAndVerifyAsync(transfer, null, default).GetAwaiter().GetResult());
            Check(!unverified.PartialWrite && replies.Count == 3, "OLED read failure after final ACK cannot authorize recovery");
            var unsupported = Create();
            Reject<NotSupportedException>(() => unsupported.SendAndVerifyAsync(transfer, null, default).GetAwaiter().GetResult());
            Check(!unsupported.PartialWrite && replies.Count == 2, "OLED unsupported header cannot authorize recovery");
            Reject<OperationCanceledException>(() => Create().SendAndVerifyAsync(transfer, null, stop.Token).GetAwaiter().GetResult());
            Check(reads == 3 && replies.Count == 0, "OLED cancel stops retries and verification");

            Task<byte[]?> Exchange(byte[] report, Func<byte[], bool> match, CancellationToken token)
            {
                var (command, status) = replies.Dequeue();
                Check(report[1] == command && report[0] == (headset ? 10 : 0), "OLED retry report");
                if (status is null) return Task.FromResult<byte[]?>(null);
                var response = new byte[64];
                if (headset) response[0] = 10;
                response[headset ? 1 : 0] = command;
                response[headset ? 2 : 1] = status.Value;
                Check(match(response), "OLED retry ACK");
                if (replies.Count == 0) stop.Cancel();
                return Task.FromResult<byte[]?>(response);
            }
        }

        static void Reject<T>(Action action) where T : Exception
        {
            try { action(); }
            catch (T) { return; }
            Check(false, $"OLED accepted invalid input: expected {typeof(T).Name}");
        }
    }
}
#endif
