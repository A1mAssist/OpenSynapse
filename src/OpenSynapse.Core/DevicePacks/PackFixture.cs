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

    private static byte[] Packet(PackJson json)
    {
        if (json.Element.ValueKind != JsonValueKind.String || json.Element.GetString() is not { Length: >= 2 and <= 130 } text ||
            text.Length % 2 != 0 || !text.All(char.IsAsciiHexDigit)) throw json.Error("report-hex");
        return Convert.FromHexString(text);
    }

    internal static PackFixture Verify(PackJson test, DevicePack pack)
    {
        if (!pack.IsOfflineProtocol) throw test.Error("offline-protocol-required");
        var codec = pack.OfflineProtocol;
        test.Object("steps", "expect", "reject", "encode", "writeDpi");
        // ROG rate changes encode directly; selection and HID++ still require their exact reads.
        var steps = test["steps"].Array(test.Has("encode") ? 0 : 1, 16);
        var index = 0;
        byte[] Reply(byte[] request)
        {
            if (index >= steps.Length) throw test.Error("missing-step");
            var step = steps[index++].Object("request", "response");
            if (!request.SequenceEqual(Packet(step["request"]))) throw step.Error("wrong-request");
            return Packet(step["response"]);
        }
        var id = test.Path[9..^5];
        if (test.Has("reject") == test.Has("expect") || test.Has("reject") && test.Has("encode")) throw test.Error("expected-outcome");
        if (test.Has("writeDpi") && (test.Has("encode") || !pack.Capabilities.EncodeCurrentDpi || codec is not DeclarativeHidProtocol))
            throw test["writeDpi"].Error("unsupported-operation");
        PackMouseState? state = null;
        PackKeyboardState? keyboard = null;
        try
        {
            if (pack.Keyboard is { } keys)
            {
                if (test.Has("encode"))
                {
                    var frame = keys.Encode(test["encode"], Reply);
                    if (!Packet(test["expect"].Array(1, 1)[0]).SequenceEqual(frame)) throw test.Error("wrong-encoding");
                }
                else
                {
                    keyboard = keys.Replay(Reply);
                    if (test.Has("reject")) throw test.Error("unexpected-success");
                    var actual = JsonSerializer.SerializeToElement(keyboard, Options);
                    if (!JsonElement.DeepEquals(actual, test["expect"].Element)) throw test["expect"].Error("state-mismatch");
                }
            }
            else if (test.Has("encode"))
            {
                var action = test["encode"].Object("dpi", "hz", "stage");
                if (action.Element.EnumerateObject().Count() != 1) throw action.Error("one-operation");
                byte[][] frames;
                if (codec is LogitechHidPlusProtocol logi && action.Has("dpi"))
                {
                    var xy = action["dpi"].Array(2, 2);
                    frames = [logi.EncodeCurrentDpi(Reply, xy[0].Integer(1, 65535), xy[1].Integer(1, 65535))];
                }
                else if (codec is LogitechHidPlusProtocol hid && action.Has("hz"))
                    frames = [hid.EncodePolling(Reply, action["hz"].Integer(1, 8000))];
                else if (codec is MchoseMouseProtocol mchose && action.Has("hz"))
                    frames = [mchose.EncodeRate(Reply, action["hz"].Integer(1, 8000))];
                else if (codec is DeclarativeHidProtocol hidReport && !action.Has("dpi"))
                    frames = action.Has("hz") ? hidReport.EncodePolling(Reply, action["hz"].Integer(1, 8000))
                        : hidReport.EncodeStage(Reply, action["stage"].Byte());
                else if (codec is AsusRogProtocol rog && !action.Has("dpi"))
                {
                    var (change, commit) = action.Has("hz")
                        ? rog.EncodePolling(action["hz"].Integer(1, 8000))
                        : rog.EncodeSelection(rog.Replay(Reply).Stages!, action["stage"].Byte());
                    frames = [change, commit];
                }
                else throw action.Error("unsupported-operation");
                var expected = test["expect"].Array(frames.Length, frames.Length);
                for (int i = 0; i < frames.Length; i++)
                    if (!Packet(expected[i]).SequenceEqual(frames[i])) throw expected[i].Error("wrong-encoding");
            }
            else if (test.Has("writeDpi"))
            {
                var xy = test["writeDpi"].Array(2, 2);
                var x = xy[0].Integer(1, 65535);
                var y = xy[1].Integer(1, 65535);
                var hid = (DeclarativeHidProtocol)codec!;
                hid.ReplayDpiWrite(Reply, x, y);
                if (hid.ReplayDpiRead(Reply) != (x, y)) throw new InvalidDataException("response.dpi-readback");
                if (test.Has("reject") || !test["expect"].Boolean()) throw test.Error("unexpected-success");
            }
            else
            {
                state = codec!.Replay(Reply);
                if (test.Has("reject")) throw test.Error("unexpected-success");
                var actual = JsonSerializer.SerializeToElement(new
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
