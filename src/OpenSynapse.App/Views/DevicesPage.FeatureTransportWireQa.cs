#if DEBUG
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Windows.Protocols;
using static OpenSynapse.Windows.Protocols.RazerFeatureTransport;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyFeatureTransportWireData()
    {
        int sequence = -1;
        byte Next(ushort pid, byte id = 0x81, byte cls = 0, byte requested = 0xFF, ushort? child = null, bool fresh = false) =>
            PrepareTransactionId($"VID_1532&PID_{pid:X4}", requested, cls, id, ref sequence, child, fresh);

        Check(Next(0x00A4) == 0xE0 && Next(0x00A4) == 0xE1 && Next(0x00A4, fresh: true) == 0xE0 &&
            Next(0x00A4, 0x46) == 1 && Next(0x00A4, 0x41, child: 0x00A7, fresh: true) == 2 &&
            !UsesMouseDockLinker("VID_1234&PID_00A4"), "dock handle restart and independent low-bank child");
        foreach (ushort linker in new ushort[] { 0x00B3, 0x00CF, 0x00F1 })
            Check(Next(linker, fresh: true) == 0xE0 && Next(linker, 0x41) == 1, $"linker pairing {linker:X4}");
        sequence = 29;
        Check(Next(0x02DA) == 0x9E && Next(0x02DA, 0x46) == 0 && Next(0x00A7) == 1 &&
            Next(0x00A7, 0x41) == 0x82, "dual-link keyboard and mouse pairing use opposite banks");
        sequence = 30;
        Check(Next(0x00A7) == 0 && NextTransactionId(ref sequence) == 0, "mouse wraps before 31; standard wraps after 31");
        Check(Next(0x0088, 0x80, 7, 0x3F) == 0x1F && Next(0x0088, 0x84, 7, 0x3F) == 0x3F &&
            Next(0x025C, 0x80, 7, 0x1F) == 0x9F && Next(0x025C, 0x84, 7, 0x1F) == 0x9F &&
            Next(0x0086, requested: 0) == 0x1F && Next(0x0086) == 0xFF, "physical receiver and pinned battery banks");

        sequence = 30;
        Check(Next(0x0A57) == 0 && Next(0x02C7) == 1 && Next(0x00BE) == 0xFF && Next(0xFFFF) == 0xFF && sequence == 32,
            "controller and laptop skip reserved 1F; unverified wildcards do not advance the counter");

        var receiver = $"VID_1532&PID_00A8#{Guid.NewGuid():N}";
        var childRequest = GoldenFeature(0xFF, "020780");
        int local = -1;
        PrepareStandardTransaction(receiver, childRequest, 0x025C, freshDockHandle: true);
        Check(childRequest[2] == 0x80, "linked keyboard uses a high bank before pinned physical battery overrides");
        PrepareSessionTransaction(receiver, 0x025C, childRequest, ref local);
        Check(childRequest[2] == 0x81 && local == -1, "child session shares the single-command sequence across opens");
        PrepareStandardTransaction(receiver, childRequest, 0x00A7, freshDockHandle: true);
        Check(childRequest[2] == 0, "child did not consume the parent counter");
        PrepareStandardTransaction(receiver, childRequest, freshDockHandle: true);
        Check(childRequest[2] == 1, "canonical aliases use the same parent counter");
        PrepareSessionTransaction("VID_1532&PID_00A4", null, childRequest, ref local);
        Check(childRequest[2] == 0xE0, "dock session starts a handle-local counter");
        PrepareSessionTransaction("VID_1532&PID_00A4", null, childRequest, ref local);
        PrepareSessionTransaction("VID_1234&PID_00A4", null, childRequest, ref local);
        Check(childRequest[2] == 0xE1 && local == 1, "other vendors preserve the caller transaction and handle counter");

        var request = GoldenFeature(0x12, "020780");
        RazerResponseMatch Match(byte[] candidate, bool dock = false, bool leviathan = false) =>
            ClassifyResponse(request, candidate, 0, leviathan ? "VID_1532&PID_054A" : dock ? "VID_1532&PID_00A4" : "qa");
        var busy = GoldenFeature(0x11, "020780");
        busy[1] = 1;
        Check(Match(busy) == RazerResponseMatch.BusyReceipt, "stale busy receipt");
        busy[2] = 0x12;
        busy[89] ^= 1;
        Check(Match(busy) == RazerResponseMatch.Mismatched, "same-exchange busy cannot hide a corrupt CRC");
        busy[0] = 4;
        Check(Match(busy, leviathan: true) == RazerResponseMatch.Matched &&
            Match(busy, dock: true) == RazerResponseMatch.Mismatched, "report id exemption is soundbar only");
        busy[0] = 0;
        busy[6] = 3;
        var badChecksum = busy[89];
        Check(Match(busy, dock: true) == RazerResponseMatch.Mismatched && busy[89] == badChecksum,
            "oversized dock reply rejected before checksum normalization");
        busy[6] = 1;
        Check(Match(busy, dock: true) == RazerResponseMatch.Matched && RazerFeatureReport.Matches(request, busy),
            "dock accepts short replies and normalizes checksum");

        var bad = GoldenFeature(0x12, "020780");
        bad[89] ^= 1;
        Check(ClassifyResponse(request, bad, 0, "VID_1234&PID_054A") == RazerResponseMatch.Mismatched &&
            ClassifyResponse(request, bad, 0, "VID_1532&PID_054A", session: true) == RazerResponseMatch.Mismatched,
            "physical report-id and checksum exceptions are scoped to one vendor and one-shot route");
        var audio = GoldenFeature(0xFF, "020780");
        audio[0] = 16;
        var reply = audio.ToArray();
        reply[89] ^= 1;
        reply[3] = 1;
        RazerResponseMatch AudioMatch() => ClassifyResponse(audio, reply, 16, "VID_1532&PID_0F66", 0x0F66);
        Check(AudioMatch() == RazerResponseMatch.Matched &&
            ClassifyResponse(audio, reply, 16, "VID_1532&PID_0F66") == RazerResponseMatch.Mismatched,
            "logical audio exception requires an explicit product");
        reply[2] = 1;
        Check(AudioMatch() == RazerResponseMatch.Mismatched, "audio must echo even wildcard transactions");
        reply[2] = audio[2];
        reply[6] = 81;
        Check(AudioMatch() == RazerResponseMatch.Mismatched, "audio response cannot exceed frame capacity");

        foreach (var hex in new[] { "030F02", "0C0F02", "080F03", "500F03", "030F04" })
            Check(IsForeignLightingResponse(request, GoldenFeature(0x1F, hex)) &&
                !IsForeignLightingResponse(GoldenFeature(0xFF, hex), GoldenFeature(0x1F, hex)), $"foreign fixed lighting {hex}");
        foreach (var hex in new[] { "020F02", "0D0F02", "070F03", "510F03", "040F04" })
            Check(!IsForeignLightingResponse(request, GoldenFeature(0x1F, hex)), $"foreign size gate {hex}");
        Check(IsForeignLightingResponse(request, GoldenFeature(0x3F, "02030A")), "latched classic receipt");
        foreach (var hex in new[] { "02030A0500", "34030BFF00000F", "080F030000000000" })
        {
            var rolling = GoldenFeature(0x1E, hex);
            rolling[1] = 2;
            Check(IsForeignLightingResponse(request, rolling), $"rolling lighting {hex}");
            rolling[9] ^= 1;
            rolling[89] ^= 1;
            Check(!IsForeignLightingResponse(request, rolling), $"rolling prefix gate {hex}");
        }

        foreach (var hex in new[] { "09030A190101010203", "09030A190202010203040506", "09030A190303" })
            BladeLightingProtocol.ValidatePreparedStarlightRequest(GoldenFeature(0xFF, hex));
        foreach (var hex in new[] { "09030A190001", "09030A190104", "09030A19010101020304", "09030A19030101", "09030A19030100000000000001" })
        {
            try { BladeLightingProtocol.ValidatePreparedStarlightRequest(GoldenFeature(0xFF, hex)); }
            catch (ArgumentException) { continue; }
            throw new InvalidOperationException($"Invalid prepared Starlight frame accepted: {hex}");
        }

        using var handle = new SafeFileHandle(IntPtr.Zero, false);
        int writes = 0, reads = 0;
        byte[] Run(byte[] command, params byte[] statuses)
        {
            writes = reads = 0;
            return ExecuteOnHandleAsync(handle, command, TimeSpan.Zero, 0, CancellationToken.None, false, "qa",
                directIo: true, featureIo: (_, report, write) =>
                {
                    if (write) writes++;
                    else
                    {
                        command.CopyTo(report, 0);
                        report[1] = statuses[Math.Min(reads++, statuses.Length - 1)];
                    }
                    return (true, 0);
                }).GetAwaiter().GetResult();
        }
        Check(Run(request, 1, 2)[1] == 2 && writes == 1 && reads == 2 && GetQueryAttempts(request) == 5,
            "busy reply is polled before reissuing a query");
        var overwritten = GoldenFeature(0x1F, "030F02");
        byte[] Displaced(byte[] command, byte[] receipt, int repeat)
        {
            writes = reads = 0;
            return ExecuteOnHandleAsync(handle, command, TimeSpan.Zero, command[0], CancellationToken.None, false, "qa",
                directIo: true, featureIo: (_, report, write) =>
                {
                    if (write) writes++;
                    else
                    {
                        (++reads <= repeat ? receipt : command).CopyTo(report, 0);
                        report[1] = 2;
                    }
                    return (true, 0);
                }).GetAwaiter().GetResult();
        }
        var resolved = Displaced(request, overwritten, 2);
        Check(resolved[2] == request[2] && reads == 3 && writes == 2, "only a displaced GET is resent");
        var writeRequest = GoldenFeature(0x12, "020704");
        _ = Displaced(writeRequest, overwritten, 2);
        Check(writes == 1 && reads == 3, "competing output never reissues a displaced write");
        try { Displaced(request, GoldenFeature(0x3F, "02030A"), 20); throw new InvalidOperationException("Latched conflict missed"); }
        catch (RazerEndpointContentionException) { Check(writes == 1 && reads == 16, "latched output drains without reissue"); }
        var stale = GoldenFeature(0x13, "020780");
        try { Displaced(writeRequest, stale, 10); throw new InvalidOperationException("Replayed an unconfirmed write"); }
        catch (RazerReportMismatchException) { Check(writes == 1 && reads == 10, "lost setter acknowledgment does not imply replay"); }
        _ = Displaced(GoldenFeature(0x12, "030F02"), stale, 10);
        Check(writes == 2 && reads == 11, "explicitly idempotent effects recover after a stale reply");
        try { Run(request, 5); throw new InvalidOperationException("Unsupported command accepted"); }
        catch (RazerCommandUnsupportedException) { Check(writes == 1 && reads == 1, "unsupported is terminal"); }
        try { Run(request, 3); throw new InvalidOperationException("Rejected command accepted"); }
        catch (RazerCommandRejectedException) { Check(writes == 5, "rejected command keeps its query budget"); }
        try { Run(request, 4); throw new InvalidOperationException("Silent command accepted"); }
        catch (RazerDeviceTimeoutException ex) { Check(!ex.IsRetryableBusy && writes == 5, "silence is not a busy receipt"); }
        try { Run(GoldenFeature(0x12, "010B0901"), 1); throw new InvalidOperationException("Busy control accepted"); }
        catch (RazerDeviceTimeoutException ex)
        {
            Check(ex.IsRetryableBusy && writes == 1 && reads == 10, "never replay a sensor start/stop after lost acknowledgement");
        }
    }
}
#endif
