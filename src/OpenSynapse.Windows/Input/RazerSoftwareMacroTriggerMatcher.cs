using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Matches a macro page trigger against the input resolved for a mapping row.
/// A software trigger is always unmodified and scoped to one HyperShift layer.
/// </summary>
public static class RazerSoftwareMacroTriggerMatcher
{
    /// <summary>
    /// One mapping row that still routes a private key to a software macro.
    /// Two mapping buttons can share one private key code, so a trigger is only
    /// abandoned when every row that reaches it has moved to another action.
    /// </summary>
    public readonly record struct Claim(string MacroId, MacroInput Input, bool HyperShiftLayer);

    public static int FindIndex(
        IReadOnlyList<MacroDefinition> macros,
        MacroInput input,
        bool hyperShiftLayer,
        out MacroTriggerMode mode) => FindIndex(macros, input, hyperShiftLayer, out mode, null);

    public static int FindIndex(
        IReadOnlyList<MacroDefinition> macros,
        MacroInput input,
        bool hyperShiftLayer,
        out MacroTriggerMode mode,
        byte? buttonId)
    {
        // The editor still needs the disabled binding to let the user replace it.
        // It must never hide an enabled trigger that the runtime will actually play.
        var disabled = -1;
        mode = MacroTriggerMode.Press;
        for (var index = 0; index < macros.Count; index++)
        {
            var trigger = FindTrigger(macros[index], input, hyperShiftLayer, buttonId);
            if (trigger is null) continue;
            if (!macros[index].Enabled)
            {
                if (disabled < 0)
                {
                    disabled = index;
                    mode = trigger.Mode;
                }
                continue;
            }

            mode = trigger.Mode;
            return index;
        }

        return disabled;
    }

    public static MacroTrigger? FindTrigger(
        MacroDefinition macro, MacroInput input, bool hyperShiftLayer, byte? buttonId = null)
    {
        foreach (var trigger in macro.AllTriggers)
        {
            if (!string.IsNullOrEmpty(trigger.DeviceId) || trigger.Modifiers != MacroModifierKeys.None ||
                trigger.HyperShiftLayer != hyperShiftLayer || !trigger.Input.Matches(input)) continue;
            var binding = trigger.SoftwareBinding ??
                (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
            // Several firmware ids can report the same private key. Only the
            // originating row owns its assignment, even after a page reload.
            if (buttonId is { } id && binding is { ButtonId: > 0 } &&
                !MatchesRow(binding, input, id, hyperShiftLayer)) continue;
            return trigger;
        }
        return null;
    }

    private static bool MatchesRow(MacroSoftwareBinding binding, MacroInput input, byte buttonId, bool shifted)
    {
        if (binding.ButtonId != buttonId || binding.Layer != (shifted ? 1 : 0)) return false;
        if (input.Kind is not (MacroInputKind.RazerKey or MacroInputKind.DeviceButton or MacroInputKind.NagaSideButton))
            return true;
        if (binding.ProductId != 0 && input.DeviceId is > 0 and <= ushort.MaxValue &&
            RazerProductAliases.Canonical(binding.ProductId) != RazerProductAliases.Canonical((ushort)input.DeviceId))
            return false;
        return string.IsNullOrWhiteSpace(binding.InstanceId) || string.IsNullOrWhiteSpace(input.InstanceId) ||
            StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, input.InstanceId);
    }

    public static bool IsClaimed(
        string macroId,
        MacroTrigger trigger,
        IReadOnlyList<Claim> claims)
    {
        foreach (var claim in claims)
        {
            if (StringComparer.Ordinal.Equals(claim.MacroId, macroId) &&
                claim.HyperShiftLayer == trigger.HyperShiftLayer &&
                claim.Input.Matches(trigger.Input))
            {
                return true;
            }
        }

        return false;
    }
}
