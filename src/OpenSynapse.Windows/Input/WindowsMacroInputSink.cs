using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

public sealed class WindowsMacroInputSink : IMacroInputSink
{
    internal static readonly nuint InjectionTag = unchecked((nuint)0x4F534D4143524FUL);

    private const uint InputKeyboard = 1;
    private const uint InputMouse = 0;
    private const uint KeyEventExtended = 0x0001;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;
    private const uint KeyEventScanCode = 0x0008;
    private const uint MouseEventMove = 0x0001;
    private const uint MouseEventLeftDown = 0x0002;
    private const uint MouseEventLeftUp = 0x0004;
    private const uint MouseEventRightDown = 0x0008;
    private const uint MouseEventRightUp = 0x0010;
    private const uint MouseEventMiddleDown = 0x0020;
    private const uint MouseEventMiddleUp = 0x0040;
    private const uint MouseEventXDown = 0x0080;
    private const uint MouseEventXUp = 0x0100;
    private const uint MouseEventWheel = 0x0800;
    private const uint MouseEventHWheel = 0x1000;
    private const uint MouseEventVirtualDesk = 0x4000;
    private const uint MouseEventAbsolute = 0x8000;

    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    private const int TextChunkLength = 256;
    private const uint MapVkToVscEx = 4;
    private const int VkPause = 0x13;

    private const int VkLShift = 0xA0;
    private const int VkRShift = 0xA1;
    private const int VkLControl = 0xA2;
    private const int VkRControl = 0xA3;
    private const int VkLMenu = 0xA4;
    private const int VkRMenu = 0xA5;
    private const int VkLWin = 0x5B;
    private const int VkRWin = 0x5C;

    private readonly object _gate = new();

    public Task SendAsync(MacroStep step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Kind == MacroStepKind.Delay)
        {
            return Task.CompletedTask;
        }

        var input = CreateInput(step);
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sent = SendInput(1, [input], Marshal.SizeOf<Input>());
            if (sent == 1)
            {
                return Task.CompletedTask;
            }

            throw SendInputFailure(Marshal.GetLastWin32Error(), "SendInput could not send a macro event");
        }
    }

    public Task SendTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length == 0)
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            for (var offset = 0; offset < text.Length; offset += TextChunkLength)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var length = Math.Min(TextChunkLength, text.Length - offset);
                var inputs = new Input[length * 2];
                for (var index = 0; index < length; index++)
                {
                    var codeUnit = text[offset + index];
                    inputs[index * 2] = CreateUnicodeInput(codeUnit, isDown: true);
                    inputs[index * 2 + 1] = CreateUnicodeInput(codeUnit, isDown: false);
                }

                SendAll(inputs);
            }
        }

        return Task.CompletedTask;
    }

    public Task SendMouseMoveAsync(
        MacroMouseMoveMode mode,
        int x,
        int y,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (flags, moveX, moveY) = mode switch
            {
                MacroMouseMoveMode.Absolute => (
                    MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk,
                    NormalizeScreenX(x),
                    NormalizeScreenY(y)),
                MacroMouseMoveMode.Relative => (MouseEventMove, x, y),
                MacroMouseMoveMode.ForegroundRelative => ResolveForegroundMove(x, y),
                _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "Unsupported mouse move mode."),
            };

            var input = new Input
            {
                Type = InputMouse,
                Data = new InputUnion
                {
                    Mouse = new MouseInput
                    {
                        X = moveX,
                        Y = moveY,
                        Flags = flags,
                        ExtraInfo = InjectionTag,
                    },
                },
            };
            if (SendInput(1, [input], Marshal.SizeOf<Input>()) != 1)
            {
                throw SendInputFailure(Marshal.GetLastWin32Error(), "SendInput could not move the mouse");
            }
        }

        return Task.CompletedTask;
    }

    public static MacroModifierKeys GetModifierState()
    {
        var modifiers = MacroModifierKeys.None;
        if (IsKeyDown(VkLShift) || IsKeyDown(VkRShift))
        {
            modifiers |= MacroModifierKeys.Shift;
        }
        if (IsKeyDown(VkLControl) || IsKeyDown(VkRControl))
        {
            modifiers |= MacroModifierKeys.Control;
        }
        if (IsKeyDown(VkLMenu) || IsKeyDown(VkRMenu))
        {
            modifiers |= MacroModifierKeys.Alt;
        }
        if (IsKeyDown(VkLWin) || IsKeyDown(VkRWin))
        {
            modifiers |= MacroModifierKeys.Windows;
        }
        return modifiers;
    }

    public static IReadOnlyList<MacroInput> GetPressedModifierInputs()
    {
        var inputs = new List<MacroInput>(4);
        AddIfPressed(inputs, VkLShift, extended: false);
        AddIfPressed(inputs, VkRShift, extended: false);
        AddIfPressed(inputs, VkLControl, extended: false);
        AddIfPressed(inputs, VkRControl, extended: true);
        AddIfPressed(inputs, VkLMenu, extended: false);
        AddIfPressed(inputs, VkRMenu, extended: true);
        AddIfPressed(inputs, VkLWin, extended: true);
        AddIfPressed(inputs, VkRWin, extended: true);
        return inputs;
    }

    private static void AddIfPressed(
        List<MacroInput> inputs,
        int virtualKey,
        bool extended)
    {
        if (IsKeyDown(virtualKey))
        {
            inputs.Add(new MacroInput
            {
                Kind = MacroInputKind.Keyboard,
                VirtualKey = virtualKey,
                Extended = extended,
            });
        }
    }

    private static Input CreateInput(MacroStep step)
    {
        var input = step.Input ?? throw new InvalidOperationException("Macro input is missing.");
        if (input.Kind == MacroInputKind.MouseWheel)
        {
            return CreateMouseWheelInput(input);
        }
        if (input.Kind == MacroInputKind.MouseButton)
        {
            return CreateMouseInput(input, step.IsDown);
        }

        var flags = (input.Extended ? KeyEventExtended : 0u) |
            (step.IsDown ? 0u : KeyEventKeyUp);
        ushort virtualKey = 0;
        ushort scanCode = 0;
        if (TryGetKeyboardScanCode(input, out var mappedScanCode, out var mappedExtended))
        {
            flags |= KeyEventScanCode;
            if (mappedExtended)
            {
                flags |= KeyEventExtended;
            }
            scanCode = mappedScanCode;
        }
        else
        {
            virtualKey = checked((ushort)input.VirtualKey);
        }

        return new Input
        {
            Type = InputKeyboard,
            Data = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    ScanCode = scanCode,
                    Flags = flags,
                    ExtraInfo = InjectionTag,
                },
            },
        };
    }

    internal static bool TryGetKeyboardScanCode(
        MacroInput input,
        out ushort scanCode,
        out bool extended)
    {
        extended = input.Extended;
        scanCode = 0;
        if (input.ScanCode > 0)
        {
            scanCode = (ushort)(input.ScanCode & 0xFF);
            extended |= input.ScanCode > 0xFF;
            return scanCode != 0;
        }

        // Pause is an E1-prefixed sequence and cannot be injected as one scan-code event.
        if (input.VirtualKey is <= 0 or > 0xFF || input.VirtualKey == VkPause)
        {
            return false;
        }

        var mapped = MapVirtualKey((uint)input.VirtualKey, MapVkToVscEx);
        if (mapped == 0)
        {
            return false;
        }
        scanCode = (ushort)(mapped & 0xFF);
        extended |= (mapped & 0xFF00) == 0xE000;
        return scanCode != 0;
    }

    private static Input CreateUnicodeInput(char codeUnit, bool isDown) => new()
    {
        Type = InputKeyboard,
        Data = new InputUnion
        {
            Keyboard = new KeyboardInput
            {
                ScanCode = codeUnit,
                Flags = KeyEventUnicode | (isDown ? 0u : KeyEventKeyUp),
                ExtraInfo = InjectionTag,
            },
        },
    };

    private static Input CreateMouseWheelInput(MacroInput input) => new()
    {
        Type = InputMouse,
        Data = new InputUnion
        {
            Mouse = new MouseInput
            {
                MouseData = unchecked((uint)input.WheelDelta),
                Flags = input.WheelHorizontal ? MouseEventHWheel : MouseEventWheel,
                ExtraInfo = InjectionTag,
            },
        },
    };

    private static Input CreateMouseInput(MacroInput input, bool isDown)
    {
        var (flags, mouseData) = input.MouseButton switch
        {
            1 => (isDown ? MouseEventLeftDown : MouseEventLeftUp, 0u),
            2 => (isDown ? MouseEventRightDown : MouseEventRightUp, 0u),
            3 => (isDown ? MouseEventMiddleDown : MouseEventMiddleUp, 0u),
            4 => (isDown ? MouseEventXDown : MouseEventXUp, 1u),
            5 => (isDown ? MouseEventXDown : MouseEventXUp, 2u),
            _ => throw new ArgumentOutOfRangeException(nameof(input), "Unsupported mouse button."),
        };
        return new Input
        {
            Type = InputMouse,
            Data = new InputUnion
            {
                Mouse = new MouseInput
                {
                    MouseData = mouseData,
                    Flags = flags,
                    ExtraInfo = InjectionTag,
                },
            },
        };
    }

    private static void SendAll(Input[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != (uint)inputs.Length)
        {
            throw SendInputFailure(
                Marshal.GetLastWin32Error(),
                $"SendInput sent {sent} of {inputs.Length} macro events");
        }
    }

    internal static Win32Exception SendInputFailure(int error, string message)
    {
        var hint = error is 0 or 5
            ? " Windows may have blocked input to an elevated window. The elevated macro agent must be running; repair the OpenSynapse machine installation if it is unavailable."
            : string.Empty;
        return new Win32Exception(error, $"{message} (Win32 error {error}).{hint}");
    }

    private static (uint Flags, int X, int Y) ResolveForegroundMove(int x, int y)
    {
        return TryResolveForegroundPoint(x, y, out var screenX, out var screenY)
            ? (
                MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk,
                NormalizeScreenX(screenX),
                NormalizeScreenY(screenY))
            : (MouseEventMove, 0, 0);
    }

    internal static bool TryResolveForegroundPoint(
        int x,
        int y,
        out int screenX,
        out int screenY)
    {
        screenX = 0;
        screenY = 0;
        var window = GetForegroundWindow();
        if (window == 0 ||
            !GetClientRect(window, out var client) ||
            client.Right <= client.Left ||
            client.Bottom <= client.Top)
        {
            return false;
        }

        var origin = default(Point);
        if (!ClientToScreen(window, ref origin))
        {
            return false;
        }

        var width = client.Right - client.Left;
        var height = client.Bottom - client.Top;
        screenX = origin.X + (int)((long)Math.Clamp(x, 0, 10_000) * (width - 1) / 10_000);
        screenY = origin.Y + (int)((long)Math.Clamp(y, 0, 10_000) * (height - 1) / 10_000);
        return true;
    }

    private static int NormalizeScreenX(int x)
    {
        var left = GetSystemMetrics(SmXVirtualScreen);
        var width = GetSystemMetrics(SmCxVirtualScreen);
        return width <= 1
            ? 0
            : (int)Math.Clamp(((long)x - left) * 65_535 / (width - 1), 0, 65_535);
    }

    private static int NormalizeScreenY(int y)
    {
        var top = GetSystemMetrics(SmYVirtualScreen);
        var height = GetSystemMetrics(SmCyVirtualScreen);
        return height <= 1
            ? 0
            : (int)Math.Clamp(((long)y - top) * 65_535 / (height - 1), 0, 65_535);
    }

    private static bool IsKeyDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint inputCount, Input[] inputs, int inputSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKey(uint code, uint mapType);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ClientToScreen(nint window, ref Point point);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left;
        internal int Top;
        internal int Right;
        internal int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point
    {
        internal int X;
        internal int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        internal uint Type;
        internal InputUnion Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] internal KeyboardInput Keyboard;
        [FieldOffset(0)] internal MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        internal ushort VirtualKey;
        internal ushort ScanCode;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        internal int X;
        internal int Y;
        internal uint MouseData;
        internal uint Flags;
        internal uint Time;
        internal nuint ExtraInfo;
    }
}
