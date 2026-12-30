using System.Buffers.Binary;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidScalarRead(HidScalarRead.Step[] steps, int offset, PackDpiLimits limits) : IOfflineMouseProtocol
{
    internal sealed record Step(HidReportExchange Report, (int Offset, byte Min, byte Max)[] Guards);

    internal static HidScalarRead Parse(PackJson operation, PackDpiLimits limits)
    {
        if (limits.IndependentAxes) throw operation.Error("scalar-dpi-required");
        var steps = operation.Object("steps", "result")["steps"].Array(1, 4);
        int? previousLength = null;
        var taken = new HashSet<int>();
        var output = new Step[steps.Length];
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i].Object("request", "response");
            var response = step["response"].Object("length", "equals", "checksum", "echo", "guards");
            taken.Clear();
            var report = HidReportExchange.Parse(step["request"], response, taken, previousLength: previousLength);
            var length = response["length"].Integer(1, 64);
            (int Offset, byte Min, byte Max)[] guards = response.Has("guards")
                ? response["guards"].Array(1, length).Select(guard =>
                {
                    guard.Object("offset", "min", "max");
                    var offset = guard["offset"].Integer(0, length - 1);
                    if (!taken.Add(offset)) throw guard["offset"].Error("overlap");
                    var min = guard["min"].Byte();
                    return (offset, min, (byte)guard["max"].Integer(min, byte.MaxValue));
                }).ToArray() : [];
            output[i] = new(report, guards);
            previousLength = length;
        }
        var result = operation["result"].Object("offset", "type");
        result["type"].Require("u16be");
        var index = result["offset"].Integer(0, previousLength!.Value - 2);
        if (taken.Contains(index) || taken.Contains(index + 1)) throw result["offset"].Error("overlap");
        return new(output, index, limits);
    }

    public PackMouseState Replay(Func<byte[], byte[]> exchange)
    {
        byte[] reply = [];
        foreach (var step in steps)
        {
            reply = step.Report.Run(exchange, reply);
            foreach (var (index, min, max) in step.Guards)
                if (reply[index] < min || reply[index] > max) throw new InvalidDataException($"response.guard[{index}]");
        }
        var dpi = BinaryPrimitives.ReadUInt16BigEndian(reply.AsSpan(offset));
        if (!limits.Accepts(dpi, dpi)) throw new InvalidDataException("response.dpi");
        return new(CurrentDpi: (dpi, dpi));
    }
}
