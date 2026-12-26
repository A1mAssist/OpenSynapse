using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingRowViewModel
{
    internal void NormalizeWindowsShortcut(bool hostChords)
    {
        if (Group != RazerHidMappingGroup.KeyboardKey ||
            CreateAction() is not { FunctionId: RazerHidMappingFunctions.Win8ShortcutsKey } action) return;
        // Firmware 101 cycles applications rather than opening Task View.
        if (action.Data is [101]) UseSoftwareShortcut("cycle-apps");
        else if (hostChords && action.Data is [100]) UseSoftwareShortcut("xbox-game-bar");
    }

    internal bool TryGetHostWindowsChord(out byte modifierMask, out byte hidUsage)
    {
        modifierMask = hidUsage = 0;
        if (Group != RazerHidMappingGroup.KeyboardKey ||
            CreateAction() is not { FunctionId: RazerHidMappingFunctions.KeyCode, Data: [var mask, var key] } ||
            (mask & 0x08) == 0 || key == 0) return false;
        modifierMask = mask;
        hidUsage = key;
        return true;
    }

    internal void ApplyDecodedMapping(RazerHidDecodedMapping decoded, int localMacroIndex = -1)
    {
        if (decoded.Group == RazerHidMappingGroup.ProfileSpecific && !_catalog.SupportsGroup(decoded.Group)) return;
        if (decoded.Group == RazerHidMappingGroup.Macro &&
            (!CanUseOnboardMacro || localMacroIndex < 0))
        {
            return;
        }

        GroupIndex = (int)decoded.Group;
        if (decoded.OptionIndex >= 0)
        {
            OptionIndex = decoded.OptionIndex;
        }
        ModifierIndex = decoded.ModifierIndex;
        if (decoded.TurboRate is { } turbo)
        {
            TurboRate = turbo;
        }
        if (decoded.ProfileId is { } profileId)
        {
            ProfileId = profileId;
        }
        if (decoded.DpiClutchX is { } clutchX)
        {
            DpiClutchX = clutchX;
        }
        if (decoded.DpiClutchY is { } clutchY)
        {
            DpiClutchY = clutchY;
        }
        if (decoded.Group != RazerHidMappingGroup.Macro)
        {
            return;
        }

        MacroTargetIndex = (int)MacroExecutionTarget.Onboard;
        if (localMacroIndex >= 0)
        {
            OptionIndex = localMacroIndex;
        }
        if (decoded.MacroPlayback is { } playback)
        {
            MacroPlaybackIndex = (int)playback;
        }
        if (decoded.MacroRepeatCount is { } repeat)
        {
            MacroRepeatCount = repeat;
        }
        if (decoded.MacroSlot is not { } slot)
        {
            return;
        }

        for (var index = 0; index < MacroSlots.Count; index++)
        {
            if (MacroSlots[index].Id == slot)
            {
                SelectedMacroSlotIndex = index;
                break;
            }
        }
    }
}
