using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class BladeThermalWire
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-blade-thermal")
        .Object("transaction", "profile", "commands", "scalar", "list", "info", "table");
    private static readonly PackJson Commands = Data["commands"].Object("fanIds", "currentSpeed", "advancedMode",
        "fanInformation", "dutyCycle", "thermalReading", "fanTarget", "setTarget", "setTable", "setDutyCycle", "setMode", "setAdvancedMode");
    private static readonly PackJson Scalar = Data["scalar"].Object("object", "fan", "value", "omittedProfile", "rpmUnit");
    private static readonly PackJson List = Data["list"].Object("count", "start", "maxFanIds");
    private static readonly PackJson Info = Data["info"].Object("classId", "gpu", "vram", "fields");
    private static readonly PackJson Table = Data["table"].Object("headerLength", "stageLength", "temperature", "targetBe", "terminator");

    internal static readonly byte Transaction = Data["transaction"].Byte();
    internal static readonly byte Profile = Data["profile"].Byte();
    internal static readonly int ObjectOffset = Scalar["object"].Integer(0, 2);
    internal static readonly int FanOffset = Scalar["fan"].Integer(0, 2);
    internal static readonly int ValueOffset = Scalar["value"].Integer(0, 2);
    internal static readonly byte OmittedProfile = Scalar["omittedProfile"].Byte();
    internal static readonly int RpmUnit = Scalar["rpmUnit"].Integer(1, 1000);
    internal static readonly int CountOffset = List["count"].Integer(0, 0);
    internal static readonly int ListStart = List["start"].Integer(1, 79);
    internal static readonly int MaxFanIds = List["maxFanIds"].Integer(1, 80 - ListStart);
    internal static readonly int TableHeaderLength = Table["headerLength"].Integer(3, 80);
    internal static readonly int TableStageLength = Table["stageLength"].Integer(3, 76);
    internal static readonly int Temperature = Table["temperature"].Integer(0, TableStageLength - 1);
    internal static readonly int Target = Table["targetBe"].Integer(0, TableStageLength - 2);
    internal static readonly byte TableTerminator = Table["terminator"].Byte();

    internal static readonly HidFeatureCommand FanIds = Read("fanIds");
    internal static readonly HidFeatureCommand CurrentSpeed = Read("currentSpeed");
    internal static readonly HidFeatureCommand AdvancedMode = Read("advancedMode");
    internal static readonly HidFeatureCommand FanInformation = Read("fanInformation");
    internal static readonly HidFeatureCommand DutyCycle = Read("dutyCycle");
    internal static readonly HidFeatureCommand ThermalReading = Read("thermalReading");
    internal static readonly HidFeatureCommand FanTarget = Read("fanTarget");
    internal static readonly HidFeatureCommand SetTarget = Read("setTarget");
    internal static readonly HidFeatureCommand SetTable = Read("setTable");
    internal static readonly HidFeatureCommand SetDutyCycle = Read("setDutyCycle");
    internal static readonly HidFeatureCommand SetMode = Read("setMode");
    private static readonly int FanModeOffset = SetMode.Size - 1;
    internal static readonly HidFeatureCommand SetAdvancedMode = Read("setAdvancedMode");
    internal static readonly byte InfoClass = Info["classId"].Byte();
    internal static readonly int GpuOffset = Info["gpu"].Integer(1, FanInformation.Size - 2);
    internal static readonly int VramOffset = Info["vram"].Integer(1, FanInformation.Size - 2);
    internal static readonly int FieldsOffset = Info["fields"].Integer(1, FanInformation.Size - 7);

    static BladeThermalWire()
    {
        if (new[] { ObjectOffset, FanOffset, ValueOffset }.Distinct().Count() != 3 ||
            SetTable.Size < TableHeaderLength + TableStageLength + 1 || ThermalReading.Size <= ListStart ||
            Temperature == Target || Temperature == Target + 1 || BladeFanLimits.StepRpm % RpmUnit != 0 ||
            ListStart + MaxFanIds > FanIds.Size || SetMode.Size != 4 ||
            new[] { CurrentSpeed, AdvancedMode, DutyCycle, FanTarget, SetTarget, SetDutyCycle, SetAdvancedMode }.Any(c => c.Size != 3) ||
            GpuOffset + 2 > VramOffset || VramOffset + 2 > FieldsOffset)
            throw Data.Error("invalid thermal wire layout");
    }

    internal static byte[] Request(HidFeatureCommand command, ReadOnlySpan<byte> payload) =>
        RazerFeatureReport.CreateRequest(Transaction, command.Size, command.Class, command.Id, payload);

    internal static byte[] ScalarRequest(HidFeatureCommand command, byte selector, byte fan, byte value = 0)
    {
        Span<byte> arguments = stackalloc byte[3];
        WriteSelector(arguments, selector, fan, value);
        return Request(command, arguments);
    }

    internal static void WriteSelector(Span<byte> arguments, byte selector, byte fan, byte value)
    {
        arguments[ObjectOffset] = selector;
        arguments[FanOffset] = fan;
        arguments[ValueOffset] = value;
    }

    internal static byte[] ModePayload(byte profile, byte zone, byte performance = 0, byte mode = 0)
    {
        var payload = new byte[SetMode.Size];
        WriteSelector(payload, profile, zone, performance);
        payload[FanModeOffset] = mode;
        return payload;
    }

    internal static void ValidateModeResponse(ReadOnlySpan<byte> request, ReadOnlySpan<byte> response,
        byte expectedProfile, byte expectedZone)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, SetMode.Size, allowRemainingPacketsMismatch: true) ||
            response[RazerFeatureReport.DataSizeOffset] > RazerFeatureReport.Frame.Capacity)
            throw new InvalidOperationException("Blade returned an invalid performance and fan state report.");

        // Older firmware can leave selectors at 0 instead of echoing the request.
        var payload = response[RazerFeatureReport.ArgumentsOffset..];
        var profile = payload[ObjectOffset];
        if (profile != OmittedProfile && profile != expectedProfile)
            throw new InvalidOperationException($"Blade returned the wrong thermal profile: {profile}.");
        var zone = payload[FanOffset];
        if (zone != OmittedProfile && zone != expectedZone)
            throw new InvalidOperationException($"Blade returned the wrong fan zone: {zone}.");
    }

    internal static (byte Performance, byte Fan) ReadModeFields(ReadOnlySpan<byte> report)
    {
        var payload = report[RazerFeatureReport.ArgumentsOffset..];
        return (payload[ValueOffset], payload[FanModeOffset]);
    }

    internal static HidFeatureCommand Read(string name) => HidFeatureCommand.Parse(Commands[name]);
}
