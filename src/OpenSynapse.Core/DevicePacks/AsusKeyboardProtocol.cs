using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

public sealed record PackKeyboardState(int? Profile = null, int? Percent = null, bool? Charging = null);

internal interface IOfflineKeyboardProtocol
{
    PackKeyboardState Replay(Func<byte[], byte[]> reply);
    byte[] Encode(PackJson action, Func<byte[], byte[]> reply);
}

internal sealed class AsusKeyboardProtocol(byte report, int length, int? percent, byte speed) : IOfflineKeyboardProtocol
{
    internal static AsusKeyboardProtocol Parse(PackJson spec, PackJson caps)
    {
        spec.Object("id", "major", "reportId", "length", "percentOffset", "staticSpeed");
        caps.Object("profile.get", "profile.set", CapabilityIds.BatteryGet, CapabilityIds.KeyboardEffectSet);
        caps["profile.get"].Object("slots")["slots"].Integer(6, 6);
        caps["profile.set"].Object("verify")["verify"].Require("offline");
        caps[CapabilityIds.KeyboardEffectSet].Object("mode")["mode"].Require("static");
        var report = spec["reportId"].Byte();
        var length = spec["length"].Integer(64, 65);
        var speed = spec["staticSpeed"].Byte();
        if ((report, length) is not ((0, 65) or (2, 64)) || speed is not (8 or 30)) throw spec.Error("keyboard-layout");
        int? percent = null;
        if (spec.Has("percentOffset"))
        {
            percent = spec["percentOffset"].Byte();
            if (percent is not (6 or 11)) throw spec.Error("battery-offset");
            caps[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        }
        else if (caps.Has(CapabilityIds.BatteryGet)) throw spec.Error("missing-battery-offset");
        return new(report, length, percent, speed);
    }

    private byte[] Packet(params ReadOnlySpan<byte> data)
    {
        var packet = new byte[length];
        packet[0] = report;
        data.CopyTo(packet.AsSpan(1));
        return packet;
    }

    public PackKeyboardState Replay(Func<byte[], byte[]> reply)
    {
        byte[] Read(byte page)
        {
            var response = reply(Packet(0x12, page));
            if (response.Length != length || response[0] != report || response[1] != 0x12 || response[2] != page)
                throw new InvalidDataException("keyboard.page");
            return response;
        }
        var slot = Read(0)[11];
        if (slot is < 1 or > 6) throw new InvalidDataException("keyboard.profile");
        // The device reports slot zero as six. Show one-based slots like the native UI.
        var profile = slot % 6 + 1;
        if (percent is not { } offset) return new(profile);
        var power = Read(1);
        if (power[offset] > 100 || power[9] > 1) throw new InvalidDataException("keyboard.power");
        return new(profile, power[offset], power[9] == 1);
    }

    public byte[] Encode(PackJson action, Func<byte[], byte[]> reply)
    {
        action.Object("profile", "rgb", "brightness");
        if (action.Has("profile"))
            return Packet(0x51, 0, 0, 0, (byte)(action.Object("profile")["profile"].Integer(1, 6) - 1));
        var rgb = action["rgb"].Array(3, 3).Select(c => c.Byte()).ToArray();
        if (rgb is [0, 0, 0]) throw action.Error("black-selects-random");
        return Packet(0x51, 0x2C, 0, 0, speed, (byte)action["brightness"].Integer(0, 100), 0, 0, 2, rgb[0], rgb[1], rgb[2]);
    }
}
