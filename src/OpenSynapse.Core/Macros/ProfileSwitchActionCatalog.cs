using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Core.Macros;

/// <summary>Software profile switches stored alongside the other built-in bindings.</summary>
public static class ProfileSwitchActionCatalog
{
    public const string MacroIdPrefix = "sys-profile:";

    public static string MacroId(string profileName) =>
        MacroIdPrefix + ProfileCatalog.ValidateName(profileName);

    public static string? TargetOf(string? macroId)
    {
        if (macroId is null || !macroId.StartsWith(MacroIdPrefix, StringComparison.Ordinal))
            return null;

        try { return ProfileCatalog.ValidateName(macroId[MacroIdPrefix.Length..]); }
        catch (ArgumentException) { return null; }
    }

    public static MacroDefinition CreateMacro(string profileName)
    {
        var name = ProfileCatalog.ValidateName(profileName);
        return new MacroDefinition
        {
            Id = MacroId(name),
            Name = name,
            Enabled = true,
            DefaultTriggerMode = MacroTriggerMode.Press,
            PlaybackMode = MacroPlaybackMode.Once,
            Steps = [],
        };
    }

    public static IReadOnlyList<MacroDefinition> Bindings(IEnumerable<MacroDefinition> stored)
    {
        var bindings = new List<MacroDefinition>();
        foreach (var macro in stored)
        {
            if (TargetOf(macro.Id) is not { } target) continue;
            var fresh = CreateMacro(target);
            fresh.Trigger = macro.Trigger;
            fresh.AdditionalTriggers = macro.AdditionalTriggers;
            fresh.SoftwareBinding = macro.SoftwareBinding;
            fresh.Enabled = macro.Enabled;
            bindings.Add(fresh);
        }
        return bindings;
    }
}
