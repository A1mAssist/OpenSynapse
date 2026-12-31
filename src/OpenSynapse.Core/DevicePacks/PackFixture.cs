using System.Text.Json;
using System.Text.Json.Serialization;

namespace OpenSynapse.Core.DevicePacks;

public sealed record PackFixture(string Id, PackMouseState? State)
{
    public PackKeyboardState? Keyboard { get; internal init; }
    public bool HasReading => State is not null || Keyboard is not null;
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
    internal static bool IsPath(string name) => name.Length is > 14 and <= 64 && name.StartsWith("fixtures/", StringComparison.Ordinal) &&
        name.EndsWith(".json", StringComparison.Ordinal) && name[9..^5].All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    private static byte[] Packet(PackJson json, int maxBytes)
    {
        if (json.Element.ValueKind != JsonValueKind.String || json.Element.GetString() is not { Length: >= 2 } text || text.Length > 2 * maxBytes ||
            text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit)) throw json.Error("report-hex");
        return Convert.FromHexString(text);
    }

    internal static PackFixture Verify(PackJson test, DevicePack pack)
    {
        var codec = pack.Program ?? throw test.Error("offline-protocol-required");
        var isKeyboard = pack.Keyboard is not null;
        test.Object("steps", "expect", "reject", "encode", "writeDpi");
        // An encoder may need zero or more preparation queries. Every supplied step must be consumed.
        var steps = test["steps"].Array(test.Has("encode") ? 0 : 1, 16);
        var index = 0;
        byte[] Reply(byte[] request)
        {
            if (index >= steps.Length) throw test.Error("missing-step");
            var step = steps[index++].Object("request", "response");
            if (!request.SequenceEqual(Packet(step["request"], pack.FixtureReportLimit))) throw step.Error("wrong-request");
            return Packet(step["response"], pack.FixtureReportLimit);
        }
        var id = test.Path[9..^5];
        if (test.Has("reject") == test.Has("expect") || test.Has("reject") && test.Has("encode")) throw test.Error("expected-outcome");
        if (test.Has("writeDpi") && (test.Has("encode") || !pack.Capabilities.EncodeCurrentDpi || !codec.CanReplayDpiWrite))
            throw test["writeDpi"].Error("unsupported-operation");
        PackMouseState? state = null;
        PackKeyboardState? keyboard = null;
        try
        {
            if (test.Has("encode"))
            {
                var frames = codec.Encode(test["encode"], Reply, isKeyboard);
                var expected = test["expect"].Array(frames.Length, frames.Length);
                for (int i = 0; i < frames.Length; i++)
                    if (!Packet(expected[i], pack.FixtureReportLimit).SequenceEqual(frames[i])) throw expected[i].Error("wrong-encoding");
            }
            else if (test.Has("writeDpi"))
            {
                codec.VerifyDpiWrite(test["writeDpi"], Reply);
                if (test.Has("reject") || !test["expect"].Boolean()) throw test.Error("unexpected-success");
            }
            else
            {
                var reading = codec.Execute(Reply);
                if (test.Has("reject")) throw test.Error("unexpected-success");
                if (isKeyboard) keyboard = reading.Keyboard;
                else state = reading.Mouse;
                var actual = state is null ? KeyboardFields(keyboard!, pack.FixtureVersionField) : JsonSerializer.SerializeToElement(new
                {
                    percent = state.BatteryPercent, charging = state.Charging, level = state.ChargeLevel?.ToString(),
                    hz = state.PollingRate, dpi = state.CurrentDpi is { } xy ? new[] { xy.X, xy.Y } : null,
                    active = state.Stages?.ActiveStage, stages = state.Stages?.Stages.Select(row => new[] { row.X, row.Y }),
                }, Options);
                if (!JsonElement.DeepEquals(actual, test["expect"].Element)) throw test["expect"].Error("state-mismatch");
            }
        }
        catch (InvalidDataException error)
        {
            if (!test.Has("reject") || test["reject"].Text() != error.Message) throw test.Error(error.Message);
        }
        catch (ArgumentOutOfRangeException) { throw test.Error("unsupported-value"); }
        if (index != steps.Length) throw test.Error("unused-step");
        return new(id, state) { Keyboard = keyboard };
    }

    private static JsonElement KeyboardFields(PackKeyboardState state, string? versionField)
    {
        var fields = JsonSerializer.SerializeToNode(state, Options)!.AsObject();
        if (versionField is not null && fields.Remove("version", out var version)) fields.Add(versionField, version);
        return JsonSerializer.SerializeToElement(fields);
    }

    internal static Dictionary<string, string> Fields(PackJson source)
    {
        var result = new Dictionary<string, string>();
        void Walk(JsonElement node, string key)
        {
            if (node.ValueKind == JsonValueKind.Object)
                foreach (var item in node.EnumerateObject()) Walk(item.Value, key + "." + item.Name);
            else if (node.ValueKind == JsonValueKind.Array)
            {
                var i = 0;
                foreach (var item in node.EnumerateArray()) Walk(item, $"{key}[{i++}]");
            }
            else result[key] = node.ToString();
        }
        Walk(source.Element, source.Path);
        return result;
    }
}
