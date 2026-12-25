using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

/// <summary>
/// Directed checks for the 02B0 Mod Tap / onboard-profile fixes. Run the app with
/// --qa-keyboard-modtap: it prints PASS/FAIL lines and exits 0 when all pass.
/// </summary>
internal static class KeyboardModTapFixQa
{
    public static int Run()
    {
        var failures = 0;

        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
            if (!passed) failures++;
        }

        Check("02B0 uses the onboard-profile pointer",
            RazerHidDeviceService.UsesOnboardProfilePointer(0x02B0));
        Check("02A7 uses the onboard-profile pointer",
            RazerHidDeviceService.UsesOnboardProfilePointer(0x02A7));
        Check("non-pointer board is not working-copy synced",
            !RazerHidDeviceService.UsesOnboardProfilePointer(0x029F));

        var winRightShift = SoftwareChordShortcutCatalog.ActionFor(0x08, 229);
        var rightShift = winRightShift?.Steps.FirstOrDefault(step => step.Input?.VirtualKey == 0xA1);
        Check("Win+RightShift chord resolves", rightShift is not null);
        Check("Right Shift is not an extended key", rightShift?.Input is { Extended: false });
        var winLeftShift = SoftwareChordShortcutCatalog.ActionFor(0x08, 225);
        var leftShift = winLeftShift?.Steps.FirstOrDefault(step => step.Input?.VirtualKey == 0xA0);
        Check("Left Shift is not an extended key", leftShift?.Input is { Extended: false });
        var winRightCtrl = SoftwareChordShortcutCatalog.ActionFor(0x08, 228);
        var rightCtrl = winRightCtrl?.Steps.FirstOrDefault(step => step.Input?.VirtualKey == 0xA3);
        Check("Right Ctrl is still an extended key", rightCtrl?.Input is { Extended: true });

        var chordId = SoftwareChordShortcutCatalog.MacroId(0x08, 0x04);
        Check("chord macro id parses back",
            SoftwareChordShortcutCatalog.TryParseMacroId(chordId, out var mask, out var usage) &&
            mask == 0x08 && usage == 0x04);
        Check("SoftwareShortcutCatalog.ActionOf resolves the chord id",
            SoftwareShortcutCatalog.ActionOf(chordId) is not null);

        var controlC = new byte[] { 0x01, 0x06 };
        var keyboardKey = RazerHidMappingActions.DecodeKeyboardKey(
            RazerHidMappingFunctions.KeyCode, controlC);
        Check("DecodeKeyboardKey keeps Ctrl+C as a keyboard key",
            keyboardKey?.Group == RazerHidMappingGroup.KeyboardKey);
        var shortcut = RazerHidMappingActions.Decode(
            RazerHidMappingFunctions.KeyCode, controlC);
        Check("Decode baseline still resolves the Windows shortcut preset",
            shortcut?.Group == RazerHidMappingGroup.WindowsShortcut);

        Console.WriteLine(failures == 0
            ? "keyboard-modtap QA: PASS"
            : $"keyboard-modtap QA: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }
}
