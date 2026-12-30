using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class AsusKeyboardProtocol(HidReportRequest envelope, int? percent, byte speed) : IOfflineKeyboardProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("asus-keyboard").Object("reports", "commandOffset", "read",
        "profile", "power", "static");
    private static readonly HidReportRequest[] Reports = Data["reports"].Array(1, 16)
        .Select(x => HidReportRequest.Parse(x, 65, null, null)).ToArray();
    private static readonly int MinLength = Reports.Min(r => r.Length);
    private static readonly int CommandOffset = Data["commandOffset"].Integer(1, MinLength - 1);
    private static readonly int Capacity = MinLength - CommandOffset;
    private static readonly PackJson Read = Data["read"].Object("command", "echo");
    private static readonly HidReportRequest Page = HidReportRequest.Parse(Read["command"], Capacity, null, "u8");
    private static readonly (int, int)[] Echo = Read["echo"].Array(1, MinLength)
        .Select(x => x.Integer(0, MinLength - 1)).Select(x => (x, x)).ToArray();
    private static readonly PackJson Profile = Data["profile"].Object("page", "slots", "set", "writeBase");
    private static readonly byte ProfilePage = Profile["page"].Byte();
    private static readonly HidByteLookup Slots = HidByteLookup.Parse(Profile["slots"], MinLength, 1, 16);
    private static readonly int SlotCount = Slots.Entries.Length;
    private static readonly int WriteBase = Profile["writeBase"].Integer(0, 1);
    private static readonly HidReportRequest SetProfile = HidReportRequest.Parse(Profile["set"], Capacity, null, "u8");
    private static readonly PackJson Power = Data["power"].Object("page", "percentOffsets", "charging");
    private static readonly byte PowerPage = Power["page"].Byte();
    private static readonly int[] PercentOffsets = Power["percentOffsets"].Array(1, MinLength)
        .Select(x => x.Integer(CommandOffset + Page.Length, MinLength - 1)).ToArray();
    private static readonly HidByteLookup Charging = HidByteLookup.Parse(Power["charging"], MinLength, 0, 1, [.. PercentOffsets]);
    private static readonly PackJson Light = Data["static"].Object("set", "speeds", "maxBrightness", "blackSelectsRandom");
    private static readonly byte[] Speeds = Light["speeds"].Array(1, 16).Select(x => x.Byte()).ToArray();
    private static readonly int MaxBrightness = Light["maxBrightness"].Byte();
    private static readonly bool BlackSelectsRandom = Light["blackSelectsRandom"].Boolean();
    private static readonly HidReportRequest SetStatic = HidReportRequest.Parse(Light["set"], Capacity, 5, null);

    internal static AsusKeyboardProtocol Parse(PackJson spec, PackJson caps)
    {
        spec.Object("id", "major", "reportId", "length", "percentOffset", "staticSpeed");
        caps.Object("profile.get", "profile.set", CapabilityIds.BatteryGet, CapabilityIds.KeyboardEffectSet);
        caps["profile.get"].Object("slots")["slots"].Integer(SlotCount, SlotCount);
        caps["profile.set"].Object("verify")["verify"].Require("offline");
        caps[CapabilityIds.KeyboardEffectSet].Object("mode")["mode"].Require("static");
        var report = spec["reportId"].Byte();
        var length = spec["length"].Integer(MinLength, Reports.Max(r => r.Length));
        var speed = spec["staticSpeed"].Byte();
        var frame = Reports.SingleOrDefault(r => r.Length == length && r.Encode()[0] == report);
        if (frame is null || !Speeds.Contains(speed)) throw spec.Error("keyboard-layout");
        int? percent = null;
        if (spec.Has("percentOffset"))
        {
            percent = spec["percentOffset"].Byte();
            if (!PercentOffsets.Contains(percent.Value)) throw spec.Error("battery-offset");
            caps[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        }
        else if (caps.Has(CapabilityIds.BatteryGet)) throw spec.Error("missing-battery-offset");
        return new(frame, percent, speed);
    }

    // Command offsets are relative to the payload. Readback fields include the report-ID prefix.
    private byte[] Packet(byte[] command)
    {
        var packet = envelope.Encode();
        command.CopyTo(packet, CommandOffset);
        return packet;
    }

    public PackKeyboardState Replay(Func<byte[], byte[]> reply)
    {
        byte[] Query(byte page)
        {
            var request = Packet(Page.Encode(value: page));
            var response = reply([.. request]);
            if (response.Length != envelope.Length || HidReportExchange.MismatchedEcho(response, request, Echo) is not null)
                throw new InvalidDataException("keyboard.page");
            return response;
        }
        var profile = Slots.Read(Query(ProfilePage)) ?? throw new InvalidDataException("keyboard.profile");
        if (percent is not { } offset) return new(profile);
        var power = Query(PowerPage);
        if (power[offset] > 100 || Charging.Read(power) is not { } charging) throw new InvalidDataException("keyboard.power");
        return new(profile, power[offset], charging == 1);
    }

    public byte[] Encode(PackJson action, Func<byte[], byte[]> reply)
    {
        action.Object("profile", "rgb", "brightness");
        if (action.Has("profile"))
        {
            var slot = action.Object("profile")["profile"].Integer(1, SlotCount);
            return Packet(SetProfile.Encode(value: (byte)(slot - 1 + WriteBase)));
        }
        var rgb = action["rgb"].Array(3, 3).Select(c => c.Byte()).ToArray();
        if (BlackSelectsRandom && rgb is [0, 0, 0]) throw action.Error("black-selects-random");
        var brightness = (byte)action["brightness"].Integer(0, MaxBrightness);
        return Packet(SetStatic.Encode([speed, brightness, .. rgb]));
    }
}
