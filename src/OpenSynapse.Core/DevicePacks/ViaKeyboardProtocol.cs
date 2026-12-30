using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// Raw HID payloads exclude the Windows report-ID prefix. Only cell coordinates come from a pack.
internal sealed class ViaKeyboardProtocol((byte Layer, byte Row, byte Column)[] cells) : IOfflineKeyboardProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("via-keyboard").Object("type", "versions", "limits",
        "version", "layerCount", "readKey", "writeKey");
    private static readonly PackJson Limits = Data["limits"].Object("cells", "layers", "rows", "columns");
    private static readonly int MaxCells = Limits["cells"].Integer(1, 16);
    private static readonly int Layers = Limits["layers"].Integer(1, byte.MaxValue);
    private static readonly int Rows = Limits["rows"].Integer(1, byte.MaxValue);
    private static readonly int Columns = Limits["columns"].Integer(1, byte.MaxValue);
    private static readonly int[] Versions = Data["versions"].Array(1, 16).Select(x => x.Integer(1, ushort.MaxValue)).ToArray();
    private static readonly Query Version = new(Data["version"]);
    private static readonly Query LayerCount = new(Data["layerCount"]);
    private static readonly Query ReadKey = new(Data["readKey"], 3);
    private static readonly HidReportRequest WriteKey = HidReportRequest.Parse(Data["writeKey"], 65, 3, "u16be");

    internal static ViaKeyboardProtocol Parse(PackJson spec, PackJson caps)
    {
        spec.Object("id", "major", "cells");
        caps.Object(CapabilityIds.ObmAssignmentGet, CapabilityIds.ObmAssignmentSet);
        caps[CapabilityIds.ObmAssignmentGet].Object("type")["type"].Require(Data["type"].Text());
        caps[CapabilityIds.ObmAssignmentSet].Object("verify")["verify"].Require("offline");
        var cells = spec["cells"].Array(1, MaxCells).Select(cell =>
        {
            var xyz = cell.Array(3, 3);
            return ((byte)xyz[0].Integer(0, Layers - 1), (byte)xyz[1].Integer(0, Rows - 1), (byte)xyz[2].Integer(0, Columns - 1));
        }).ToArray();
        if (cells.Distinct().Count() != cells.Length) throw spec.Error("duplicate-cell");
        return new(cells);
    }

    private sealed class Query
    {
        private readonly HidReportRequest _request;
        private readonly (int, int)[] _echo;
        private readonly int _offset;
        private readonly bool _wide;

        internal Query(PackJson layout, int? addressLength = null)
        {
            layout.Object("request", "echo", "offset", "type");
            _request = HidReportRequest.Parse(layout["request"], 65, addressLength, null);
            _wide = layout["type"].Text() switch
            {
                "u8" => false, "u16be" => true, _ => throw layout["type"].Error("unsupported-value"),
            };
            _offset = layout["offset"].Integer(1, _request.Length - (_wide ? sizeof(ushort) : 1));
            _echo = layout["echo"].Array(1, _offset).Select(x => x.Integer(0, _offset - 1)).Select(x => (x, x)).ToArray();
            if (!_echo.Contains((0, 0)) || _echo.Distinct().Count() != _echo.Length) throw layout["echo"].Error("invalid-echo-offsets");
        }

        internal ushort Read(Func<byte[], byte[]> reply, ReadOnlySpan<byte> address = default)
        {
            var request = _request.Encode(address);
            var response = reply([.. request]);
            if (response.Length != request.Length || HidReportExchange.MismatchedEcho(response, request, _echo) is not null)
                throw new InvalidDataException("via.echo");
            return _wide ? BinaryPrimitives.ReadUInt16BigEndian(response.AsSpan(_offset)) : response[_offset];
        }
    }

    public PackKeyboardState Replay(Func<byte[], byte[]> reply)
    {
        var version = Version.Read(reply);
        if (!Versions.Contains(version)) throw new InvalidDataException("via.version");
        var layers = LayerCount.Read(reply);
        if (layers == 0 || layers > Layers || cells.Any(cell => cell.Layer >= layers)) throw new InvalidDataException("via.layer");
        var keys = cells.Select(cell => new PackKeyReading(cell.Layer, cell.Row, cell.Column,
            ReadKey.Read(reply, [cell.Layer, cell.Row, cell.Column]))).ToArray();
        return new(ViaVersion: version, Layers: layers, Keys: keys);
    }

    public byte[] Encode(PackJson action, Func<byte[], byte[]> reply)
    {
        action.Object("cell", "code");
        var index = action["cell"].Integer(0, cells.Length - 1);
        var code = (ushort)action["code"].Integer(0, ushort.MaxValue);
        var key = Replay(reply).Keys![index];
        return WriteKey.Encode([key.Layer, key.Row, key.Column], code);
    }
}
