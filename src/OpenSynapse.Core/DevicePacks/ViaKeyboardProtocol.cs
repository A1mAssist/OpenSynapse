using System.Buffers.Binary;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

// Raw HID payloads exclude the Windows report-ID prefix. Only cell coordinates come from a pack.
internal static class ViaKeyboardProtocol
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

    internal static DeclarativeHidProtocol Parse(PackJson spec, PackJson caps)
    {
        spec.Object("id", "major", "cells");
        caps.Object(CapabilityIds.ObmAssignmentGet, CapabilityIds.ObmAssignmentSet);
        caps[CapabilityIds.ObmAssignmentGet].Object("type")["type"].Require(Data["type"].Text());
        caps[CapabilityIds.ObmAssignmentSet].Object("verify")["verify"].Require("offline");
        var cells = spec["cells"].Array(1, MaxCells).Select(cell =>
        {
            var xyz = cell.Array(3, 3);
            return (Layer: (byte)xyz[0].Integer(0, Layers - 1), Row: (byte)xyz[1].Integer(0, Rows - 1),
                Column: (byte)xyz[2].Integer(0, Columns - 1));
        }).ToArray();
        if (cells.Distinct().Count() != cells.Length) throw spec.Error("duplicate-cell");

        var version = Version.Bind((state, value) =>
        {
            if (!Versions.Contains(value)) throw new InvalidDataException("via.version");
            state.Keyboard = new(ViaVersion: value);
        });
        var layers = LayerCount.Bind((state, value) =>
        {
            if (value == 0 || value > Layers || cells.Any(cell => cell.Layer >= value)) throw new InvalidDataException("via.layer");
            state.Keyboard = state.Keyboard with { Layers = value, Keys = new PackKeyReading[cells.Length] };
        });
        var keys = cells.Select((cell, i) => ReadKey.Bind((state, code) =>
            state.Keyboard.Keys![i] = new(cell.Layer, cell.Row, cell.Column, code), [cell.Layer, cell.Row, cell.Column]));
        var read = HidReportSequence.Join([version, layers, .. keys]);
        return new(read)
        {
            KeyboardWrite = action =>
            {
                action.Object("cell", "code");
                var cell = cells[action["cell"].Integer(0, cells.Length - 1)];
                var code = (ushort)action["code"].Integer(0, ushort.MaxValue);
                var packet = WriteKey.Encode([cell.Layer, cell.Row, cell.Column], code);
                return new(read, [new(packet, null, null, false)], null);
            },
        };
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

        internal HidReportSequence Bind(Action<HidReportState, ushort> decode, ReadOnlySpan<byte> address = default)
        {
            var request = _request.Encode(address);
            var report = new HidReportExchange(new(request, null, null, false), request.Length,
                new Dictionary<int, byte> { [0] = request[0] }, null, null, _echo, headerError: "via.echo");
            return HidReportSequence.Single(report, (state, data) => decode(state,
                _wide ? BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(_offset)) : data[_offset]));
        }
    }
}
