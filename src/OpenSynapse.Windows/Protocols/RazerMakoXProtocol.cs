using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;
using Matrix = OpenSynapse.Windows.Protocols.RazerMatrixWire;
using Chroma = OpenSynapse.Windows.Protocols.RazerChromaWire;

namespace OpenSynapse.Windows.Protocols;

// Jolie carries the shared matrix and power commands in T3 reports. Getter headers are stripped
// by the transport before the field offsets below are applied.
internal static class RazerMakoXProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-mako-x")
        .Object("feature", "strip", "effects", "brightness", "autoSleep", "sleepTime");
    internal static readonly HidFeatureRoute Route = RazerMxicWire.Feature(Data["feature"]);
    internal static HidSizedFrame Envelope => Route.Profile.Frame;
    private static readonly PackJson Strip = Data["strip"].Object("ledCount", "storage", "zone", "row", "start");
    // The software renderer uses this constant in an optional argument. Do not admit a different physical strip.
    internal const int StripLength = 10;
    internal static readonly int LedCount = Strip["ledCount"].Integer(StripLength, StripLength);
    private static readonly Matrix.Fields Region = new(Storage: Strip["storage"].Byte(), Zone: Strip["zone"].Byte(),
        Row: Strip["row"].Byte(), Start: Strip["start"].Byte());
    private static readonly byte[] Address = Chroma.Address.Encode(Region.Storage, Region.Zone);
    private static readonly PackJson Brightness = Data["brightness"].Object("offset", "maximum");
    private static readonly int Level = Brightness["offset"].Integer(0, Envelope.Capacity - Address.Length - 1),
        Maximum = Brightness["maximum"].Integer(1, byte.MaxValue);

    // 05AD blanks the strip for unsupported IDs. Both the public and explicit-flags paths must
    // pass this gate before a report can be created; software effects only stream RGB frames.
    private static readonly HidFeatureCommand SetEffectCommand = Matrix.Extended.Encode("regional-effect").Command;
    private static readonly Chroma.Layout EffectFields = new("effect", 4);
    private static readonly PackJson Effects = Data["effects"].Object("Off", "Static", "Breathing", "Spectrum", "Wave", "CustomFrame");
    private static readonly Dictionary<RazerChromaEffect, (byte Id, byte Flags, byte MultiFlags, byte Rate)> Supported =
        Effects.Element.EnumerateObject().ToDictionary(item => Enum.Parse<RazerChromaEffect>(item.Name), item =>
        {
            var entry = Effects[item.Name].Object("template", "multiple", "direction");
            var fields = Region with { Direction = entry.Has("direction") ? entry["direction"].Byte() : (byte)0 };
            var single = Matrix.Extended.Encode(entry["template"].Text(), fields).Payload.AsSpan(Address.Length);
            var multiple = entry.Has("multiple")
                ? Matrix.Extended.Encode(entry["multiple"].Text(), fields).Payload.AsSpan(Address.Length) : single;
            var id = single[EffectFields[0]];
            if (id != (byte)Enum.Parse<RazerChromaEffect>(item.Name) || multiple[EffectFields[0]] != id)
                throw entry.Error("unsupported-firmware-effect");
            return (id, single[EffectFields[1]], multiple[EffectFields[1]], single[EffectFields[2]]);
        });
    private static readonly Dictionary<byte, RazerChromaEffect> ById = Supported.ToDictionary(item => item.Value.Id, item => item.Key);

    internal static bool IsFirmwareEffect(RazerChromaEffect effect) => Supported.ContainsKey(effect);
    internal static byte ToFirmwareEffectId(RazerChromaEffect effect) => Supported.TryGetValue(effect, out var entry)
        ? entry.Id : throw new ArgumentOutOfRangeException(nameof(effect), effect, "The Mako X firmware has no id for this effect.");
    internal static RazerChromaEffect? FromFirmwareEffectId(byte id) => ById.TryGetValue(id, out var effect) ? effect : null;

    internal readonly record struct Query(byte[] Report, byte[] Header);
    private static byte[] Create(HidFeatureCommand command, ReadOnlySpan<byte> payload) =>
        Route.Profile.Create(command.Class, command.Id, payload);

    internal static Query GetBrightness()
    {
        var packet = Matrix.Control("get-brightness", Region);
        var payload = new byte[packet.Command.Size];
        packet.Payload.CopyTo(payload, 0);
        return new(Create(packet.Command, payload), packet.Payload);
    }

    internal static byte[] SetBrightness(byte percent)
    {
        var level = (byte)(Math.Min(percent, (byte)100) * Maximum / 100);
        var packet = Matrix.Control("set-brightness", Region with { Brightness = level });
        return Create(packet.Command, packet.Payload);
    }

    internal static byte ReadBrightness(ReadOnlySpan<byte> value) => value.Length > Level
        ? (byte)Math.Ceiling(value[Level] / (double)Maximum * 100)
        : throw new InvalidDataException("Mako X brightness returned a short response.");

    internal static Query GetEffect() => new(Create(Chroma.GetLegacyEffect, Address), [.. Address]);

    internal static (RazerChromaEffect? Effect, byte[] Colors) ReadEffect(ReadOnlySpan<byte> value)
    {
        if (value.Length < EffectFields.Size || FromFirmwareEffectId(value[EffectFields[0]]) is not { } effect)
            return (null, []);
        var colors = value[EffectFields.Size..];
        var count = Math.Min(value[EffectFields[3]], colors.Length / Chroma.Rgb.Size);
        return (effect, colors[..(count * Chroma.Rgb.Size)].ToArray());
    }

    internal static byte[] EffectPayload(RazerChromaEffect effect, IReadOnlyList<byte> colors, byte? flags = null, byte? rate = null)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (!Enum.IsDefined(effect)) throw new ArgumentOutOfRangeException(nameof(effect));
        if (!Supported.TryGetValue(effect, out var entry))
            throw new ArgumentOutOfRangeException(nameof(effect), effect,
                "The Mako X firmware only has Off, Static, Breathing, Spectrum, Wave and CustomFrame.");
        if (colors.Count % Chroma.Rgb.Size != 0) throw new ArgumentException("Lighting colors must be RGB triples.", nameof(colors));
        var count = colors.Count / Chroma.Rgb.Size;
        if (count > byte.MaxValue) throw new ArgumentException("A Chroma effect carries at most 255 colors.", nameof(colors));
        var mode = flags ?? (count > 1 ? entry.MultiFlags : entry.Flags);
        return [.. Address, .. EffectFields.Encode(entry.Id, mode, rate ?? entry.Rate, (byte)count), .. colors];
    }

    internal static Matrix.Packet Frame(IReadOnlyList<byte> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count != LedCount * Chroma.Rgb.Size)
            throw new ArgumentException($"A Mako X frame carries {LedCount} RGB triples.", nameof(colors));
        return Matrix.ExtendedRow.Encode(true, Region.Row, Region.Start, colors as byte[] ?? colors.ToArray(), Region.Storage, Region.Zone);
    }

    internal static byte[] SetEffect(RazerChromaEffect effect, IReadOnlyList<byte> colors, byte? flags = null, byte? rate = null) =>
        Create(SetEffectCommand, EffectPayload(effect, colors, flags, rate));

    internal static byte[] SetFrame(IReadOnlyList<byte> colors)
    {
        var packet = Frame(colors);
        return Create(packet.Command, packet.Payload);
    }

    private static readonly PackJson Enable = Data["autoSleep"].Object("type", "request", "echo", "read", "write", "on", "off");
    private static readonly PackJson Time = Data["sleepTime"].Object("request", "echo", "read", "write", "type", "unitsPerMinute", "maxMinutes");
    private static readonly PowerField Enabled = new(Enable, "auto_sleep"), Duration = new(Time, "idle_time");
    private static readonly byte On = Enable["on"].Byte(), Off = Enable["off"].Byte();
    private static readonly int UnitsPerMinute = Time["unitsPerMinute"].Integer(1, ushort.MaxValue),
        MaxMinutes = Time["maxMinutes"].Integer(1, ushort.MaxValue / UnitsPerMinute);

    private sealed class PowerField
    {
        private readonly HidFeatureCommand _get, _set;
        private readonly byte[] _request;
        private readonly int _echo, _width, _readOffset, _writeOffset;

        internal PowerField(PackJson data, string operation)
        {
            _width = data["type"].Text() switch
            {
                "u8" => 1, "u16be" => sizeof(ushort), _ => throw data["type"].Error("unsupported-value"),
            };
            _get = RazerHidMouseProtocol.Misc["get_" + operation];
            _set = RazerHidMouseProtocol.Misc["set_" + operation];
            _request = data["request"].Array(1, _get.Size).Select(value => value.Byte()).ToArray();
            _echo = data["echo"].Integer(0, _request.Length);
            _readOffset = data["read"].Integer(0, _get.Size - _echo - _width);
            _writeOffset = data["write"].Integer(0, _set.Size - _width);
        }

        internal Query Read() => new(Create(_get, _request), _request[.._echo]);
        internal ushort Decode(ReadOnlySpan<byte> data)
        {
            if (data.Length < _readOffset + _width)
                throw new InvalidDataException("Mako X auto-sleep returned a short response.");
            return _width == 1 ? data[_readOffset] : BinaryPrimitives.ReadUInt16BigEndian(data[_readOffset..]);
        }
        internal byte[] Write(ushort value)
        {
            var payload = new byte[_set.Size];
            if (_width == 1) payload[_writeOffset] = checked((byte)value);
            else BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(_writeOffset), value);
            return Create(_set, payload);
        }
    }

    internal static Query GetAutoSleep() => Enabled.Read();
    internal static Query GetSleepTime() => Duration.Read();
    internal static byte[] SetAutoSleep(bool enabled) => Enabled.Write(enabled ? On : Off);
    internal static byte[] SetSleepTime(int minutes) => Duration.Write((ushort)Math.Clamp((long)minutes * UnitsPerMinute, 0, ushort.MaxValue));

    internal static (bool Enabled, int Minutes) ReadPower(ReadOnlySpan<byte> enabled, ReadOnlySpan<byte> duration)
    {
        var minutes = (int)Math.Round(Duration.Decode(duration) / (double)UnitsPerMinute);
        return (Enabled.Decode(enabled) != Off, Math.Clamp(minutes, 0, MaxMinutes));
    }

    internal static string Describe(byte[] report) =>
        $"class=0x{report[Envelope.CommandClassOffset]:X2} id=0x{report[Envelope.CommandIdOffset]:X2}";
}
