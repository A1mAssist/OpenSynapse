#if DEBUG
using OpenSynapse.Windows.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static async Task VerifyOnboardMacroWireDataAsync()
    {
        VerifyMacroArguments();
        VerifyMacroItems();
        VerifyMacroNameRecord();

        var transport = new OnboardMacroQaTransport();
        var service = new RazerOnboardMacroService(transport, "macro-wire-qa", TimeSpan.Zero, productId: 0x0266);
        transport.Expect("0E068E", "0007000100000000F00000000010");
        transport.Expect("020680", "0001");
        transport.Expect("06068B0000", "000000020007");
        transport.Expect("0606880007", "000700000002");
        transport.Expect("09068900070000000002", "000700000000021105");
        transport.Expect("060608000700000200");
        transport.Expect("09060900070000000002110A");
        transport.Expect("09068900070000000002", "00070000000002110B");
        transport.Expect("060608000700000200");
        transport.Expect("090609000700000000021105");
        transport.Expect("09068900070000000002", "000700000000021105");
        try
        {
            await service.WriteAsync(7, [new(OnboardMacroItemKind.Delay) { DelayMilliseconds = 10 }]);
            throw new InvalidOperationException("Onboard macro accepted a changed read-back.");
        }
        catch (OnboardMacroVerificationException error) when (error.Slot == 7 && !error.NameBlock) { }
        Check(transport.Completed, "Onboard macro restored the original slot and confirmed it by reading back");

        var name = new RazerOnboardMacroName(Guid.Empty, 2, "Test", [], string.Empty, string.Empty).Encode();
        for (var offset = 0; offset < 250; offset += 64)
        {
            var raw = Convert.ToHexString(name.AsSpan(offset, Math.Min(64, 250 - offset)));
            transport.Expect($"50068C0007{offset:X4}", offset == 64 ? $"0007{offset:X4}00FA{raw}" : raw);
        }
        var readName = await service.ReadNameAsync(7);
        Check(readName is { Name: "Test", NumItems: 2 } && transport.Completed, "Onboard macro name paging");
    }

    private static void VerifyMacroArguments()
    {
        const byte slot = 7;
        const int offset = 0x01020304;
        var bytes = Enumerable.Range(1, 72).Select(i => (byte)i).ToArray();
        var write = RazerOnboardMacroProtocol.CreateWriteMemoryArguments(slot, offset, bytes);
        Check(write.AsSpan(0, 7).SequenceEqual(Convert.FromHexString("00070102030448")) &&
            write.AsSpan(7).SequenceEqual(bytes), "Onboard macro 72-byte page header");
        var chunk = RazerOnboardMacroProtocol.ParseMemoryChunk(MacroReply(write), slot);
        Check(chunk.Offset == offset && chunk.Data.SequenceEqual(bytes), "Onboard macro 72-byte reply");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroProtocol.ParseMemoryChunk(MacroReply(write), 8), "memory echo");
        RejectMacro<InvalidOperationException>(() => RazerOnboardMacroProtocol.ParseMemoryChunk(MacroReply(write[..^1]), slot), "truncated memory page");
        RejectMacro<ArgumentOutOfRangeException>(() => RazerOnboardMacroProtocol.CreateReadMemoryArguments(slot, 0, 73), "oversized read");

        var nameBytes = Convert.FromHexString("7F0080");
        var withEcho = Convert.FromHexString("000700C000FA7F0080");
        Check(RazerOnboardMacroProtocol.CreateWriteNameArguments(slot, 192, nameBytes).SequenceEqual(withEcho), "Onboard macro name write bytes");
        Check(RazerOnboardMacroProtocol.ParseNameChunk(MacroReply(withEcho), slot, 192, 3).SequenceEqual(nameBytes) &&
            RazerOnboardMacroProtocol.ParseNameChunk(MacroReply(nameBytes), slot, 192, 3).SequenceEqual(nameBytes),
            "Onboard macro name reply shapes");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroProtocol.ParseNameChunk(MacroReply(withEcho), 8, 192, 3), "wrong name slot");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroProtocol.ParseNameChunk(MacroReply(withEcho), slot, 128, 3), "wrong name offset");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroProtocol.ParseNameChunk(MacroReply(nameBytes[..^1]), slot, 192, 3), "truncated name page");

        Check(RazerOnboardMacroProtocol.RequiredAllocation(0) == 256 &&
            RazerOnboardMacroProtocol.RequiredAllocation(256) == 512 &&
            RazerOnboardMacroProtocol.RequiredAllocation(257) == 768, "Onboard macro allocation boundaries");
        Check(RazerOnboardMacroProtocol.ParseStorageInfo(MacroReply(Convert.FromHexString("0007010203041020304011223344"))) ==
            new RazerOnboardMacroStorageInfo(7, 0x01020304, 0x10203040, 0x11223344), "Onboard macro storage counters");
        var ids = MacroReply(Convert.FromHexString("00020004000700FF"));
        Check(RazerOnboardMacroProtocol.ParseMacroIdList(ids, 2, 2).SequenceEqual(new byte[] { 7, 255 }), "Onboard macro ID page");
        RejectMacro<InvalidOperationException>(() => RazerOnboardMacroProtocol.ParseMacroIdList(ids, 1, 2), "ID page offset echo");
        RejectMacro<InvalidOperationException>(() => RazerOnboardMacroProtocol.ParseMacroIdList(ids, 2, 1), "ID page declared size");
        ids[15] = 1;
        RejectMacro<InvalidOperationException>(() => RazerOnboardMacroProtocol.ParseMacroIdList(ids, 2, 2), "ID page 256+ slot");
    }

    private static void VerifyMacroItems()
    {
        OnboardMacroItem[] items =
        [
            new(OnboardMacroItemKind.Key) { Scancode = 0x1E },
            new(OnboardMacroItemKind.Key) { Scancode = 0xE01D, Released = true },
            new(OnboardMacroItemKind.MouseButton) { MouseButton = 1, MousePressed = true },
            new(OnboardMacroItemKind.MouseButton) { MouseButton = 5, MousePressed = true },
            new(OnboardMacroItemKind.MouseButton) { MouseButton = 1 },
            new(OnboardMacroItemKind.Wheel) { WheelDelta = 120 },
            new(OnboardMacroItemKind.Wheel) { WheelDelta = -120 },
            new(OnboardMacroItemKind.Delay) { DelayMilliseconds = 0 },
            new(OnboardMacroItemKind.Delay) { DelayMilliseconds = 255 },
            new(OnboardMacroItemKind.Delay) { DelayMilliseconds = 256 },
            new(OnboardMacroItemKind.Delay) { DelayMilliseconds = 65536 },
            new(OnboardMacroItemKind.Delay) { DelayMilliseconds = 0xFFFFFF },
            new(OnboardMacroItemKind.Cursor) { X = 0x1234, Y = 0xFEDC },
        ];
        var bytes = Convert.FromHexString("010402E40801081108100A010AFF110011FF1201001301000013FFFFFF151234FEDC");
        Check(RazerOnboardMacroCodec.Encode(items).SequenceEqual(bytes) && RazerOnboardMacroCodec.Decode(bytes).SequenceEqual(items),
            "Onboard macro event stream golden bytes");
        Check(RazerOnboardMacroCodec.Decode([20, 0, 1, 2, 3]).Single().DelayMilliseconds == 0x010203,
            "Onboard macro four-byte delay read compatibility");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroCodec.Decode([16, 0]), "unknown event opcode");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroCodec.Decode([20, 0, 1, 2]), "truncated delay");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroCodec.Decode([10, 2]), "invalid wheel direction");
        RejectMacro<InvalidOperationException>(() => RazerOnboardMacroCodec.Encode([new(OnboardMacroItemKind.Delay)
            { DelayMilliseconds = 0x1000000 }]), "four-byte delay writes are unavailable");
    }

    private static void VerifyMacroNameRecord()
    {
        var guid = new Guid("01234567-89ab-cdef-1032-547698badcfe");
        var name = new RazerOnboardMacroName(guid, 258, "AΩ", [0xAA, 0xBB], "20261230", "tag");
        var expected = new byte[250];
        Convert.FromHexString("67452301AB89EFCD1032547698BADCFE0201000041CEA9").CopyTo(expected, 0);
        Convert.FromHexString("AABB").CopyTo(expected, 120);
        Convert.FromHexString("3230323631323330").CopyTo(expected, 136);
        Convert.FromHexString("746167").CopyTo(expected, 152);
        Check(name.Encode().SequenceEqual(expected), "Onboard macro name record bytes");
        var decoded = RazerOnboardMacroName.Decode(expected);
        Check(decoded.Guid == guid && decoded.NumItems == 258 && decoded.Name == name.Name && decoded.Timestamp == name.Timestamp &&
            decoded.Hash == name.Hash && decoded.ExtraInfo.SequenceEqual(expected.AsSpan(120, 16).ToArray()), "Onboard macro name record fields");
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroName.Decode(expected[..^1]), "truncated name record");
        expected[19] = 0xFF;
        RejectMacro<InvalidDataException>(() => RazerOnboardMacroName.Decode(expected), "negative name item count");
    }

    private static void RejectMacro<TException>(Action action, string message) where TException : Exception
    {
        try { action(); }
        catch (TException) { return; }
        throw new InvalidOperationException($"Onboard macro accepted {message}.");
    }

    private static byte[] MacroReply(byte[] args)
    {
        var report = new byte[91];
        report[1] = 2;
        report[6] = (byte)args.Length;
        args.CopyTo(report, 9);
        return report;
    }

    private sealed class OnboardMacroQaTransport : IRazerFeatureTransport
    {
        private readonly Queue<(string Request, string Reply)> _pending = new();
        private int _transaction;

        internal bool Completed => _pending.Count == 0;
        internal void Expect(string request, string reply = "") => _pending.Enqueue((request, reply));

        public Task<byte[]> QueryPreparedForProductAsync(string devicePath, ushort logicalProductId, ReadOnlyMemory<byte> request,
            TimeSpan deviceWait, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
        {
            var (requestHex, replyHex) = _pending.Dequeue();
            var expected = new byte[91];
            expected[2] = (byte)(_transaction++ % 32);
            Convert.FromHexString(requestHex).CopyTo(expected, 6);
            foreach (var value in expected.AsSpan(3, 86)) expected[89] ^= value;
            Check(devicePath == "macro-wire-qa" && logicalProductId == 0x0266 && request.Span.SequenceEqual(expected),
                $"Onboard macro prepared report {requestHex}");
            return Task.FromResult(MacroReply(Convert.FromHexString(replyHex)));
        }

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass, byte commandId,
            ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) =>
            throw new InvalidOperationException("Onboard macro must preserve the prepared product-specific route.");
    }
}
#endif
