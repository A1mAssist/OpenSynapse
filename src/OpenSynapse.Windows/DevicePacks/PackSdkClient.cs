using System.Buffers.Binary;
using System.Collections.Immutable;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.DevicePacks;

/// <summary>Offline-only, host-owned adapter. A pack cannot select a program, command or transport.</summary>
internal static class PackSdkClient
{
    internal const string WorkerSwitch = "--device-pack-sdk-worker";
    private const byte Version = 1, ModelD = 1;
    private const int Payload = 131, Reply = 4 + Payload, Capacity = Reply + 8 + 4 * 6;
    private static readonly SemaphoreSlim Gate = new(1, 1);

    internal static async Task<PackMouseState> DecodeModelDAsync(ReadOnlyMemory<byte> report,
        CancellationToken cancellation = default)
    {
        if (report.Length != Payload && report.Length != GloriousModelDProtocol.Target.FeatureReportLength)
            throw new InvalidDataException("sdk.report-length");
        await Gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            // The codec needs only the header, polling rate and eight XY slots; omit the rest of the profile.
            var input = new byte[Payload];
            report.Span[..29].CopyTo(input);
            return await Task.Run(() => Exchange(input, Version, ModelD, cancellation), cancellation).ConfigureAwait(false);
        }
        finally { Gate.Release(); }
    }

    private static PackMouseState Exchange(byte[] input, byte version, byte command, CancellationToken cancellation)
    {
        using var section = MemoryMappedFile.CreateNew(null, Capacity, MemoryMappedFileAccess.ReadWrite);
        using var view = section.CreateViewAccessor(0, Capacity);
        view.Write(0, version);
        view.Write(1, command);
        view.Write(2, checked((ushort)input.Length));
        view.WriteArray(4, input, 0, input.Length);
        var code = PackSdkSandbox.Run(section.SafeMemoryMappedFileHandle, cancellation);
        if (code is 64 or 65 or 66) throw new InvalidDataException($"sdk.rejected:{code}");
        if (code != 0) throw new IOException($"sdk.worker:{code}");
        var reply = new byte[Capacity - Reply];
        view.ReadArray(Reply, reply, 0, reply.Length);
        return ParseReply(reply);
    }

    private static PackMouseState ParseReply(ReadOnlySpan<byte> reply)
    {
        var count = reply[4];
        var active = reply[5];
        var hz = BinaryPrimitives.ReadUInt16LittleEndian(reply[6..]);
        if (reply[0] != Version || reply[1] != ModelD || count > 6 ||
            BinaryPrimitives.ReadUInt16LittleEndian(reply[2..]) != 4 + 4 * count ||
            hz is not (0 or 125 or 250 or 500 or 1000) || count == 0 && (active != 0 || hz == 0))
            throw new InvalidDataException("sdk.reply");
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(count);
        for (byte i = 0; i < count; i++)
        {
            var row = reply[(8 + 4 * i)..];
            rows.Add(new((byte)(i + 1), BinaryPrimitives.ReadUInt16LittleEndian(row), BinaryPrimitives.ReadUInt16LittleEndian(row[2..])));
        }
        var stages = count == 0 ? null : new PackStageTable(active, rows.MoveToImmutable());
        if (stages is not null && !stages.Fits(GloriousModelDProtocol.DpiRange)) throw new InvalidDataException("sdk.stages");
        return new(Stages: stages, PollingRate: hz == 0 ? null : hz);
    }

    internal static int RunWorker(nint section)
    {
        if (!PackSdkSandbox.IsWorker()) return 67;
        var memory = MapViewOfFile(section, 6, 0, 0, Capacity);
        if (memory == 0) return 68;
        try
        {
            if (Marshal.ReadByte(memory) != Version) return 64;
            var command = Marshal.ReadByte(memory, 1);
#if DEBUG
            if (command == 250) TerminateProcess(-1, 90);
            if (command == 251) Thread.Sleep(Timeout.Infinite);
            if (command == 252) return 0;
#endif
            if (command != ModelD || Marshal.ReadInt16(memory, 2) != Payload) return 65;
            var data = new byte[Payload];
            Marshal.Copy(memory + 4, data, 0, Payload);
            var (stages, hz) = GloriousModelDProtocol.DecodeConfiguration(data,
                new(PackBatteryUnit.None, GloriousModelDProtocol.DpiRange, PackStageSwitch.None, true, []));
            var reply = new byte[Capacity - Reply];
            reply[0] = Version;
            reply[1] = ModelD;
            reply[4] = checked((byte)(stages?.Stages.Length ?? 0));
            reply[5] = stages?.ActiveStage ?? 0;
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(2), (ushort)(4 + 4 * reply[4]));
            BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(6), checked((ushort)(hz ?? 0)));
            foreach (var row in stages?.Stages ?? [])
            {
                var offset = 8 + (row.Number - 1) * 4;
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(offset), checked((ushort)row.X));
                BinaryPrimitives.WriteUInt16LittleEndian(reply.AsSpan(offset + 2), checked((ushort)row.Y));
            }
            Marshal.Copy(reply, 0, memory + Reply, reply.Length);
            return 0;
        }
        catch (InvalidDataException) { return 66; }
        finally { UnmapViewOfFile(memory); }
    }

    [DllImport("kernel32.dll")]
    private static extern nint MapViewOfFile(nint section, uint access, uint high, uint low, nuint bytes);
    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(nint memory);

#if DEBUG
    [DllImport("kernel32.dll")]
    private static extern bool TerminateProcess(nint currentProcess, int code);

    internal static void VerifyIsolation(byte[] data)
    {
        Reject<InvalidDataException>(() => Exchange(data, 2, ModelD, default), "sdk.rejected:64");
        Reject<InvalidDataException>(() => Exchange(data, Version, 2, default), "sdk.rejected:65");
        Reject<InvalidDataException>(() => Exchange(data[..^1], Version, ModelD, default), "sdk.rejected:65");
        Reject<InvalidDataException>(() => Exchange(new byte[Payload], Version, ModelD, default), "sdk.rejected:66");
        Reject<IOException>(() => Exchange(data, Version, 250, default), "sdk.worker:90");
        Reject<InvalidDataException>(() => Exchange(data, Version, 252, default), "sdk.reply");
        Reject<TimeoutException>(() => Exchange(data, Version, 251, default), "sdk.deadline");
        Reject<InvalidDataException>(() => ParseReply([Version, ModelD, 8, 0, 1, 1, 0, 0, 1, 0, 1, 0]), "sdk.stages");

        static void Reject<T>(Action operation, string reason) where T : Exception
        {
            try { operation(); }
            catch (T error) when (error.Message == reason) { return; }
            throw new InvalidOperationException(reason);
        }
    }
#endif
}
