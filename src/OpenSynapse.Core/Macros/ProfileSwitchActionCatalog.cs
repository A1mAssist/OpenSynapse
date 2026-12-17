using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Core.Macros;

/// <summary>Navigation modes shown by the software profile switch actions.</summary>
public enum ProfileSwitchKind
{
    Specific,
    Next,
    Previous,
    CycleUp,
    CycleDown,
}

/// <summary>
/// A parsed profile switch request. Specific requests carry the validated target
/// profile name; navigation requests act on the ordered profile list.
/// </summary>
public readonly record struct ProfileSwitchRequest(ProfileSwitchKind Kind, string? TargetName = null)
{
    public static ProfileSwitchRequest Specific(string targetName) =>
        new(ProfileSwitchKind.Specific, targetName);
}

/// <summary>Software profile switches stored alongside the other built-in bindings.</summary>
public static class ProfileSwitchActionCatalog
{
    public const string MacroIdPrefix = "sys-profile:";
    public const string NavigationMacroIdPrefix = "sys-profile-nav:";

    public static IReadOnlyList<ProfileSwitchKind> NavigationKinds { get; } =
    [
        ProfileSwitchKind.Next,
        ProfileSwitchKind.Previous,
        ProfileSwitchKind.CycleUp,
        ProfileSwitchKind.CycleDown,
    ];

    public static string MacroId(string profileName) =>
        MacroIdPrefix + ProfileCatalog.ValidateName(profileName);

    public static string? TargetOf(string? macroId)
    {
        if (macroId is null || !macroId.StartsWith(MacroIdPrefix, StringComparison.Ordinal))
            return null;

        try { return ProfileCatalog.ValidateName(macroId[MacroIdPrefix.Length..]); }
        catch (ArgumentException) { return null; }
    }

    public static string NavigationMacroId(ProfileSwitchKind kind) =>
        NavigationMacroIdPrefix + NavigationName(kind);

    private static string NavigationName(ProfileSwitchKind kind) => kind switch
    {
        ProfileSwitchKind.Next => "next",
        ProfileSwitchKind.Previous => "previous",
        ProfileSwitchKind.CycleUp => "cycle-up",
        ProfileSwitchKind.CycleDown => "cycle-down",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    public static ProfileSwitchKind? NavigationOf(string? macroId)
    {
        if (string.IsNullOrEmpty(macroId) ||
            !macroId.StartsWith(NavigationMacroIdPrefix, StringComparison.Ordinal))
            return null;

        return macroId[NavigationMacroIdPrefix.Length..] switch
        {
            "next" => ProfileSwitchKind.Next,
            "previous" => ProfileSwitchKind.Previous,
            "cycle-up" => ProfileSwitchKind.CycleUp,
            "cycle-down" => ProfileSwitchKind.CycleDown,
            _ => null,
        };
    }

    public static bool TryParse(string? macroId, out ProfileSwitchRequest request)
    {
        if (TargetOf(macroId) is { } target)
        {
            request = ProfileSwitchRequest.Specific(target);
            return true;
        }
        if (NavigationOf(macroId) is { } kind)
        {
            request = new ProfileSwitchRequest(kind);
            return true;
        }

        request = default;
        return false;
    }

    public static bool IsProfileSwitch(string? macroId) => TryParse(macroId, out _);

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

    public static MacroDefinition CreateNavigationMacro(ProfileSwitchKind kind)
    {
        var id = NavigationMacroId(kind);
        return new MacroDefinition
        {
            Id = id,
            Name = kind switch
            {
                ProfileSwitchKind.Next => "Next profile",
                ProfileSwitchKind.Previous => "Previous profile",
                ProfileSwitchKind.CycleUp => "Next profile (cycle)",
                ProfileSwitchKind.CycleDown => "Previous profile (cycle)",
                _ => throw new ArgumentOutOfRangeException(nameof(kind)),
            },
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
            MacroDefinition fresh;
            if (TargetOf(macro.Id) is { } target)
                fresh = CreateMacro(target);
            else if (NavigationOf(macro.Id) is { } kind)
                fresh = CreateNavigationMacro(kind);
            else
                continue;
            fresh.Trigger = macro.Trigger;
            fresh.AdditionalTriggers = macro.AdditionalTriggers;
            fresh.SoftwareBinding = macro.SoftwareBinding;
            fresh.Enabled = macro.Enabled;
            bindings.Add(fresh);
        }
        return bindings;
    }
}
