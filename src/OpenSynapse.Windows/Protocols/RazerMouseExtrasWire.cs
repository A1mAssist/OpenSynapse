using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Trusted profile, acceleration and wheel operations over the existing feature transport.</summary>
internal static class RazerMouseExtrasWire
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-mouse-extras").Object(
        "profiles", "sensitivity", "scroll", "hapticore", "profileName", "curve", "wheel", "layouts");
    internal static readonly MouseCommandSet Profiles = new(Definition["profiles"]);
    internal static readonly MouseCommandSet Sensitivity = new(Definition["sensitivity"]);
    internal static readonly MouseCommandSet Scroll = new(Definition["scroll"]);
    internal static readonly MouseCommandSet Hapticore = new(Definition["hapticore"]);

    private static readonly PackJson Layouts = Definition["layouts"].Object("single", "pair", "color", "name", "curve",
        "tick", "generator", "table", "point", "limits", "stages", "metadata");
    internal static readonly MouseFields Single = new(Layouts["single"], 1);
    internal static readonly MouseFields Pair = new(Layouts["pair"], 1, 1);
    internal static readonly MouseFields Color = new(Layouts["color"], 1, 1, 1, 1);
    internal static readonly MouseFields Name = new(Layouts["name"], 1, 2, 2);
    internal static readonly MouseFields Curve = new(Layouts["curve"], 1, 1, 1, 1, 1);
    internal static readonly MouseFields Tick = new(Layouts["tick"], 1, 1, 1, 1, 4, 4, 4, 4, 4);
    internal static readonly MouseFields Generator = new(Layouts["generator"], 1, 1, 1, 1, 4, 4, 4, 4, 2, 2, 2);
    internal static readonly MouseFields Table = new(Layouts["table"], 1, 1, 1, 2, 2);
    internal static readonly MouseFields Point = new(Layouts["point"], 4, 4);
    internal static readonly MouseFields Limits = new(Layouts["limits"], 2, 2, 2);
    internal static readonly MouseFields Stages = new(Layouts["stages"], 1, 1, 1);
    internal static readonly MouseFields Metadata = new(Layouts["metadata"], 1, 1, 1, 1, 1, 1, 1, 1, 1, 12, 12);
}

internal sealed class MouseCommandSet
{
    private readonly Dictionary<string, HidFeatureCommand> _commands;

    internal MouseCommandSet(PackJson section) => _commands = section.Element.EnumerateObject()
        .ToDictionary(item => item.Name, item => HidFeatureCommand.Parse(section[item.Name]));

    internal HidFeatureCommand this[string name] => _commands[name];

    internal byte[] Request(byte transaction, string name, ReadOnlySpan<byte> payload = default, int? declaredSize = null)
    {
        var command = _commands[name];
        if (declaredSize > command.Size) throw new ArgumentOutOfRangeException(nameof(declaredSize));
        return RazerFeatureReport.CreateRequest(transaction, checked((byte)(declaredSize ?? command.Size)),
            command.Class, command.Id, payload);
    }
}

/// <summary>Offsets are in semantic field order. Field widths come from the typed codec.</summary>
internal sealed class MouseFields
{
    private readonly int[] _offsets;
    internal int this[int field] => _offsets[field];
    internal byte Length { get; }

    internal MouseFields(PackJson spec, params int[] widths)
    {
        var offsets = spec.Array(widths.Length, widths.Length);
        _offsets = new int[offsets.Length];
        var occupied = new HashSet<int>();
        for (var i = 0; i < offsets.Length; i++)
        {
            _offsets[i] = offsets[i].Integer(0, 80 - widths[i]);
            if (!Enumerable.Range(_offsets[i], widths[i]).All(occupied.Add)) throw offsets[i].Error("overlap");
        }
        Length = checked((byte)(occupied.Max() + 1));
    }

    internal byte[] Payload(params ReadOnlySpan<byte> values)
    {
        var data = new byte[Length];
        for (var index = 0; index < values.Length; index++) data[_offsets[index]] = values[index];
        return data;
    }
}
