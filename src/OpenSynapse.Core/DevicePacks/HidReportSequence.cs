namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidReportSequence(HidReportSequence.Step[] steps)
{
    internal sealed record Step(HidReportExchange Report, (int Offset, byte Min, byte Max)[] Guards);

    internal static HidReportSequence Parse(PackJson definition, bool write, out int finalLength, out HashSet<int> occupied)
    {
        var steps = definition.Array(1, 4);
        int? previousLength = null;
        var taken = new HashSet<int>();
        var output = new Step[steps.Length];
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i].Object("request", "response");
            var response = step["response"].Object("length", "equals", "checksum", "echo", "guards");
            taken.Clear();
            var report = HidReportExchange.Parse(step["request"], response, taken, previousLength: previousLength,
                allowInput: write && i == steps.Length - 1);
            if (write && i == steps.Length - 1 && !report.HasInput) throw step["request"].Error("input-required");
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
        finalLength = previousLength!.Value;
        occupied = taken;
        return new(output);
    }

    internal byte[] Run(Func<byte[], byte[]> exchange, ushort input = 0)
    {
        byte[] reply = [];
        foreach (var step in steps)
        {
            reply = step.Report.Run(exchange, reply, input);
            foreach (var (index, min, max) in step.Guards)
                if (reply[index] < min || reply[index] > max) throw new InvalidDataException($"response.guard[{index}]");
        }
        return reply;
    }
}
