using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidScalarDpi(HidReportSequence read, int offset, PackDpiLimits limits, HidReportSequence? write)
{
    internal static HidScalarDpi Parse(PackJson operations, PackCapabilities caps)
    {
        var get = operations[CapabilityIds.CurrentDpiGet].Object("steps", "result");
        var limits = caps.CurrentDpi!;
        if (limits.IndependentAxes) throw get.Error("scalar-dpi-required");
        var read = HidReportSequence.Parse(get["steps"], false, out var length, out var occupied);
        var result = get["result"].Object("offset", "type");
        result["type"].Require("u16be");
        var index = result["offset"].Integer(0, length - 2);
        if (occupied.Contains(index) || occupied.Contains(index + 1)) throw result["offset"].Error("overlap");
        var write = caps.EncodeCurrentDpi ? HidReportSequence.Parse(
            operations[CapabilityIds.CurrentDpiSet].Object("steps")["steps"], true, out _, out _) : null;
        return new(read, index, limits, write);
    }

    internal HidReportSequence Read { get; } = read.OnResult((state, frame) =>
    {
        var dpi = BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(offset));
        if (!limits.Accepts(dpi, dpi)) throw new InvalidDataException("response.dpi");
        state.Mouse = state.Mouse with { CurrentDpi = (dpi, dpi) };
    });

    internal bool CanWrite => write is not null;

    internal void Write(Func<byte[], byte[]> exchange, int x, int y)
    {
        if (write is null) throw new InvalidDataException("current-dpi.set: unsupported-operation");
        if (!limits.Accepts(x, y)) throw new ArgumentOutOfRangeException(nameof(x));
        write.Run(exchange, checked((ushort)x));
    }
}
