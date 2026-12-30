using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// The device service owns endpoint selection, rolling transactions and all write permissions.
internal static class RazerThermalAccessoryWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-thermal-accessories")
        .Object("transaction", "fan", "pad", "pwm", "egpu", "elsa");
    internal static readonly byte Transaction = Data["transaction"].Byte();
    private static readonly PackJson Fan = Data["fan"].Object("class", "id", "value");
    internal static readonly int Class = Fan["class"].Integer(0, 1), Id = Fan["id"].Integer(0, 1),
        Value = Fan["value"].Integer(2, 2);

    static RazerThermalAccessoryWire()
    {
        if (Class == Id) throw Fan.Error("overlapping-fan-identity");
    }

    internal static byte[] Selector(byte classId, byte thermalId, byte? value = null)
    {
        var bytes = new byte[value.HasValue ? Value + 1 : Value];
        bytes[Class] = classId;
        bytes[Id] = thermalId;
        if (value.HasValue) bytes[Value] = value.Value;
        return bytes;
    }

    internal static bool IsFan(ReadOnlySpan<byte> data, byte classId, byte thermalId) =>
        data.Length > Value && data[Class] == classId && data[Id] == thermalId;

    internal static class Pad
    {
        private static readonly PackJson Source = Data["pad"].Object("class", "id", "rpmUnit", "success", "commands", "mode", "info", "light");
        private static readonly PackJson Commands = Source["commands"].Object("speed", "current", "setSpeed", "info", "mode", "setMode",
            "regions", "effects", "effect", "brightness", "setBrightness");
        internal static readonly HidFeatureCommand Speed = Read("speed"), Current = Read("current"), SetSpeed = Read("setSpeed"),
            Info = Read("info"), Mode = Read("mode"), SetMode = Read("setMode"), Regions = Read("regions"), Effects = Read("effects"),
            Effect = Read("effect"), Brightness = Read("brightness"), SetBrightness = Read("setBrightness");
        internal static readonly byte ClassId = Source["class"].Byte(), ThermalId = Source["id"].Byte(), Success = Source["success"].Byte();
        internal static readonly int RpmUnit = Source["rpmUnit"].Integer(1, 1000);
        private static readonly PackJson Preset = Source["mode"].Object("owner", "preset", "units", "shortLength");
        internal static readonly int Short = Preset["shortLength"].Integer(2, Mode.Size - 1),
            Owner = Preset["owner"].Integer(0, Short - 1), PresetId = Preset["preset"].Integer(0, Short - 1),
            Units = Preset["units"].Integer(Short, Mode.Size - 1);
        private static readonly PackJson Timing = Source["info"].Object("class", "samplingBE", "hysteresis", "updateBE", "deltaBE");
        internal static readonly int InfoClass = Timing["class"].Integer(0, Info.Size - 1), Sampling = Timing["samplingBE"].Integer(0, Info.Size - 2),
            Hysteresis = Timing["hysteresis"].Integer(0, Info.Size - 1), Update = Timing["updateBE"].Integer(0, Info.Size - 2),
            Delta = Timing["deltaBE"].Integer(0, Info.Size - 2);
        private static readonly PackJson Light = Source["light"].Object("profile", "regionRecord", "effectIdsStart", "region", "brightness",
            "effect", "flags", "rate", "count", "colors", "defaults", "wave", "wheel", "starlight");
        internal static readonly byte Profile = Light["profile"].Byte(), Colors = (byte)Light["colors"].Integer(6, Effect.Size);
        internal static readonly int[] RegionRecord = Light["regionRecord"].Array(5, 5).Select(n => n.Integer(0, 4)).ToArray();
        internal static readonly int EffectsStart = Light["effectIdsStart"].Integer(1, Effects.Size),
            Region = Light["region"].Integer(1, Brightness.Size - 1), Level = Light["brightness"].Integer(1, Brightness.Size - 1),
            EffectId = Light["effect"].Integer(1, Colors - 1), Flags = Light["flags"].Integer(1, Colors - 1),
            Rate = Light["rate"].Integer(1, Colors - 1), Count = Light["count"].Integer(1, Colors - 1);
        internal static readonly byte[] Wave = Triple("wave"), Wheel = Triple("wheel"), Starlight = Triple("starlight");
        private static readonly Dictionary<byte, (byte Flags, byte Rate)> Defaults = Light["defaults"].Element.EnumerateObject()
            .ToDictionary(entry => byte.Parse(entry.Name, System.Globalization.CultureInfo.InvariantCulture), entry =>
            {
                var values = Light["defaults"][entry.Name].Array(2, 2);
                return (values[0].Byte(), values[1].Byte());
            });
        internal static (byte Flags, byte Rate) Default(byte id) => Defaults.GetValueOrDefault(id);
        private static byte[] Triple(string key) => Light[key].Array(3, 3).Select(n => n.Byte()).ToArray();
        private static HidFeatureCommand Read(string key) => HidFeatureCommand.Parse(Commands[key]);

        static Pad()
        {
            if (Owner == PresetId || Mode.Size != SetMode.Size || RpmUnit != RazerCoolingPadProtocol.RpmStep ||
                Speed.Size != Value + 1 || Current.Size != Speed.Size || SetSpeed.Size != Speed.Size ||
                RegionRecord.Distinct().Count() != RegionRecord.Length || Region == Level ||
                new[] { Region, EffectId, Flags, Rate, Count }.Distinct().Count() != 5)
                throw Source.Error("invalid-cooling-pad-layout");
        }

        internal static byte[] Create(HidFeatureCommand command, ReadOnlySpan<byte> bytes) =>
            RazerFeatureReport.CreateRequest(Transaction, command.Size, command.Class, command.Id, bytes);

        internal static byte[] ModeRequest(HidFeatureCommand command, byte owner, byte mode = 0, byte units = 0)
        {
            var payload = new byte[command.Size];
            payload[Owner] = owner;
            payload[PresetId] = mode;
            payload[Units] = units;
            return Create(command, payload);
        }

        internal static bool IsFanWrite(ReadOnlySpan<byte> request) => Matches(request, SetSpeed) || Matches(request, SetMode);
        private static bool Matches(ReadOnlySpan<byte> request, HidFeatureCommand command) =>
            request[RazerFeatureReport.CommandClassOffset] == command.Class && request[RazerFeatureReport.CommandIdOffset] == command.Id;
    }

    internal static class Pwm
    {
        private static readonly PackJson Source = Data["pwm"].Object("length", "reportId", "class", "firstId", "rpmUnit",
            "targetBE", "currentBE", "commands");
        private static readonly PackJson Commands = Source["commands"].Object("speed", "setSpeed", "duty", "setDuty", "mode", "setMode", "info");
        internal static readonly HidFeatureCommand Speed = Read("speed"), SetSpeed = Read("setSpeed"), Duty = Read("duty"),
            SetDuty = Read("setDuty"), Mode = Read("mode"), SetMode = Read("setMode"), Info = Read("info");
        internal static readonly byte ClassId = Source["class"].Byte(), ReportId = Source["reportId"].Byte();
        internal static readonly int Length = Source["length"].Integer(65, 65), RpmUnit = Source["rpmUnit"].Integer(1, 1000),
            FirstId = Source["firstId"].Integer(0, 256 - RazerThermalAccessoryProtocol.PwmChannelCount),
            Target = Source["targetBE"].Integer(Value, Speed.Size - 2), Current = Source["currentBE"].Integer(Value, Speed.Size - 2);

        static Pwm()
        {
            if (Math.Abs(Target - Current) < 2 || RpmUnit != RazerThermalAccessoryProtocol.PwmRpmPerUnit ||
                new[] { SetSpeed, Mode, SetMode, Duty, SetDuty }.Any(command => command.Size <= Value))
                throw Source.Error("invalid-pwm-layout");
        }

        private static HidFeatureCommand Read(string key) => HidFeatureCommand.Parse(Commands[key]);
        internal static byte[] Create(HidFeatureCommand command, ReadOnlySpan<byte> payload) =>
            RazerAccessoryProtocol.CreateRequest(Length, ReportId, Transaction, command.Size, command.Class, command.Id, payload);
    }

    internal static class Egpu
    {
        private static readonly PackJson Source = Data["egpu"].Object("class", "id", "rangeUnit", "minimum", "maximum",
            "sensorCount", "sensors", "commands");
        private static readonly PackJson Commands = Source["commands"].Object("speed", "setSpeed", "mode", "setMode", "info", "temperature");
        internal static readonly HidFeatureCommand Speed = Read("speed"), SetSpeed = Read("setSpeed"),
            Mode = Read("mode"), SetMode = Read("setMode"), Info = Read("info"), Temperature = Read("temperature");
        internal static readonly byte ClassId = Source["class"].Byte(), ThermalId = Source["id"].Byte();
        internal static readonly int Minimum = Source["minimum"].Integer(0, Info.Size - 1), Maximum = Source["maximum"].Integer(0, Info.Size - 1),
            RangeUnit = Source["rangeUnit"].Integer(1, 1000), SensorCount = Source["sensorCount"].Integer(0, Temperature.Size - 2),
            Sensors = Source["sensors"].Integer(SensorCount + 1, Temperature.Size - 1);
        private static HidFeatureCommand Read(string key) => HidFeatureCommand.Parse(Commands[key]);
    }

    internal static class Elsa
    {
        private static readonly PackJson Source = Data["elsa"].Object("request", "response", "commands", "acknowledged", "editionLE",
            "curveStart", "pumpLed", "fanLed", "curve", "temperature", "pair", "fan", "pump");
        private static readonly PackJson Request = Source["request"].Object("length", "reportId", "class", "id", "commandId", "payload");
        private static readonly PackJson Response = Source["response"].Object("length", "class", "id", "classDelta", "idDelta", "ack", "success");
        private static readonly PackJson Commands = Source["commands"].Object("info", "fan", "pump", "fanCurve", "pumpCurve",
            "setFan", "setPump", "brightness", "setBrightness", "temperature", "setFanCurve", "setPumpCurve");
        internal static readonly byte ReportId = Request["reportId"].Byte(), CommandId = Request["commandId"].Byte();
        internal static readonly int Output = Request["length"].Integer(65, 65), Input = Response["length"].Integer(64, 64),
            Payload = Request["payload"].Integer(3, Output - 1), RequestClass = Request["class"].Integer(1, Payload - 1),
            RequestId = Request["id"].Integer(1, Payload - 1), ResponseClass = Response["class"].Integer(0, Input - 1),
            ResponseId = Response["id"].Integer(0, Input - 1), ClassDelta = Response["classDelta"].Byte(),
            IdDelta = Response["idDelta"].Byte(), Ack = Response["ack"].Integer(0, Input - 1), Success = Response["success"].Byte();
        internal static readonly byte Info = Commands["info"].Byte(), FanInfo = Commands["fan"].Byte(), PumpInfo = Commands["pump"].Byte(),
            FanCurve = Commands["fanCurve"].Byte(), PumpCurve = Commands["pumpCurve"].Byte(), SetFan = Commands["setFan"].Byte(),
            SetPump = Commands["setPump"].Byte(), Brightness = Commands["brightness"].Byte(), SetBrightness = Commands["setBrightness"].Byte(),
            Temperature = Commands["temperature"].Byte(), SetFanCurve = Commands["setFanCurve"].Byte(), SetPumpCurve = Commands["setPumpCurve"].Byte();
        private static readonly HashSet<byte> Acknowledged = Source["acknowledged"].Array(1, 12).Select(key => Commands[key.Text()].Byte()).ToHashSet();
        internal static readonly int Edition = Source["editionLE"].Integer(0, Input - 2), PumpLed = Field(Source, "pumpLed"),
            FanLed = Field(Source, "fanLed"), CurveStart = Source["curveStart"].Integer(0, Input - RazerThermalAccessoryProtocol.CurvePointCount);
        private static readonly PackJson FanReply = Source["fan"].Object("index", "connected", "mode", "rpmBE", "target", "actual");
        private static readonly PackJson PumpReply = Source["pump"].Object("connected", "mode", "whole", "fraction", "unavailable", "rpmBE", "target", "actual");
        internal static readonly int FanIndex = Field(FanReply, "index"), FanConnected = Field(FanReply, "connected"), FanMode = Field(FanReply, "mode"),
            FanSpeed = Field(FanReply, "rpmBE", 2), FanTarget = Field(FanReply, "target"), FanActual = Field(FanReply, "actual"),
            PumpConnected = Field(PumpReply, "connected"), PumpMode = Field(PumpReply, "mode"), PumpWhole = Field(PumpReply, "whole"),
            PumpFraction = Field(PumpReply, "fraction"), Unavailable = PumpReply["unavailable"].Byte(), PumpSpeed = Field(PumpReply, "rpmBE", 2),
            PumpTarget = Field(PumpReply, "target"), PumpActual = Field(PumpReply, "actual");
        private static readonly PackJson Curve = Source["curve"].Object("length", "mode", "points");
        internal static readonly int CurveLength = Curve["length"].Integer(1, Output - Payload), CurveMode = Curve["mode"].Integer(0, CurveLength - 1),
            Points = Curve["points"].Integer(CurveMode + 1, CurveLength - RazerThermalAccessoryProtocol.CurvePointCount);
        private static readonly PackJson Pair = Source["pair"].Object("length", "selector", "value");
        private static readonly PackJson Temps = Source["temperature"].Object("length", "cpu", "gpu");
        private static readonly int PairLength = Pair["length"].Integer(2, Output - Payload), Selector = Pair["selector"].Integer(0, PairLength - 1),
            ValueOffset = Pair["value"].Integer(0, PairLength - 1), TempLength = Temps["length"].Integer(2, Output - Payload),
            Cpu = Temps["cpu"].Integer(0, TempLength - 1), Gpu = Temps["gpu"].Integer(0, TempLength - 1);

        static Elsa()
        {
            if (RequestClass == RequestId || ResponseClass == ResponseId || Ack == ResponseClass || Ack == ResponseId ||
                Selector == ValueOffset || Cpu == Gpu) throw Source.Error("overlapping-elsa-fields");
        }

        private static int Field(PackJson json, string key, int width = 1) => json[key].Integer(0, Input - width);
        internal static bool NeedsAck(byte command) => Acknowledged.Contains(command);
        internal static bool Supports(int input, int output) => (input == Input || input == Input + 1) && output >= Output;
        internal static byte[] PairPayload(int selector, int value)
        {
            var bytes = new byte[PairLength];
            bytes[Selector] = checked((byte)selector);
            bytes[ValueOffset] = checked((byte)value);
            return bytes;
        }
        internal static byte[] Temperatures(int cpu, int gpu)
        {
            var bytes = new byte[TempLength];
            bytes[Cpu] = checked((byte)cpu);
            bytes[Gpu] = checked((byte)gpu);
            return bytes;
        }
    }
}
