using System.Text.Json;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerMatrixWire
{
    private static readonly PackJson Definition = TrustedHidData.Load("razer-matrix").Object("rows", "effects", "controls");
    private static readonly Dictionary<string, (HidFeatureCommand Command, PayloadTemplate Template)> ControlFormats =
        Formats(Definition["controls"], entry =>
        {
            entry.Object("command", "bytes");
            var command = HidFeatureCommand.Parse(entry["command"]);
            return (command, new PayloadTemplate(entry["bytes"], 0, command.Size));
        });
    private static readonly Dictionary<string, RowFormat> Rows = Formats(Definition["rows"], entry => new RowFormat(entry));
    private static readonly Dictionary<string, EffectsFormat> Effects = Formats(Definition["effects"], entry => new EffectsFormat(entry));

    private static Dictionary<string, T> Formats<T>(PackJson table, Func<PackJson, T> decode)
    {
        if (table.Element.ValueKind != JsonValueKind.Object) throw table.Error("object-required");
        return table.Element.EnumerateObject().ToDictionary(item => item.Name, item => decode(table[item.Name]), StringComparer.Ordinal);
    }

    internal static RowFormat Row(string name) => Rows.TryGetValue(name, out var row) ? row : throw Definition.Error("unknown-row-format");
    internal static EffectsFormat Effect(string name) => Effects.TryGetValue(name, out var effect) ? effect : throw Definition.Error("unknown-effect-format");
    internal static RowFormat StandardRow => Row("standard");
    internal static RowFormat ExtendedRow => Row("extended");
    internal static EffectsFormat Standard => Effect("standard");
    internal static EffectsFormat Extended => Effect("extended");

    internal readonly record struct Fields(byte Storage = 0, byte Zone = 0, byte Row = 0, byte Start = 0,
        byte Stop = 0, byte Mode = 0, byte Speed = 0, byte Direction = 0, byte Effect = 0, byte Count = 0,
        RazerRgb Primary = default, RazerRgb Secondary = default, byte Brightness = 0);

    internal static Packet Control(string name, Fields fields = default)
    {
        if (!ControlFormats.TryGetValue(name, out var format)) throw Definition.Error("unknown-control-format");
        return new(format.Command, format.Template.Encode(fields, []));
    }

    internal readonly record struct Packet(HidFeatureCommand Command, byte[] Payload)
    {
        internal byte[] Create(byte transactionId) => Payload.Length > Command.Size
            ? RazerFeatureReport.CreateRequestWithDeclaredSize(transactionId, Command.Size, Command.Class, Command.Id, Payload)
            : RazerFeatureReport.CreateRequest(transactionId, Command.Size, Command.Class, Command.Id, Payload);

        internal RazerHidRequest Create(RazerHidDeviceDefinition device, string builder) =>
            RazerHidStandardProtocol.Create(device, builder, Command.Size, Command.Class, Command.Id, Payload,
                allowArgumentsBeyondDeclaredSize: Payload.Length > Command.Size);
    }

    internal sealed class RowFormat
    {
        private readonly HidFeatureCommand _command;
        private readonly PayloadTemplate _header;

        internal RowFormat(PackJson section)
        {
            section.Object("command", "header");
            _command = HidFeatureCommand.Parse(section["command"]);
            _header = new(section["header"]);
        }

        // The standard and extended fixed-size variants intentionally declare less than a maximum row.
        internal Packet Encode(bool actualSize, byte row, byte start, ReadOnlySpan<byte> rgb, byte storage = 0, byte zone = 0)
        {
            var stop = checked((byte)(start + rgb.Length / 3 - 1));
            return Encode(actualSize, new Fields(Storage: storage, Zone: zone, Row: row, Start: start, Stop: stop), rgb);
        }

        internal Packet Encode<T>(bool actualSize, byte row, byte start, IReadOnlyList<T> colors, Func<T, RazerRgb> rgb)
        {
            Span<byte> triples = stackalloc byte[colors.Count * 3];
            for (int index = 0, offset = 0; index < colors.Count; index++, offset += 3)
                (triples[offset], triples[offset + 1], triples[offset + 2]) = rgb(colors[index]);
            return Encode(actualSize, row, start, triples);
        }

        private Packet Encode(bool actualSize, Fields fields, ReadOnlySpan<byte> rgb)
        {
            var arguments = _header.Encode(fields, rgb);
            return new(actualSize ? _command with { Size = checked((byte)arguments.Length) } : _command, arguments);
        }
    }

    internal sealed class EffectsFormat
    {
        private readonly HidFeatureCommand _command;
        private readonly Dictionary<string, (PayloadTemplate Template, byte? Size)> _payloads;

        internal EffectsFormat(PackJson section)
        {
            section.Object("command", "payloads");
            _command = HidFeatureCommand.Parse(section["command"]);
            var payloads = section["payloads"];
            _payloads = payloads.Element.EnumerateObject().ToDictionary(item => item.Name, item =>
            {
                var entry = payloads[item.Name];
                return entry.Element.ValueKind == JsonValueKind.Array
                    ? (new PayloadTemplate(entry), (byte?)null)
                    : (new PayloadTemplate(entry.Object("size", "bytes")["bytes"]),
                        (byte?)entry["size"].Integer(0, 80));
            }, StringComparer.Ordinal);
        }

        internal Packet Encode(RazerHidLightingEffect effect, Fields fields = default) => Encode(effect.ToString(), fields);

        internal Packet Encode(string name, Fields fields = default, ReadOnlySpan<byte> tail = default)
        {
            if (!_payloads.TryGetValue(name, out var entry))
                throw new NotSupportedException($"Matrix lighting does not support {name}.");
            var payload = entry.Template.Encode(fields, tail);
            return new(_command with { Size = entry.Size ?? checked((byte)payload.Length) }, payload);
        }
    }

    private sealed class PayloadTemplate
    {
        private readonly byte[] _literal;
        private readonly (int Offset, Func<Fields, byte> Value)[] _slots;

        internal PayloadTemplate(PackJson json, int minimum = 1, int maximum = 80)
        {
            var bytes = json.Array(minimum, maximum);
            _literal = new byte[bytes.Length];
            var slots = new List<(int, Func<Fields, byte>)>();
            for (var offset = 0; offset < bytes.Length; offset++)
            {
                var value = bytes[offset];
                if (value.Element.ValueKind == JsonValueKind.Number)
                    _literal[offset] = value.Byte();
                else
                    slots.Add((offset, ReadSlot(value)));
            }
            _slots = slots.ToArray();
        }

        internal byte[] Encode(Fields fields, ReadOnlySpan<byte> tail)
        {
            var payload = new byte[_literal.Length + tail.Length];
            _literal.CopyTo(payload, 0);
            foreach (var (offset, value) in _slots)
                payload[offset] = value(fields);
            tail.CopyTo(payload.AsSpan(_literal.Length));
            return payload;
        }

        private static Func<Fields, byte> ReadSlot(PackJson value) => value.Text() switch
        {
            "storage" => static fields => fields.Storage,
            "zone" => static fields => fields.Zone,
            "brightness" => static fields => fields.Brightness,
            "row" => static fields => fields.Row,
            "start" => static fields => fields.Start,
            "stop" => static fields => fields.Stop,
            "mode" => static fields => fields.Mode,
            "speed" => static fields => fields.Speed,
            "direction" => static fields => fields.Direction,
            "effect" => static fields => fields.Effect,
            "count" => static fields => fields.Count,
            "r1" => static fields => fields.Primary.Red,
            "g1" => static fields => fields.Primary.Green,
            "b1" => static fields => fields.Primary.Blue,
            "r2" => static fields => fields.Secondary.Red,
            "g2" => static fields => fields.Secondary.Green,
            "b2" => static fields => fields.Secondary.Blue,
            _ => throw value.Error("unknown-payload-field"),
        };
    }
}
