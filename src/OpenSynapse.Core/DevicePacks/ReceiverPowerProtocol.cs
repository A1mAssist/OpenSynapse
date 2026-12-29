using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// A shared receiver PID can expose either format. Never select one by VID/PID alone.
internal sealed class ReceiverPowerProtocol : IOfflineMouseProtocol, IOfflineKeyboardProtocol
{
    private readonly byte[] _request;
    private readonly bool _compx;

    private ReceiverPowerProtocol(bool compx)
    {
        _compx = compx;
        _request = new byte[compx ? 17 : 20];
        if (compx) (_request[0], _request[1], _request[16]) = (8, 4, 0x49);
        else (_request[0], _request[1], _request[2], _request[19]) = (0x13, 0x4A, 1, 0x5E);
    }

    internal static ReceiverPowerProtocol Parse(PackJson spec, string id, int major, PackJson caps)
    {
        spec.Object("id", "major", "request", "percentOffset", "statusOffset", "checksum");
        spec["id"].Require(id);
        if (major != 1) throw spec.Error("unsupported-version");
        spec["major"].Integer(1, 1);
        caps.Object(CapabilityIds.BatteryGet)[CapabilityIds.BatteryGet].Object("unit")["unit"].Require("percent");
        var compx = id == "compx.power";
        var reader = new ReceiverPowerProtocol(compx);
        var size = reader._request.Length;
        if (!spec["request"].Array(size, size).Select(b => b.Byte()).SequenceEqual(reader._request))
            throw spec.Error("power-request");
        spec["checksum"].Require(compx ? "sum55" : "sum8");
        if (spec["percentOffset"].Byte() != (compx ? 6 : 5) || spec["statusOffset"].Byte() != (compx ? 7 : 6))
            throw spec.Error("power-layout");
        return reader;
    }

    private PackKeyboardState Power(Func<byte[], byte[]> reply)
    {
        var data = reply([.. _request]);
        if (data.Length != _request.Length || !data.AsSpan().StartsWith(_request.AsSpan(0, _compx ? 2 : 4)))
            throw new InvalidDataException("power.header");
        int sum = 0;
        foreach (byte b in data.AsSpan(0, data.Length - 1)) sum += b;
        if (((_compx ? 0x55 - sum : sum) & 255) != data[^1]) throw new InvalidDataException("power.checksum");
        var percent = data[_compx ? 6 : 5];
        var status = _compx ? data[7] : data[6] >> 4;
        if (percent > 100 || !_compx && percent == 0 || status > 1) throw new InvalidDataException("power.value");
        return new(Percent: percent, Charging: status == 1);
    }

    PackKeyboardState IOfflineKeyboardProtocol.Replay(Func<byte[], byte[]> reply) => Power(reply);
    byte[] IOfflineKeyboardProtocol.Encode(PackJson action, Func<byte[], byte[]> reply) => throw action.Error("read-only");

    public PackMouseState Replay(Func<byte[], byte[]> reply)
    {
        var state = Power(reply);
        return new(state.Percent, state.Charging);
    }
}
