using System.Runtime.InteropServices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Input;

internal sealed class BladeFnKeySender(RazerFilterInputHost filter, Action<string>? diagnostic = null)
{
    internal void Send(IReadOnlyList<BladeMappingOutputEvent> outputs)
    {
        foreach (var output in outputs)
        {
            filter.SendKeyboardInput(new(
                BladeMappingInputKind.Keyboard, output.ScanCode, output.IsDown, output.Extended));
            diagnostic?.Invoke(
                $"output scan=0x{output.ScanCode:X2} extended={output.Extended} " +
                $"{(output.IsDown ? "down" : "up")} submitted via filter");
        }
    }

    internal void SendVirtualKey(ushort virtualKey, uint flags)
    {
        if (virtualKey is 0 or > 0xFF)
        {
            throw new ArgumentOutOfRangeException(nameof(virtualKey));
        }
        if ((flags & ~3u) != 0)
        {
            throw new ArgumentOutOfRangeException(nameof(flags));
        }
        var scanCode = MapVirtualKey(virtualKey, 4);
        if (scanCode == 0 || (scanCode & 0xFF00) == 0xE100)
        {
            throw new InvalidOperationException($"Cannot submit Blade Fn virtual key 0x{virtualKey:X2} through the filter.");
        }

        // Map the virtual key's actual E0 prefix; keybd_event's flags are not scan-code flags.
        Send([new((int)(scanCode & 0xFF), (flags & 2) == 0, (scanCode & 0xFF00) == 0xE000)]);
    }

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);
}
