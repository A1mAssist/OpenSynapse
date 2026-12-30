using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// A shared receiver PID can expose either format. Never select one by VID/PID alone.
internal static class ReceiverPowerProtocol
{
    private static readonly PackJson Profiles = TrustedHidData.Load("receiver-power");

    internal static DeclarativeHidProtocol Parse(PackJson spec, string id, PackJson caps)
    {
        spec.Object("id", "major", "request", "percentOffset", "statusOffset", "checksum");
        caps.Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        var profile = Profiles[id].Object("checksum", "operation");
        var battery = OfflineBatteryProtocol.ParseOperation(profile["operation"]);
        var request = battery.EncodeRequest();
        if (!spec["request"].Array(request.Length, request.Length).Select(b => b.Byte()).SequenceEqual(request))
            throw spec.Error("power-request");
        spec["checksum"].Require(profile["checksum"].Text());
        if (spec["percentOffset"].Byte() != battery.PercentOffset || spec["statusOffset"].Byte() != battery.StatusOffset)
            throw spec.Error("power-layout");
        return new(battery.Read) { ResponseError = reason => reason switch
        {
            "response.checksum" => "power.checksum",
            "response.percent" or "response.charging" => "power.value",
            _ => "power.header",
        } };
    }
}
