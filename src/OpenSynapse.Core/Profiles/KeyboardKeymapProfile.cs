namespace OpenSynapse.Core.Profiles;

/// <summary>One host keymap for an analog keypad, with its own normal/HyperShift tables.</summary>
public sealed class KeyboardKeymapProfile
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public List<ButtonMappingProfile>? ButtonMappings { get; set; }

    public KeyboardKeymapProfile Clone() => new()
    {
        Id = Id,
        Name = Name,
        ButtonMappings = ButtonMappings?.Select(mapping => mapping.Clone()).ToList(),
    };
}
