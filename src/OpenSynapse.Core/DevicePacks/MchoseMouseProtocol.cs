using System.Buffers.Binary;
using System.Collections.Immutable;

namespace OpenSynapse.Core.DevicePacks;

internal sealed class MchoseMouseProtocol(bool g3, int link, PackDpiRange limits, int[] rates) : IOfflineMouseProtocol
{
    internal static MchoseMouseProtocol Parse(PackJson spec, string id, int major, PackCapabilities caps)
    {
        spec.Object("id", "major", "link", "rates", "config", "battery");
        spec["id"].Require(id);
        if (major != 1) throw spec.Error("unsupported-version");
        spec["major"].Integer(1, 1);
        var g3 = id == "mchose.g3";
        int[] rates = g3 ? [125, 250, 500, 1000] : [125, 500, 1000, 2000, 4000, 8000];
        var limits = g3 ? new PackDpiRange(1, 6, 200, 12000, 1, false) : new PackDpiRange(1, 6, 50, 26000, 50, true);
        if (caps.BatteryUnit != PackBatteryUnit.Percent || caps.Stages != limits || !caps.PollingRate ||
            caps.StageSwitch != PackStageSwitch.None || caps.CurrentDpi is not null ||
            !caps.PollingRates.SequenceEqual(g3 ? Array.Empty<int>() : rates)) throw spec.Error("mchose-capabilities");
        if (!spec["rates"].Array(rates.Length, rates.Length).Select(v => v.Integer(125, 8000)).SequenceEqual(rates) ||
            spec["battery"].Byte() != (g3 ? 0x30 : 6) || spec["config"].Byte() != (g3 ? 0x0E : 0x67))
            throw spec.Error("mchose-layout");
        var link = spec["link"].Text() switch
        {
            "common" when g3 => 0, "usb" when !g3 => 1, "rf" when !g3 => 2, _ => throw spec.Error("mchose-link"),
        };
        return new(g3, link, limits, rates);
    }

    private static byte[] Feature(byte report, byte command, Func<byte[], byte[]> reply)
    {
        var request = new byte[report == 0x11 ? 21 : 65];
        request.AsSpan().Fill(0xFF);
        request[0] = report;
        request[1] = (byte)~command;
        var response = reply(request);
        if (response.Length != request.Length || response[0] != report || response[1] != (byte)~command)
            throw new InvalidDataException("l7.header");
        return response.Skip(2).Select(value => (byte)~value).ToArray();
    }

    private static byte[] Interrupt(byte command, byte page, Func<byte[], byte[]> reply)
    {
        var request = new byte[64];
        new byte[] { 0x55, command, 0xA5, 0x0B, page, 1, 1, 1 }.CopyTo(request, 0);
        var response = reply(request);
        if (response.Length != 64 || response[0] != 0xAA || response[1] != command) throw new InvalidDataException("g3.header");
        return response;
    }

    public PackMouseState Replay(Func<byte[], byte[]> reply) => Read(reply).State;

    private (PackMouseState State, byte[] Config) Read(Func<byte[], byte[]> reply)
    {
        var power = g3 ? Interrupt(0x30, 0x2E, reply) : Feature(0x11, 6, reply);
        if (!g3 && power is not [0x53, 0x52, 0xB0, 0, ..]) throw new InvalidDataException("l7.identity");
        var percent = power[g3 ? 8 : 9];
        var charging = power[g3 ? 9 : 10];
        if (percent > 100 || charging > 1) throw new InvalidDataException("mchose.power");
        var data = g3 ? Interrupt(0x0E, 0x30, reply) : Feature(0x12, 0x67, reply);
        var rate = g3 ? data[10] - 1 : data[link] >> 4;
        var count = data[g3 ? 11 : 16];
        var active = g3 ? data[12] : (data[link] & 15) + 1;
        if (rate < 0 || rate >= rates.Length || count is < 1 or > 6 || active < 1 || active > count)
            throw new InvalidDataException("mchose.config");
        var rows = ImmutableArray.CreateBuilder<PackDpiStage>(count);
        for (int i = 0; i < count; i++)
        {
            var x = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((g3 ? 13 : 4) + i * 2));
            var y = g3 ? x : BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(51 + i * 2));
            rows.Add(new((byte)(i + 1), x, y == 0 ? x : y));
        }
        var table = new PackStageTable((byte)active, rows.MoveToImmutable());
        if (!table.Fits(limits)) throw new InvalidDataException("mchose.dpi");
        return (new(percent, charging == 1, table, rates[rate]), data);
    }

    byte[][] IOfflineMouseProtocol.Encode(PackJson action, Func<byte[], byte[]> reply) =>
        action.Has("hz") ? [EncodeRate(reply, action["hz"].Integer(1, 8000))] : throw action.Error("unsupported-operation");

    internal byte[] EncodeRate(Func<byte[], byte[]> reply, int hz)
    {
        int code = Array.IndexOf(rates, hz);
        if (g3 || code < 0) throw new InvalidDataException("mchose.rate");
        // Command 41 replaces both links, so preserve the other nibble from the same snapshot.
        var data = Read(reply).Config;
        if (data[3 - link] >> 4 >= rates.Length) throw new InvalidDataException("mchose.other-rate");
        var frame = new byte[21];
        frame.AsSpan().Fill(0xFF);
        (frame[0], frame[1]) = (0x11, 0xBE);
        frame[2] = (byte)~(link == 1 ? code : data[1] >> 4);
        frame[3] = (byte)~(link == 2 ? code : data[2] >> 4);
        return frame;
    }
}
