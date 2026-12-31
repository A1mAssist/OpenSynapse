using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerAccessoryWire
{
    internal static readonly PackJson Data = TrustedHidData.Load("razer-accessories")
        .Object("accessory", "dock", "powerDock", "dimming", "knob", "sensor");

    // Field positions follow the semantic order of each public record, not the byte order on the wire.
    internal static int[] Fields(PackJson layout, int count, int size, int start = 0, int width = 1)
    {
        var fields = layout.Array(count, count).Select(x => x.Integer(start, size - width)).ToArray();
        var occupied = new HashSet<int>();
        foreach (var offset in fields)
            for (var i = 0; i < width; i++)
                if (!occupied.Add(offset + i)) throw layout.Error("overlapping-fields");
        return fields;
    }

    internal static byte[] Encode(byte tx, HidFeatureCommand command, ReadOnlySpan<int> fields, ReadOnlySpan<byte> values)
    {
        Span<byte> data = stackalloc byte[command.Size];
        data.Clear();
        for (var i = 0; i < values.Length; i++) data[fields[i]] = values[i];
        return RazerFeatureReport.CreateRequest(tx, command, data);
    }

    internal static class Sensor
    {
        private static readonly PackJson Source = Data["sensor"].Object("selectors", "values", "readParameters", "success",
            "thresholdBE", "calibrationBE", "lift", "control", "angle", "commands");
        private static readonly PackJson Commands = Source["commands"].Object("config", "setConfig", "state", "setState",
            "threshold", "setThreshold", "lift", "setLift", "control", "setControl", "angle", "setAngle", "calibration",
            "setCalibration", "down", "setDown", "up", "setUp", "calibrate");
        private static HidFeatureCommand Read(string name) => HidFeatureCommand.Parse(Commands[name]);
        internal static readonly HidFeatureCommand Config = Read("config"), SetConfig = Read("setConfig"),
            State = Read("state"), SetState = Read("setState"), Threshold = Read("threshold"), SetThreshold = Read("setThreshold"),
            Lift = Read("lift"), SetLift = Read("setLift"), Control = Read("control"), SetControl = Read("setControl"),
            Angle = Read("angle"), SetAngle = Read("setAngle"), Calibration = Read("calibration"), SetCalibration = Read("setCalibration"),
            Down = Read("down"), SetDown = Read("setDown"), Up = Read("up"), SetUp = Read("setUp"), Calibrate = Read("calibrate");
        internal static readonly byte Success = Source["success"].Byte();
        internal static readonly int Values = Source["values"].Integer(2, State.Size - 1),
            Parameters = Source["readParameters"].Integer(1, 80 - Values);
        private static readonly int[] Selectors = Fields(Source["selectors"], 2, Values);
        internal static readonly int Class = Selectors[0], Id = Selectors[1];
        internal static readonly int[] ThresholdFields = Fields(Source["thresholdBE"], 3, Threshold.Size, Values, 2),
            CalibrationFields = Fields(Source["calibrationBE"], 3, Calibrate.Size, Values, 2),
            LiftFields = Fields(Source["lift"], 2, Lift.Size, Values), ControlFields = Fields(Source["control"], 2, Control.Size, Values),
            AngleFields = Fields(Source["angle"], 3, Angle.Size);

        static Sensor()
        {
            if (Config.Size != Values + RazerProximitySensorProtocol.MaximumConfigurationBytes ||
                Parameters != RazerProximitySensorProtocol.ReadConfigurationBytes ||
                Calibration.Size != Values + RazerProximitySensorProtocol.PhilipsCalibrationDataBytes ||
                Config.Size != SetConfig.Size || State.Size != SetState.Size || Threshold.Size != SetThreshold.Size ||
                Lift.Size != SetLift.Size || Control.Size != SetControl.Size || Angle.Size != SetAngle.Size ||
                Calibration.Size != SetCalibration.Size || Up.Size != Down.Size || Down.Size <= Values ||
                Up.Size != SetUp.Size || Down.Size != SetDown.Size) throw Source.Error("invalid-sensor-layout");
        }

        internal static bool VerifiesSelectors(ReadOnlySpan<byte> request)
        {
            var commandClass = request[RazerFeatureReport.CommandClassOffset];
            var id = request[RazerFeatureReport.CommandIdOffset];
            return commandClass == Config.Class && id != Angle.Id && id != SetAngle.Id;
        }
    }
}
