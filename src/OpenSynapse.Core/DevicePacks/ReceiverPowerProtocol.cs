using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// A shared receiver PID can expose either format. Never select one by VID/PID alone.
internal sealed class ReceiverPowerProtocol(OfflineBatteryProtocol battery) : IOfflineMouseProtocol, IOfflineKeyboardProtocol
{
    private static readonly PackJson Profiles = TrustedHidData.Load("receiver-power");

    internal static ReceiverPowerProtocol Parse(PackJson spec, string id, int major, PackJson caps)
    {
        spec.Object("id", "major", "request", "percentOffset", "statusOffset", "checksum");
        spec["id"].Require(id);
        if (major != 1) throw spec.Error("unsupported-version");
        spec["major"].Integer(1, 1);
        caps.Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        var profile = Profiles[id].Object("checksum", "operation");
        var battery = OfflineBatteryProtocol.ParseOperation(profile["operation"]);
        var request = battery.EncodeRequest();
        if (!spec["request"].Array(request.Length, request.Length).Select(b => b.Byte()).SequenceEqual(request))
            throw spec.Error("power-request");
        spec["checksum"].Require(profile["checksum"].Text());
        if (spec["percentOffset"].Byte() != battery.PercentOffset || spec["statusOffset"].Byte() != battery.StatusOffset)
            throw spec.Error("power-layout");
        return new(battery);
    }

    public PackMouseState Replay(Func<byte[], byte[]> reply)
    {
        // Keep legacy fixture error codes without mapping errors thrown by the exchange itself.
        var response = reply(battery.EncodeRequest());
        try
        {
            var (percent, charging) = battery.DecodeResponse(response);
            return new(percent, charging);
        }
        catch (InvalidDataException error)
        {
            throw new InvalidDataException(error.Message switch
            {
                "response.checksum" => "power.checksum",
                "response.percent" or "response.charging" => "power.value",
                _ => "power.header",
            }, error);
        }
    }

    PackKeyboardState IOfflineKeyboardProtocol.Replay(Func<byte[], byte[]> reply)
    {
        var state = Replay(reply);
        return new(Percent: state.BatteryPercent, Charging: state.Charging);
    }
    byte[] IOfflineKeyboardProtocol.Encode(PackJson action, Func<byte[], byte[]> reply) => throw action.Error("read-only");
}
