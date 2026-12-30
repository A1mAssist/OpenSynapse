namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidReportSequence(HidReportSequence.Step[] steps)
{
    internal sealed record Step(HidReportExchange Report, (int Offset, byte Min, byte Max)[] Guards, HashSet<int> Occupied);

    internal int Count => steps.Length;
    internal int LengthAt(int index) => steps[index].Report.Length;
    internal HashSet<int> OccupiedAt(int index) => steps[index].Occupied;

    internal static HidReportSequence Parse(PackJson definition, bool write, out int finalLength, out HashSet<int> occupied)
    {
        var result = Parse(definition, write, 4);
        finalLength = result.LengthAt(result.Count - 1);
        occupied = result.OccupiedAt(result.Count - 1);
        return result;
    }

    internal static HidReportSequence Parse(PackJson definition, bool write, int maxSteps)
    {
        var steps = definition.Array(1, maxSteps);
        int? previousLength = null;
        var output = new Step[steps.Length];
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i].Object("request", "response");
            var response = step["response"].Object("length", "equals", "checksum", "echo", "guards");
            var taken = new HashSet<int>();
            var report = HidReportExchange.Parse(step["request"], response, taken, previousLength: previousLength,
                allowInput: write && i == steps.Length - 1);
            if (write && i == steps.Length - 1 && !report.HasInput) throw step["request"].Error("input-required");
            var length = report.Length;
            (int Offset, byte Min, byte Max)[] guards = response.Has("guards")
                ? response["guards"].Array(1, length).Select(guard =>
                {
                    guard.Object("offset", "min", "max");
                    var offset = guard["offset"].Integer(0, length - 1);
                    if (!taken.Add(offset)) throw guard["offset"].Error("overlap");
                    var min = guard["min"].Byte();
                    return (offset, min, (byte)guard["max"].Integer(min, byte.MaxValue));
                }).ToArray() : [];
            output[i] = new(report, guards, taken);
            previousLength = length;
        }
        return new(output);
    }

    internal byte[] Run(Func<byte[], byte[]> exchange, ushort input = 0, Action<int, byte[]>? capture = null)
    {
        byte[] reply = [];
        for (var i = 0; i < steps.Length; i++)
        {
            var step = steps[i];
            reply = step.Report.Run(exchange, reply, input);
            foreach (var (index, min, max) in step.Guards)
                if (reply[index] < min || reply[index] > max) throw new InvalidDataException($"response.guard[{index}]");
            capture?.Invoke(i, reply);
        }
        return reply;
    }
}
