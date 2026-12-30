using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

internal static class AsusKeyboardProtocol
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

    internal static DeclarativeHidProtocol Parse(PackJson spec, PackJson caps)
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
        // Command offsets are payload-relative; response offsets include the report ID.
        HidReportRequest Packet(byte[] command)
        {
            var packet = frame.Encode();
            command.CopyTo(packet, CommandOffset);
            return new(packet, null, null, false);
        }
        HidReportExchange Query(byte page) => new(Packet(Page.Encode(value: page)), length,
            new Dictionary<int, byte> { [0] = report }, null, null, Echo, headerError: "keyboard.page");

        var read = HidReportSequence.Single(Query(ProfilePage), (state, data) =>
            state.Keyboard = new(Profile: Slots.Read(data) ?? throw new InvalidDataException("keyboard.profile")));
        if (spec.Has("percentOffset"))
        {
            var offset = spec["percentOffset"].Byte();
            if (!PercentOffsets.Contains(offset)) throw spec.Error("battery-offset");
            caps[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
            read = HidReportSequence.Join(read, HidReportSequence.Single(Query(PowerPage), (state, data) =>
            {
                if (data[offset] > 100 || Charging.Read(data) is not { } charging) throw new InvalidDataException("keyboard.power");
                state.Keyboard = state.Keyboard with { Percent = data[offset], Charging = charging == 1 };
            }));
        }
        else if (caps.Has(CapabilityIds.BatteryGet)) throw spec.Error("missing-battery-offset");
        return new(read) { KeyboardWrite = action => new(null, [Packet(Command(action, speed))], null) };
    }

    private static byte[] Command(PackJson action, byte speed)
    {
        action.Object("profile", "rgb", "brightness");
        if (action.Has("profile"))
        {
            var slot = action.Object("profile")["profile"].Integer(1, SlotCount);
            return SetProfile.Encode(value: (byte)(slot - 1 + WriteBase));
        }
        var rgb = action["rgb"].Array(3, 3).Select(c => c.Byte()).ToArray();
        if (BlackSelectsRandom && rgb is [0, 0, 0]) throw action.Error("black-selects-random");
        var brightness = (byte)action["brightness"].Integer(0, MaxBrightness);
        return SetStatic.Encode([speed, brightness, .. rgb]);
    }
}
