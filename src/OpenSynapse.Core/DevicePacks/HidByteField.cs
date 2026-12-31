using System.Numerics;

namespace OpenSynapse.Core.DevicePacks;

internal readonly record struct HidByteField(int Offset, byte Mask, int Shift)
{
    internal int Read(ReadOnlySpan<byte> bytes) => (bytes[Offset] & Mask) >> Shift;

    internal static HidByteField Parse(PackJson field, int length)
    {
        var offset = field["offset"].Integer(0, length - 1);
        var mask = (byte)field["mask"].Integer(1, byte.MaxValue);
        var shift = BitOperations.TrailingZeroCount((uint)mask);
        var bits = mask >> shift;
        if ((bits & (bits + 1)) != 0) throw field["mask"].Error("contiguous-bits-required");
        return new(offset, mask, shift);
    }
}
