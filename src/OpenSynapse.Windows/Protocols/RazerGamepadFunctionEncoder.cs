using Payload = OpenSynapse.Windows.Protocols.RazerGamepadProtocol.AssignmentPayload;

namespace OpenSynapse.Windows.Protocols;

/// <summary>The HID modifier bits used by the keyboard function data.</summary>
[Flags]
public enum RazerGamepadModifiers : byte
{
    None = 0,
    LeftCtrl = 1,
    LeftShift = 2,
    LeftAlt = 4,
    LeftGui = 8,
    RightCtrl = 16,
    RightShift = 32,
    RightAlt = 64,
    RightGui = 128,
}

/// <summary>The DPI action encoded in byte 0 of the DPI function data.</summary>
public enum RazerGamepadDpiAction : byte
{
    Up = 1,
    Down = 2,
    Clutch = 5,
    CycleUp = 6,
    CycleDown = 7,
}

/// <summary>The profile-navigation action encoded in byte 0.</summary>
public enum RazerGamepadProfileAction : byte
{
    Up = 1,
    Down = 2,
    Specific = 3,
    CycleUp = 4,
    CycleDown = 5,
}

/// <summary>The scroll action encoded in byte 0 of the scroll-wheel function data.</summary>
public enum RazerGamepadScrollAction : byte
{
    ModeSwitch = 1,
    Up = 2,
    Down = 3,
    CycleUp = 4,
    CycleDown = 5,
}

/// <summary>How a macro assignment repeats; each value selects a different function id.</summary>
public enum RazerGamepadMacroPlayback
{
    Once,
    NTimes,
    ContinuousHeld,
    ContinuousToggle,
    Sequence,
}

public enum RazerGamepadMediaKey : ushort
{
    Eject = 184,
    Mute = 226,
    VolumeDown = 234,
    VolumeUp = 233,
    PreviousTrack = 182,
    Stop = 183,
    PlayPause = 205,
    NextTrack = 181,
    CycleApps = 671,
    BrightnessUp = 111,
    BrightnessDown = 112,
    Spotlight = 545,
}

public enum RazerGamepadPowerKey : byte
{
    SystemPower = 129,
    Sleep = 130,
    Wake = 131,
}

public enum RazerGamepadWindowsShortcut : byte
{
    Screenshot = 99,
    XboxGameBar = 100,
    CycleApps = 101,
}

/// <summary>The controller-to-controller targets from the shared 58701 map.</summary>
public enum RazerGamepadControllerButton : byte
{
    M1 = 16,
    M2 = 17,
    M3 = 18,
    M4 = 19,
    M5 = 20,
    M6 = 21,
    AOrCross = 32,
    BOrCircle = 33,
    XOrSquare = 34,
    YOrTriangle = 35,
    LeftBumper = 36,
    RightBumper = 37,
    LeftTrigger = 38,
    RightTrigger = 39,
    LeftStick = 40,
    RightStick = 41,
    DPadUp = 44,
    DPadDown = 45,
    DPadLeft = 46,
    DPadRight = 47,
    ViewOrCreate = 52,
    MenuOrOptions = 53,
    LeftSensitivityClutch = 55,
    RightSensitivityClutch = 56,
    GlobalSensitivityClutch = 58,
    Touchpad = 59,
    LeftStickUp = 128,
    LeftStickDown = 129,
    LeftStickLeft = 130,
    LeftStickRight = 131,
    RightStickUp = 132,
    RightStickDown = 133,
    RightStickLeft = 134,
    RightStickRight = 135,
}

/// <summary>The Razer-key table from module 7215 (ZI).</summary>
public enum RazerGamepadRazerKey : byte
{
    FnKey = 1,
    RazerKey = 2,
    GameModeKey = 3,
    MacroRecordKey = 4,
    DisplayInternalExternal = 5,
    DisplayBrightnessUp = 6,
    DisplayBrightnessDown = 7,
    KeyboardBacklightUp = 8,
    KeyboardBacklightDown = 9,
    ToggleLowPowerMode = 11,
    MouseDpiUp = 32,
    MouseDpiDown = 33,
    MouseBackward = 34,
    MouseForward = 35,
    MacroKeys = 36,
    SystemSleep = 76,
    MacroKeysEnd = 79,
    ProfileSwitch = 80,
    MouseSniper = 81,
    MouseDpiCycleUp = 82,
    MouseDpiCycleDown = 83,
    MouseScrollWheelFreeNotchSwitch = 84,
    HapticScrollStageUp = 85,
    HapticScrollStageDown = 86,
    HapticScrollStageCycleUp = 87,
    HapticScrollStageCycleDown = 88,
    HyperShift = 89,
    ActuationAdjustmentMode = 112,
    RapidTriggerAdjustmentMode = 113,
    SnapTapToggle = 117,
    MicMute = 216,
    PrintScreen = 70,
}

/// <summary>The encoded function byte block: five data bytes plus the valid size.</summary>
public sealed record RazerGamepadFunctionData(
    RazerGamepadFunction Function,
    byte Size,
    byte[] Data);

/// <summary>
/// Encodes the function blocks from module 4442. Every encoder returns the same
/// five-byte buffer the middleware creates; <see cref="RazerGamepadFunctionData.Size"/>
/// is the byte count the protocol writes at payload offset 4.
/// </summary>
public static class RazerGamepadFunctionEncoder
{
    public static RazerGamepadFunctionData Off() =>
        RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.Off);

    public static RazerGamepadFunctionData Button(RazerGamepadButtonId button) =>
        Single(RazerGamepadFunction.ButtonCode, (byte)button);

    public static RazerGamepadFunctionData Key(
        byte hidUsage,
        RazerGamepadModifiers modifiers = RazerGamepadModifiers.None,
        bool nKeyRollOver = false,
        ushort? keysPerSecond = null)
    {
        if (nKeyRollOver && ModifierFlag(hidUsage) is { } modifier)
        {
            modifiers = modifier;
            hidUsage = 0;
        }

        return keysPerSecond is null
            ? RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.KeyCode, Payload.BytePair,
                [(byte)modifiers, hidUsage])
            : RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.TurboModeKey, Payload.TurboKey,
                [(byte)modifiers, hidUsage, Interval(keysPerSecond.Value)]);
    }

    public static RazerGamepadFunctionData TurboButton(
        RazerGamepadButtonId button,
        ushort keysPerSecond = 7) =>
        RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.TurboModeButton, Payload.TurboButton,
            [(byte)button, Interval(keysPerSecond)]);

    public static RazerGamepadFunctionData Macro(
        ushort macroId,
        RazerGamepadMacroPlayback playback,
        byte repeatCount = 1) => playback switch
        {
            RazerGamepadMacroPlayback.Once => RazerGamepadProtocol.EncodeAssignment(
                RazerGamepadFunction.MacroTypeI, Payload.RepeatedMacro, [macroId, 1]),
            RazerGamepadMacroPlayback.NTimes => RazerGamepadProtocol.EncodeAssignment(
                RazerGamepadFunction.MacroTypeI, Payload.RepeatedMacro, [macroId, repeatCount]),
            RazerGamepadMacroPlayback.ContinuousHeld => RazerGamepadProtocol.EncodeAssignment(
                RazerGamepadFunction.MacroTypeII, Payload.Word, [macroId]),
            RazerGamepadMacroPlayback.ContinuousToggle => RazerGamepadProtocol.EncodeAssignment(
                RazerGamepadFunction.MacroTypeIII, Payload.Word, [macroId]),
            RazerGamepadMacroPlayback.Sequence => RazerGamepadProtocol.EncodeAssignment(
                RazerGamepadFunction.MacroTypeIV, Payload.Word, [macroId]),
            _ => throw new ArgumentOutOfRangeException(nameof(playback)),
        };

    public static RazerGamepadFunctionData Dpi(
        RazerGamepadDpiAction action,
        ushort x = 0,
        ushort y = 0) => action == RazerGamepadDpiAction.Clutch
        ? RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.Dpi, Payload.DpiClutch, [(byte)action, x, y])
        : Single(RazerGamepadFunction.Dpi, (byte)action);

    public static RazerGamepadFunctionData Profile(
        RazerGamepadProfileAction action,
        byte profileId = 0) => action == RazerGamepadProfileAction.Specific
        ? RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.Profile, Payload.BytePair, [(byte)action, profileId])
        : Single(RazerGamepadFunction.Profile, (byte)action);

    public static RazerGamepadFunctionData Multimedia(RazerGamepadMediaKey key) =>
        RazerGamepadProtocol.EncodeAssignment(RazerGamepadFunction.MediaKeys, Payload.Word, [(ushort)key]);

    public static RazerGamepadFunctionData Power(RazerGamepadPowerKey key) =>
        Single(RazerGamepadFunction.PowerKeys, (byte)key);

    public static RazerGamepadFunctionData WindowsShortcut(RazerGamepadWindowsShortcut key) =>
        Single(RazerGamepadFunction.Win8ShortcutsKey, (byte)key);

    public static RazerGamepadFunctionData DoubleClick() => Single(RazerGamepadFunction.DoubleClick, 1);

    public static RazerGamepadFunctionData ModeButton() => Single(RazerGamepadFunction.ModeButtonKey, 1);

    public static RazerGamepadFunctionData Controller(RazerGamepadControllerButton button) =>
        Single(RazerGamepadFunction.Controller, (byte)button);

    public static RazerGamepadFunctionData RazerKey(RazerGamepadRazerKey key) =>
        Single(RazerGamepadFunction.RazerKey, (byte)key);

    public static RazerGamepadFunctionData Scroll(RazerGamepadScrollAction action) =>
        Single(RazerGamepadFunction.ScrollWheelMode, (byte)action);

    private static RazerGamepadFunctionData Single(RazerGamepadFunction function, byte value) =>
        RazerGamepadProtocol.EncodeAssignment(function, Payload.Byte, [value]);

    private static ushort Interval(ushort keysPerSecond) =>
        (ushort)Math.Clamp(1000 / Math.Max((int)keysPerSecond, 1), 1, ushort.MaxValue);

    private static RazerGamepadModifiers? ModifierFlag(byte hidUsage) => hidUsage switch
    {
        224 => RazerGamepadModifiers.LeftCtrl,
        225 => RazerGamepadModifiers.LeftShift,
        226 => RazerGamepadModifiers.LeftAlt,
        227 => RazerGamepadModifiers.LeftGui,
        228 => RazerGamepadModifiers.RightCtrl,
        229 => RazerGamepadModifiers.RightShift,
        230 => RazerGamepadModifiers.RightAlt,
        231 => RazerGamepadModifiers.RightGui,
        _ => null,
    };
}
