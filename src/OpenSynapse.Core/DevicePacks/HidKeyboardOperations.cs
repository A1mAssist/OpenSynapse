using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// The JSON orders the reads and binds commands to capabilities. No endpoint is acquired here.
internal static class HidKeyboardOperations
{
    internal static DeclarativeHidProtocol Compile(PackJson definition, PackJson spec, PackJson caps)
    {
        definition.Object("frame", "read", "write");
        List<string> parameters = ["id", "major"];
        List<string> capabilities = [];
        var frame = new Frame(definition, spec, parameters);
        var reads = new List<HidReportSequence>();
        var targets = new HashSet<string>();
        var slots = 0;
        var layers = 0;
        (byte Layer, byte Row, byte Column)[] cells = [];
        foreach (var step in definition["read"].Array(1, 5))
        {
            step.Object("target", "request", "echo", "echoError", "error", "result");
            var target = step["target"].Identifier();
            if (!targets.Add(target)) throw step.Error("duplicate-target");
            var request = frame.Parse(step["request"], target == "keys" ? 3 : null);
            var length = frame.Length ?? request.Length;
            var echo = step["echo"].Array(1, length).Select(x => x.Integer(0, length - 1)).ToArray();
            var occupied = echo.ToHashSet();
            if (!occupied.Contains(0) || occupied.Count != echo.Length) throw step["echo"].Error("invalid-echo-offsets");
            var echoError = step["echoError"].Identifier();
            var error = step.Has("error") ? step["error"].Identifier() : "response.value";
            var result = step["result"];
            void Read(Action<HidReportState, byte[]> decode, byte[]? address = null)
            {
                var packet = frame.Wrap(request.Encode(address));
                var report = new HidReportExchange(new(packet, null, null, false), length, new Dictionary<int, byte> { [0] = packet[0] },
                    null, null, echo.Select(i => (i, i)).ToArray(), headerError: echoError);
                reads.Add(HidReportSequence.Single(report, decode));
            }

            switch (target)
            {
                case "profile":
                    var map = HidByteLookup.Parse(result, length, 1, 16, occupied);
                    slots = map.Entries.Length;
                    if (!map.Entries.Select(x => x.Value).Order().SequenceEqual(Enumerable.Range(1, slots)))
                        throw result.Error("noncontiguous-slots");
                    capabilities.Add("profile.get");
                    caps["profile.get"].Object("slots")["slots"].Integer(slots, slots);
                    Read((s, data) => s.Keyboard = s.Keyboard with { Profile = map.Read(data) ?? throw new InvalidDataException(error) });
                    break;
                case "power":
                    result.Object("percentOffsets", "charging", "optional");
                    parameters.Add("percentOffset");
                    var offsets = result["percentOffsets"].Array(1, length).Select(x => x.Integer(1, length - 1)).ToArray();
                    if (offsets.Any(i => !occupied.Add(i))) throw result["percentOffsets"].Error("overlap");
                    var charging = HidByteLookup.Parse(result["charging"], length, 0, 1, occupied);
                    var optional = result.Has("optional") && result["optional"].Boolean();
                    if (!spec.Has("percentOffset"))
                    {
                        if (optional && !caps.Has(CapabilityIds.BatteryGet)) break;
                        throw spec.Error("missing-battery-offset");
                    }
                    var offset = spec["percentOffset"].Byte();
                    if (!offsets.Contains(offset)) throw spec.Error("battery-offset");
                    capabilities.Add(CapabilityIds.BatteryGet);
                    caps[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
                    Read((s, data) =>
                    {
                        if (data[offset] > 100 || charging.Read(data) is not { } code) throw new InvalidDataException(error);
                        s.Keyboard = s.Keyboard with { Percent = data[offset], Charging = code == 1 };
                    });
                    break;
                case "version":
                    result.Object("type", "offset", "values");
                    var version = Scalar(result, length, occupied);
                    var allowed = result["values"].Array(1, 16).Select(x => x.Integer(1, ushort.MaxValue)).ToArray();
                    Read((s, data) =>
                    {
                        var value = version(data);
                        if (!allowed.Contains(value)) throw new InvalidDataException(error);
                        s.Keyboard = s.Keyboard with { Version = value };
                    });
                    break;
                case "layers":
                    result.Object("type", "offset", "max");
                    var count = Scalar(result, length, occupied);
                    layers = result["max"].Integer(1, byte.MaxValue);
                    Read((s, data) =>
                    {
                        var value = count(data);
                        if (value < 1 || value > layers || cells.Any(cell => cell.Layer >= value)) throw new InvalidDataException(error);
                        s.Keyboard = s.Keyboard with { Layers = value, Keys = new PackKeyReading[cells.Length] };
                    });
                    break;
                case "keys":
                    if (layers == 0) throw step.Error("layers-required");
                    result.Object("type", "offset", "assignment", "cells", "rows", "columns");
                    var key = Scalar(result, length, occupied);
                    capabilities.Add(CapabilityIds.ObmAssignmentGet);
                    caps[CapabilityIds.ObmAssignmentGet].Object("type")["type"].Require(result["assignment"].Identifier());
                    parameters.Add("cells");
                    var rows = result["rows"].Integer(1, byte.MaxValue);
                    var columns = result["columns"].Integer(1, byte.MaxValue);
                    cells = spec["cells"].Array(1, result["cells"].Integer(1, 16)).Select(cell =>
                    {
                        var xyz = cell.Array(3, 3);
                        return ((byte)xyz[0].Integer(0, layers - 1), (byte)xyz[1].Integer(0, rows - 1), (byte)xyz[2].Integer(0, columns - 1));
                    }).ToArray();
                    if (cells.Distinct().Count() != cells.Length) throw spec.Error("duplicate-cell");
                    if (step["request"]["copy"].Array(3, 3).Any(b => !echo.Contains(frame.Offset + b["offset"].Byte())))
                        throw step["echo"].Error("missing-address-echo");
                    foreach (var (cell, i) in cells.Select((cell, i) => (cell, i)))
                        Read((s, data) => s.Keyboard.Keys![i] = new(cell.Layer, cell.Row, cell.Column, key(data)),
                            [cell.Layer, cell.Row, cell.Column]);
                    break;
                default: throw step["target"].Error("unsupported-value");
            }
        }
        if (reads.Count is < 1 or > 16 || cells.Length == 0 && (layers != 0 || targets.Contains("version")))
            throw definition["read"].Error("invalid-sequence");
        var read = HidReportSequence.Join([.. reads]);
        var encoders = new Dictionary<string, Func<PackJson, HidReportEncoding>>();
        if (definition.Has("write"))
        {
            var write = definition["write"].Object("profile.set", CapabilityIds.KeyboardEffectSet, CapabilityIds.ObmAssignmentSet);
            if (write.Has("profile.set"))
            {
                capabilities.Add("profile.set");
                caps["profile.set"].Object("verify")["verify"].Require("offline");
                var operation = write["profile.set"].Object("request", "codes");
                var codes = operation["codes"].Array(slots, slots).Select(x => x.Byte()).ToArray();
                if (slots == 0 || codes.Distinct().Count() != slots) throw operation.Error("invalid-slot-codes");
                Bind("profile", operation, 1, a => [codes[a.Object("profile")["profile"].Integer(1, slots) - 1]]);
            }
            if (write.Has(CapabilityIds.KeyboardEffectSet))
            {
                capabilities.Add(CapabilityIds.KeyboardEffectSet);
                caps[CapabilityIds.KeyboardEffectSet].Object("mode")["mode"].Require("static");
                var operation = write[CapabilityIds.KeyboardEffectSet].Object("request", "speeds", "maxBrightness", "reservedColor");
                byte[] prefix = [];
                if (operation.Has("speeds"))
                {
                    parameters.Add("staticSpeed");
                    var speeds = operation["speeds"].Array(1, 16).Select(x => x.Byte()).ToArray();
                    prefix = [spec["staticSpeed"].Byte()];
                    if (!speeds.Contains(prefix[0])) throw spec.Error("keyboard-layout");
                }
                var max = operation["maxBrightness"].Byte();
                var reserved = operation.Has("reservedColor") ? operation["reservedColor"].Object("rgb", "error") : (PackJson?)null;
                var forbidden = reserved?["rgb"].Array(3, 3).Select(x => x.Byte()).ToArray();
                var reason = reserved?["error"].Identifier();
                Bind("rgb", operation, prefix.Length + 4, a =>
                {
                    var rgb = a.Object("rgb", "brightness")["rgb"].Array(3, 3).Select(c => c.Byte()).ToArray();
                    if (forbidden is not null && rgb.SequenceEqual(forbidden)) throw a.Error(reason!);
                    return [.. prefix, (byte)a["brightness"].Integer(0, max), .. rgb];
                });
            }
            if (write.Has(CapabilityIds.ObmAssignmentSet))
            {
                if (cells.Length == 0) throw write.Error("keys-required");
                capabilities.Add(CapabilityIds.ObmAssignmentSet);
                caps[CapabilityIds.ObmAssignmentSet].Object("verify")["verify"].Require("offline");
                Bind("cell", write[CapabilityIds.ObmAssignmentSet].Object("request"), 5, a =>
                {
                    var cell = cells[a.Object("cell", "code")["cell"].Integer(0, cells.Length - 1)];
                    var code = a["code"].Integer(0, ushort.MaxValue);
                    return [cell.Layer, cell.Row, cell.Column, (byte)(code >> 8), (byte)code];
                }, read);
            }
        }
        spec.Object([.. parameters]);
        caps.Object([.. capabilities]);
        return new(read) { KeyboardWrite = encoders.Count == 0 ? null : Encode };

        void Bind(string action, PackJson operation, int count, Func<PackJson, byte[]> inputs, HidReportSequence? prepare = null)
        {
            var request = frame.Parse(operation["request"], count);
            encoders.Add(action, a => new(prepare, [new(frame.Wrap(request.Encode(inputs(a))), null, null, false)], null));
        }

        HidReportEncoding Encode(PackJson action)
        {
            action.Object("profile", "rgb", "brightness", "cell", "code");
            foreach (var (key, encode) in encoders)
                if (action.Has(key)) return encode(action);
            throw action.Error("unsupported-operation");
        }
    }

    private static Func<byte[], ushort> Scalar(PackJson field, int length, HashSet<int> occupied)
    {
        var type = field["type"].Text();
        var offset = field["offset"].Integer(1, length - (type == "u8" ? 1 : 2));
        if (occupied.Contains(offset) || type != "u8" && occupied.Contains(offset + 1)) throw field.Error("overlap");
        return type switch
        {
            "u8" => data => data[offset],
            "u16be" => data => BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(offset)),
            "u16le" => data => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset)),
            _ => throw field["type"].Error("unsupported-value"),
        };
    }

    // Command offsets are relative to the payload. Echoes and fields refer to the complete report.
    private sealed class Frame
    {
        private readonly HidReportRequest? _header;
        internal int Offset { get; }
        internal int? Length => _header?.Length;

        internal Frame(PackJson definition, PackJson spec, List<string> parameters)
        {
            if (!definition.Has("frame")) return;
            parameters.AddRange(["reportId", "length"]);
            var frame = definition["frame"].Object("reports", "commandOffset");
            var reports = frame["reports"].Array(1, 16).Select(x => HidReportRequest.Parse(x, 65, null, null)).ToArray();
            Offset = frame["commandOffset"].Integer(1, reports.Min(r => r.Length) - 1);
            var reportId = spec["reportId"].Byte();
            var length = spec["length"].Integer(1, 65);
            var selected = reports.Where(r => r.Length == length && r.Encode()[0] == reportId).ToArray();
            if (selected.Length != 1) throw spec.Error("keyboard-layout");
            _header = selected[0];
        }

        internal HidReportRequest Parse(PackJson request, int? inputs)
        {
            var command = HidReportRequest.Parse(request, (Length ?? 65) - Offset, inputs, null);
            if (inputs is int n && request["copy"].Array(n, n).DistinctBy(x => x["fromOffset"].Byte()).Count() != n)
                throw request.Error("incomplete-input");
            return command;
        }

        internal byte[] Wrap(byte[] command)
        {
            if (_header is null) return command;
            var packet = _header.Encode();
            command.CopyTo(packet, Offset);
            return packet;
        }
    }
}
