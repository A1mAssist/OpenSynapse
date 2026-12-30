using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal sealed class HidCommandSet
{
    private readonly Dictionary<string, HidFeatureCommand> _commands;

    internal HidCommandSet(PackJson section) => _commands = section.Element.EnumerateObject()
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
internal sealed class HidFieldLayout
{
    private readonly int[] _offsets;
    internal int this[int field] => _offsets[field];
    internal byte Length { get; }

    internal HidFieldLayout(PackJson spec, params int[] widths)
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
