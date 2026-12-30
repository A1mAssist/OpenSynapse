namespace OpenSynapse.Core.DevicePacks;

internal sealed class HidCommandSet
{
    private readonly Dictionary<string, HidFeatureCommand> _commands = new(StringComparer.Ordinal);
    private readonly HidFeatureFrame? _frame;

    internal HidCommandSet(PackJson section, HidFeatureFrame? frame = null)
        : this(section, frame?.Capacity ?? 80) => _frame = frame;

    internal HidCommandSet(PackJson section, int capacity)
    {
        if (section.Element.ValueKind != System.Text.Json.JsonValueKind.Object) throw section.Error("object-required");
        foreach (var item in section.Element.EnumerateObject())
        {
            if (item.Name.Length is < 1 or > 96 || _commands.Count >= 256 ||
                !item.Name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.')) throw section.Error("invalid-command");
            _commands.Add(item.Name, HidFeatureCommand.Parse(section[item.Name], capacity));
        }
    }

    internal HidFeatureCommand this[string name] => _commands[name];
    internal bool Contains(string name) => _commands.ContainsKey(name);

    internal byte[] Request(byte transaction, string name, ReadOnlySpan<byte> payload = default, int? declaredSize = null, byte reportId = 0)
    {
        var command = _commands[name];
        if (declaredSize is < 0 || declaredSize > command.Size) throw new ArgumentOutOfRangeException(nameof(declaredSize));
        return (_frame ?? throw new InvalidOperationException("A frame is required to encode a command."))
            .Encode(transaction, command with { Size = (byte)(declaredSize ?? command.Size) }, payload, reportId: reportId);
    }
}
