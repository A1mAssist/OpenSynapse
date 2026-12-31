using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGamepadProtocol
{
    private const int PayloadCapacity = RazerFeatureReport.Length - RazerFeatureReport.ArgumentsOffset - 2;

    private enum Command
    {
        BatteryGet, ControlIdsGet, AnalogControlGet, SensitivityGet, SensitivitySet, ZonesGet, ZonesSet,
        VibrationGet, VibrationSet, AdcMaskGet, AdcMaskSet, CircularityGet, CircularitySet,
        TriggerRangeGet, TriggerRangeSet, TriggerModeGet, TriggerModeSet, DigitalTriggerGet, DigitalTriggerSet,
        IgnoreDPadDiagonalsGet, IgnoreDPadDiagonalsSet, RawInputGet, CalibrationGet, CalibrationSet, SocdGet, SocdSet,
        ControllerModeSwitchGet, ControllerModeSwitchSet, ActiveProfileGet, ActiveProfileSet, ProfileIdsGet,
        ButtonIdsGet, ButtonAssignmentGet, ButtonAssignmentSet, PollingGet, PollingSet, HighSpeedPollingGet,
        HighSpeedPollingSet, DockExtendedFirmwareGet, ChromaRegionIdsGet, ChromaEffectIdsGet, ChromaEffectGet,
        ChromaEffectSet, ChromaFrameSet, ChromaBrightnessGet, ChromaBrightnessSet, InterhapticsModeGet,
        InterhapticsModeSet, InterhapticsIntensityGet, InterhapticsIntensitySet,
    }

    internal enum AssignmentPayload { Byte, BytePair, Word, TurboKey, TurboButton, RepeatedMacro, DpiClutch }

    private static readonly GamepadWire Wire = new(TrustedHidData.Load("razer-gamepad"));

    internal static IReadOnlyList<byte> StickIds => Wire.ControlIds;
    internal static IReadOnlyList<byte> MotorIds => Wire.MotorIds;
    internal static byte InitialTransaction => Wire.LastTransaction;
    internal static int AssignmentDataLength => Wire.AssignmentDataLength;
    internal static int CalibrationValueCount => Wire.CalibrationValueCount;
    internal static byte NextTransaction(byte current) =>
        current >= Wire.LastTransaction ? Wire.FirstTransaction : (byte)(current + 1);
    internal static byte EndpointReportId(ushort canonicalProductId) =>
        Wire.ReportIdProducts.Contains(canonicalProductId) ? Wire.OverrideReportId : Wire.DefaultReportId;
    internal static IReadOnlyList<int> PollingRates(bool highSpeed) =>
        (highSpeed ? Wire.HighSpeedPolling : Wire.StandardPolling).Rates;

    internal static RazerGamepadFunctionData EncodeAssignment(RazerGamepadFunction function,
        AssignmentPayload? payload = null, ReadOnlySpan<ushort> values = default)
    {
        var data = new byte[AssignmentDataLength];
        if (payload is null) return new(function, 0, data);
        var layout = Wire.AssignmentPayloads[payload.Value];
        layout.Write(data, values);
        return new(function, (byte)layout.Length, data);
    }

    private static byte EncodeAssignmentFunction(RazerGamepadFunction function) =>
        Wire.AssignmentFunctionCodes.GetValueOrDefault(function, (byte)function);

    private static RazerGamepadFunction DecodeAssignmentFunction(byte code) =>
        Wire.AssignmentFunctions.GetValueOrDefault(code, (RazerGamepadFunction)code);

    private static byte[] Create(byte tx, Command command, ReadOnlySpan<byte> arguments = default, int additionalSize = 0)
    {
        var spec = Wire.Commands[command];
        var report = RazerFeatureReport.CreateRequest(tx, checked((byte)(spec.Size + additionalSize)),
            spec.Class, spec.Id, arguments);
        report[0] = Wire.DefaultReportId;
        return report;
    }

    private static byte[] Create(byte tx, Command command, FieldLayout layout, ReadOnlySpan<ushort> values)
    {
        Span<byte> payload = stackalloc byte[layout.Length];
        payload.Clear();
        layout.Write(payload, values);
        return Create(tx, command, payload);
    }

    private sealed class GamepadWire
    {
        internal readonly byte DefaultReportId, OverrideReportId, FirstTransaction, LastTransaction;
        internal readonly HashSet<ushort> ReportIdProducts;
        internal readonly IReadOnlyList<byte> ControlIds, MotorIds, VibrationScales;
        internal readonly PollingTable StandardPolling, HighSpeedPolling;
        internal readonly Dictionary<Command, HidFeatureCommand> Commands;
        internal readonly FieldLayout Single, Pair, ProfileControlValue, ProfileControlPair, Zones, Assignment,
            AdcMask, RawInput, ChromaRegion, ChromaEffect, ChromaFrame, Rgb;
        internal readonly int AssignmentDataLength, CalibrationSelector, CalibrationValues, CalibrationValueCount;
        internal readonly Dictionary<RazerGamepadFunction, byte> AssignmentFunctionCodes;
        internal readonly Dictionary<byte, RazerGamepadFunction> AssignmentFunctions;
        internal readonly Dictionary<AssignmentPayload, FieldLayout> AssignmentPayloads;
        internal readonly Dictionary<byte, (int First, int Count)> CalibrationBlocks;

        internal GamepadWire(PackJson json)
        {
            json.Object("defaultReportId", "reportIdOverrides", "transactionRange", "controlIds", "motorIds",
                "vibrationScales", "polling", "commands", "layouts", "assignmentDataLength", "calibration",
                "assignmentFunctionCodes", "assignmentPayloads");
            DefaultReportId = json["defaultReportId"].Byte();
            var overrides = json["reportIdOverrides"].Object("reportId", "products");
            OverrideReportId = overrides["reportId"].Byte();
            ReportIdProducts = overrides["products"].Array(1, 32).Select(product => product.HexId()).ToHashSet();
            var range = json["transactionRange"].Array(2, 2);
            FirstTransaction = range[0].Byte();
            LastTransaction = (byte)range[1].Integer(FirstTransaction, byte.MaxValue);
            ControlIds = Bytes(json["controlIds"], 2);
            MotorIds = Bytes(json["motorIds"], 4);
            VibrationScales = Bytes(json["vibrationScales"], 7);
            var polling = json["polling"].Object("standard", "highSpeed");
            StandardPolling = new(polling["standard"]);
            HighSpeedPolling = new(polling["highSpeed"]);

            var names = Enum.GetValues<Command>().ToDictionary(command => command,
                command => char.ToLowerInvariant(command.ToString()[0]) + command.ToString()[1..]);
            var commands = json["commands"].Object(names.Values.ToArray());
            Commands = names.ToDictionary(entry => entry.Key, entry => HidFeatureCommand.Parse(commands[entry.Value]));

            var layout = json["layouts"].Object("single", "pair", "profileControlValue", "profileControlPair", "zones",
                "assignment", "adcMask", "rawInput", "chromaRegion", "chromaEffect", "chromaFrame", "rgb");
            Single = new(layout["single"], 1);
            Pair = new(layout["pair"], 2);
            ProfileControlValue = new(layout["profileControlValue"], 3);
            ProfileControlPair = new(layout["profileControlPair"], 4);
            Zones = new(layout["zones"], 6);
            Assignment = new(layout["assignment"], 5);
            AdcMask = new(layout["adcMask"], 1);
            RawInput = new(layout["rawInput"], 6);
            ChromaRegion = new(layout["chromaRegion"], 5);
            ChromaEffect = new(layout["chromaEffect"], 6);
            ChromaFrame = new(layout["chromaFrame"], 5);
            Rgb = new(layout["rgb"], 3);
            AssignmentDataLength = json["assignmentDataLength"].Integer(1, PayloadCapacity - Assignment.Length);
            if (Assignment.Length + AssignmentDataLength != Commands[Command.ButtonAssignmentSet].Size ||
                Assignment.Length + AssignmentDataLength != Commands[Command.ButtonAssignmentGet].Size ||
                ChromaEffect.Length != Commands[Command.ChromaEffectSet].Size ||
                ChromaFrame.Length != Commands[Command.ChromaFrameSet].Size)
                throw layout.Error("layout-size");

            var functions = Enum.GetValues<RazerGamepadFunction>();
            var codes = json["assignmentFunctionCodes"].Object(functions.Select(value => value.ToString()).ToArray());
            AssignmentFunctionCodes = [];
            AssignmentFunctions = [];
            foreach (var function in functions)
            {
                var code = codes[function.ToString()].Byte();
                if (!AssignmentFunctions.TryAdd(code, function)) throw codes.Error("duplicate-function-code");
                AssignmentFunctionCodes.Add(function, code);
            }

            var payloadKinds = Enum.GetValues<AssignmentPayload>();
            var payloads = json["assignmentPayloads"].Object(payloadKinds.Select(value => value.ToString()).ToArray());
            AssignmentPayloads = payloadKinds.ToDictionary(kind => kind, kind => new FieldLayout(payloads[kind.ToString()], kind switch
            {
                AssignmentPayload.Byte or AssignmentPayload.Word => 1,
                AssignmentPayload.BytePair or AssignmentPayload.TurboButton or AssignmentPayload.RepeatedMacro => 2,
                _ => 3,
            }, AssignmentDataLength));

            var calibration = json["calibration"].Object("selectorOffset", "valuesOffset", "valueCount", "blocks");
            var capacity = Math.Min(Commands[Command.CalibrationGet].Size, Commands[Command.CalibrationSet].Size);
            CalibrationValues = calibration["valuesOffset"].Integer(1, capacity - 2);
            CalibrationSelector = calibration["selectorOffset"].Integer(0, CalibrationValues - 1);
            CalibrationValueCount = calibration["valueCount"].Integer(1, (capacity - CalibrationValues) / 2);
            CalibrationBlocks = [];
            var occupied = new HashSet<int>();
            foreach (var block in calibration["blocks"].Array(4, 4))
            {
                var fields = block.Array(3, 3);
                var first = fields[1].Integer(0, CalibrationValueCount - 1);
                var count = fields[2].Integer(1, CalibrationValueCount - first);
                if (!CalibrationBlocks.TryAdd(fields[0].Byte(), (first, count)) ||
                    !Enumerable.Range(first, count).All(occupied.Add)) throw block.Error("overlap");
            }
            if (occupied.Count != CalibrationValueCount) throw calibration.Error("missing-calibration-values");
        }

        private static IReadOnlyList<byte> Bytes(PackJson json, int count) =>
            Array.AsReadOnly(json.Array(count, count).Select(value => value.Byte()).ToArray());
    }

    private sealed class PollingTable
    {
        private readonly Dictionary<int, byte> _codes = [];
        private readonly Dictionary<byte, int> _rates = [];
        internal IReadOnlyList<int> Rates { get; }

        internal PollingTable(PackJson json)
        {
            var rates = new List<int>();
            foreach (var item in json.Array(1, 16))
            {
                var pair = item.Array(2, 2);
                var rate = pair[0].Integer(1, 8000);
                var code = pair[1].Byte();
                if (!_codes.TryAdd(rate, code) || !_rates.TryAdd(code, rate)) throw item.Error("duplicate");
                rates.Add(rate);
            }
            Rates = rates.AsReadOnly();
        }

        internal byte Encode(int hertz) => _codes.TryGetValue(hertz, out var code)
            ? code : throw new ArgumentOutOfRangeException(nameof(hertz));
        internal int Decode(byte code) => _rates.TryGetValue(code, out var rate)
            ? rate : throw new InvalidDataException($"Unknown gamepad polling code 0x{code:X2}.");
    }

    private sealed class FieldLayout
    {
        private readonly (int Offset, int Width)[] _fields;
        internal int Length { get; }

        internal FieldLayout(PackJson json, int fields, int capacity = PayloadCapacity)
        {
            var occupied = new HashSet<int>();
            _fields = json.Array(fields, fields).Select(field =>
            {
                var tuple = field.Array(2, 2);
                var width = tuple[1].Text() switch
                {
                    "u8" => 1,
                    "u16be" => 2,
                    _ => throw tuple[1].Error("unsupported-value"),
                };
                var offset = tuple[0].Integer(0, capacity - width);
                if (!Enumerable.Range(offset, width).All(occupied.Add)) throw field.Error("overlap");
                return (offset, width);
            }).ToArray();
            Length = _fields.Max(field => field.Offset + field.Width);
        }

        internal void Write(Span<byte> payload, ReadOnlySpan<ushort> values)
        {
            for (var index = 0; index < values.Length; index++)
            {
                var (offset, width) = _fields[index];
                if (width == 1) payload[offset] = checked((byte)values[index]);
                else BinaryPrimitives.WriteUInt16BigEndian(payload[offset..], values[index]);
            }
        }

        internal ushort Read(ReadOnlySpan<byte> payload, int field)
        {
            var (offset, width) = _fields[field];
            return width == 1 ? payload[offset] : BinaryPrimitives.ReadUInt16BigEndian(payload[offset..]);
        }

        internal byte ReadByte(ReadOnlySpan<byte> payload, int field) => checked((byte)Read(payload, field));
    }
}
