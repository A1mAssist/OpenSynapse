using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerAnalogWire
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-analog").Object(
        "commands", "modTapDefaults", "readLimit", "joystickKeys", "thresholdUnitsPerMillimeter", "bottomUnitsPerMillimeter", "depth", "depthV1");
    private static readonly PackJson Commands = Definition["commands"].Object(
        "actuation", "rapidTrigger", "modTap", "continuous", "bottomZone", "reportMode", "killSwitch",
        "snapTap", "interrupt", "joystickReport", "joystickMapping");
    private static HidFeatureFrame Frame => RazerFeatureReport.Frame;
    internal static readonly HidRecordCommand Actuation = new(Frame, Commands["actuation"], 2, 1, 2, 2);
    internal static readonly HidRecordCommand RapidTrigger = new(Frame, Commands["rapidTrigger"], 2, 1, 1, 2, 2);
    internal static readonly HidRecordCommand ModTap = new(Frame, Commands["modTap"], 1, 1, 1, 1, 1);
    internal static readonly HidRecordCommand Continuous = new(Frame, Commands["continuous"], 2);
    internal static readonly HidRecordCommand BottomZone = new(Frame, Commands["bottomZone"], 2);
    internal static readonly HidRecordCommand ReportMode = new(Frame, Commands["reportMode"], 1);
    internal static readonly HidRecordCommand KillSwitch = new(Frame, Commands["killSwitch"], 4);
    internal static readonly HidRecordCommand SnapTap = new(Frame, Commands["snapTap"], 3, 1, 1, 1);
    internal static readonly HidRecordCommand Interrupt = new(Frame, Commands["interrupt"], 3, 1);
    internal static readonly HidRecordCommand JoystickReport = new(Frame, Commands["joystickReport"], 1);
    internal static readonly HidRecordCommand JoystickMapping = new(Frame, Commands["joystickMapping"], 2);

    // Firmware 02A7 times out on a full read. The write batch is unaffected.
    private static readonly PackJson Limit = Definition["readLimit"].Object("product", "keys");
    private static readonly ushort LimitedProduct = Limit["product"].HexId();
    private static readonly int ReadLimit = Limit["keys"].Integer(1, Math.Min(Actuation.MaxRows, RapidTrigger.MaxRows));
    internal static int ReadBatch(ushort productId, HidRecordCommand command) =>
        productId == LimitedProduct ? ReadLimit : command.MaxRows;
}
