using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerGamepadConnection(
    string DevicePath,
    ushort ProductId,
    string Name,
    ushort FeatureReportByteLength);

public sealed record RazerGamepadStickState(
    byte ControlId,
    byte? Sensitivity,
    RazerGamepadZones? Zones,
    RazerGamepadCircularity? Circularity);

public sealed record RazerGamepadTriggerState(
    byte ControlId,
    RazerGamepadTriggerMode? Mode,
    byte? StartRange,
    byte? EndRange,
    RazerGamepadDigitalTrigger? Digital);

public sealed record RazerGamepadState(
    byte ProfileId,
    IReadOnlyList<byte> ControlIds,
    IReadOnlyList<byte> ButtonIds,
    IReadOnlyList<RazerGamepadStickState> Sticks,
    IReadOnlyList<RazerGamepadTriggerState> Triggers,
    byte? VibrationScale,
    bool? IgnoreDPadDiagonals,
    RazerGamepadSocdMode? SocdMode,
    ushort? AdcMask,
    RazerGamepadRawInput? RawInput,
    IReadOnlyList<string> Errors);
