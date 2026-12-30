namespace OpenSynapse.Core.DevicePacks;

// A replay owns its decoded fields and scratch space. Compiled steps contain no session state.
internal sealed class HidReportState
{
    internal PackMouseState Mouse { get; set; } = new();
    internal PackKeyboardState Keyboard { get; set; } = new();
    internal (int Slot, int Active, int Count) Profile { get; set; }
    internal System.Collections.Immutable.ImmutableArray<(byte R, byte G, byte B)> Colors { get; set; } = [];
    private HashSet<byte>? _indices;
    internal bool ReserveIndex(byte index) => (_indices ??= []).Add(index);
    internal byte[] Reply { get; set; } = [];
}

internal sealed class HidReportSequence(HidReportSequence.Step[] steps)
{
    internal sealed record Step(HidReportExchange Report, (int Offset, byte Min, byte Max)[] Guards, HashSet<int> Occupied,
        Action<HidReportState, byte[]>? Decode = null);

    private readonly Step[] _steps = steps;

    internal static HidReportSequence Single(HidReportExchange report, Action<HidReportState, byte[]>? decode = null) =>
        new([new(report, [], [], decode)]);

    internal static HidReportSequence Join(params HidReportSequence?[] sections) =>
        new([.. sections.OfType<HidReportSequence>().SelectMany(s => s._steps)]);

    internal HidReportSequence OnResult(Action<HidReportState, byte[]> decode) =>
        new([.. _steps[..^1], _steps[^1] with { Decode = _steps[^1].Decode + decode }]);

    internal HidReportSequence OnPage(Action<HidReportState, int, byte[]> decode) => new([.. _steps.Select((step, i) =>
        step with { Decode = step.Decode + ((state, frame) => decode(state, i, frame)) })]);

    internal int Count => _steps.Length;
    internal int LengthAt(int index) => _steps[index].Report.Length;
    internal HashSet<int> OccupiedAt(int index) => _steps[index].Occupied;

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

    internal HidReportState Run(Func<byte[], byte[]> exchange, ushort input = 0, Func<string, string>? responseError = null,
        (int Offset, byte Value)? address = null)
    {
        var state = new HidReportState();
        foreach (var step in _steps)
        {
            var report = step.Report;
            var frame = report.Request.Encode(state.Reply, input);
            if (address is { } slot) frame[slot.Offset] = slot.Value;
            // A transport may reuse the request buffer. Retain the original bytes for echo checks only.
            var reply = exchange(report.EchoesRequest ? [.. frame] : frame);
            try
            {
                reply = report.Check(reply, frame);
                foreach (var (index, min, max) in step.Guards)
                    if (reply[index] < min || reply[index] > max) throw new InvalidDataException($"response.guard[{index}]");
                step.Decode?.Invoke(state, reply);
                state.Reply = reply;
            }
            catch (InvalidDataException error) when (responseError is not null)
            {
                throw new InvalidDataException(responseError(error.Message), error);
            }
        }
        return state;
    }
}
