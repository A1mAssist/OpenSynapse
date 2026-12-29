using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// VIA's 32-byte Raw HID payload excludes the Windows report-ID prefix.
internal sealed class ViaKeyboardProtocol((byte Layer, byte Row, byte Column)[] cells) : IOfflineKeyboardProtocol
{
    internal static ViaKeyboardProtocol Parse(PackJson spec, PackJson caps)
    {
        spec.Object("id", "major", "cells");
        caps.Object(CapabilityIds.ObmAssignmentGet, CapabilityIds.ObmAssignmentSet);
        caps[CapabilityIds.ObmAssignmentGet].Object("type")["type"].Require("qmk16be");
        caps[CapabilityIds.ObmAssignmentSet].Object("verify")["verify"].Require("offline");
        var cells = spec["cells"].Array(1, 14).Select(cell =>
        {
            var xyz = cell.Array(3, 3);
            return ((byte)xyz[0].Integer(0, 31), (byte)xyz[1].Integer(0, 31), (byte)xyz[2].Integer(0, 31));
        }).ToArray();
        if (cells.Distinct().Count() != cells.Length) throw spec.Error("duplicate-cell");
        return new(cells);
    }

    private static byte[] Frame(byte command, byte layer = 0, byte row = 0, byte column = 0)
    {
        var frame = new byte[32];
        (frame[0], frame[1], frame[2], frame[3]) = (command, layer, row, column);
        return frame;
    }

    public PackKeyboardState Replay(Func<byte[], byte[]> reply)
    {
        byte[] Query(byte[] request, int echo)
        {
            var response = reply(request);
            if (response.Length != 32 || !response.AsSpan().StartsWith(request.AsSpan(0, echo)))
                throw new InvalidDataException("via.echo");
            return response;
        }
        var version = BinaryPrimitives.ReadUInt16BigEndian(Query(Frame(1), 1).AsSpan(1));
        if (version is not (12 or 13)) throw new InvalidDataException("via.version");
        var layers = Query(Frame(0x11), 1)[1];
        if (layers is 0 or > 32 || cells.Any(cell => cell.Layer >= layers)) throw new InvalidDataException("via.layer");
        var keys = cells.Select(cell =>
        {
            var frame = Query(Frame(4, cell.Layer, cell.Row, cell.Column), 4);
            return new PackKeyReading(cell.Layer, cell.Row, cell.Column, BinaryPrimitives.ReadUInt16BigEndian(frame.AsSpan(4)));
        }).ToArray();
        return new(ViaVersion: version, Layers: layers, Keys: keys);
    }

    public byte[] Encode(PackJson action, Func<byte[], byte[]> reply)
    {
        action.Object("cell", "code");
        var index = action["cell"].Integer(0, cells.Length - 1);
        var code = (ushort)action["code"].Integer(0, 65535);
        var key = Replay(reply).Keys![index];
        var frame = Frame(5, key.Layer, key.Row, key.Column);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4), code);
        return frame;
    }
}
