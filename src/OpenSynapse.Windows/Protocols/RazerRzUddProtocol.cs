using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerRzUddProtocol
{
    internal const uint EnumerateIoctl = 0x88883000;
    internal const uint ControlIoctl = 0x88883004;
    internal const uint ReadInputIoctl = 0x88883008;
    internal const int EventLength = 64;

    // The official driver uses %016x, which formats the low DWORD even on x64.
    internal static string DevicePath(ulong identity) => @"\\.\Razer_" + unchecked((uint)identity).ToString("x16");

    internal static byte[] Enumerate(uint index)
    {
        var data = new byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 2);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16), index);
        return data;
    }

    internal static byte[] ControlCommand(uint command)
    {
        var data = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8), 3);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), command);
        return data;
    }

    internal static int Status(ReadOnlySpan<byte> reply)
    {
        if (reply.Length < 8) throw new InvalidDataException("The legacy keypad reply has no status.");
        return BinaryPrimitives.ReadInt32LittleEndian(reply);
    }

    internal static void CheckStatus(ReadOnlySpan<byte> reply, string device = "Legacy keypad")
    {
        var status = Status(reply);
        if (status < 0) throw new IOException($"{device} driver returned NTSTATUS 0x{status:X8}.");
    }
}
