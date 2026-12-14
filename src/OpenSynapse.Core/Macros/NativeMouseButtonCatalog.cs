namespace OpenSynapse.Core.Macros;

/// <summary>
/// Host-side stand-ins for the standard mouse buttons. A mapping that has to call a
/// button's native function without running that button's macro binds one of these
/// to the source key instead.
/// </summary>
public static class NativeMouseButtonCatalog
{
    public const string MacroIdPrefix = "sys-native:";

    public static IReadOnlyList<NativeMouseButtonAction> Actions { get; } =
        Enumerable.Range(1, HostRemapPolicy.MaxInjectableMouseButton)
            .Select(button => new NativeMouseButtonAction(button))
            .ToArray();

    public static string MacroId(int button) =>
        MacroIdPrefix + FormattableString.Invariant($"mouse-{button}");

    public static NativeMouseButtonAction? ActionOf(string? macroId)
    {
        if (string.IsNullOrEmpty(macroId) ||
            !macroId.StartsWith(MacroIdPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var id = macroId[MacroIdPrefix.Length..];
        return Actions.FirstOrDefault(action =>
            string.Equals(FormattableString.Invariant($"mouse-{action.Button}"), id, StringComparison.Ordinal));
    }

    /// <summary>
    /// Rebuilds a stored entry with the current sequence but its saved triggers, so
    /// an older binding survives a change to how the button is injected.
    /// </summary>
    public static MacroDefinition Refresh(MacroDefinition stored)
    {
        ArgumentNullException.ThrowIfNull(stored);
        var action = ActionOf(stored.Id) ?? throw new InvalidOperationException(
            $"Macro '{stored.Id}' is not a native mouse button.");
        var fresh = action.CreateMacro();
        fresh.Enabled = stored.Enabled;
        // Native buttons before 1.7.8-beta3 were saved as a Press pair
        // (down + up). The current sequence holds the button down, so every
        // saved trigger has to follow the trigger-up release.
        fresh.Trigger = AsHold(stored.Trigger);
        fresh.AdditionalTriggers = (stored.AdditionalTriggers ?? [])
            .Where(trigger => trigger is not null)
            .Select(trigger => AsHold(trigger)!)
            .ToList();
        fresh.SoftwareBinding = stored.SoftwareBinding;
        return fresh;
    }

    private static MacroTrigger? AsHold(MacroTrigger? trigger)
    {
        if (trigger is null)
        {
            return null;
        }

        var hold = trigger.Clone();
        // The mapping editor updates the stored assignment to release after a reset.
        // Only the playback behavior is projected here.
        hold.SoftwareBinding = trigger.SoftwareBinding;
        hold.Mode = MacroTriggerMode.Hold;
        hold.PlaybackMode = null;
        hold.RepeatCount = null;
        return hold;
    }

    public static IReadOnlyList<MacroDefinition> Bindings(IEnumerable<MacroDefinition> stored) =>
        stored.Where(macro => ActionOf(macro.Id) is not null).Select(Refresh).ToArray();
}

public sealed record NativeMouseButtonAction(int Button)
{
    public string MacroId => NativeMouseButtonCatalog.MacroId(Button);

    public MacroDefinition CreateMacro() => new()
    {
        Id = MacroId,
        Name = FormattableString.Invariant($"Mouse button {Button}"),
        Enabled = true,
        DefaultTriggerMode = MacroTriggerMode.Hold,
        PlaybackMode = MacroPlaybackMode.Once,
        RepeatCount = 1,
        Steps = [Step()],
    };

    private MacroStep Step() => new()
    {
        Kind = MacroStepKind.Input,
        IsDown = true,
        // The runtime releases this press when the bound key is released, so
        // a mapped mouse button can drag instead of only clicking.
        AutoRelease = false,
        DelayMilliseconds = 0,
        Input = new MacroInput
        {
            Kind = MacroInputKind.MouseButton,
            MouseButton = Button,
        },
    };
}
