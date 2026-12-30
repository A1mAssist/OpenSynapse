using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public static partial class RazerGipHeadsetProtocol
{
    private sealed class FrameLayout
    {
        private readonly byte[] _header;
        private readonly int _payload, _command, _length, _width, _capacity, _echoWidth, _status;
        private readonly byte[] _success, _retry;
        private readonly bool _retryOther;
        private readonly (int Offset, byte Value)[] _matches;
        private readonly (int Offset, HidReportChecksum Rule)? _checksum;
        private readonly (ushort Mask, int Size, bool Required, byte Busy)? _ack;

        internal FrameLayout(PackJson json)
        {
            json.Object("header", "payload", "command", "length", "width", "checksum", "echoWidth", "matches",
                "status", "success", "retry", "retryOther", "ack");
            _payload = json["payload"].Integer(3, FrameLength - 1);
            _command = json["command"].Integer(0, _payload - 2);
            _width = json["width"].Integer(1, 2);
            _length = json["length"].Integer(0, _payload - _width);
            _header = Bytes(json["header"], Math.Min(_command, _length));
            if (_command < _length + _width && _length < _command + 2) throw json.Error("overlapping fields");
            _echoWidth = json["echoWidth"].Integer(1, 2);
            _matches = json["matches"].Array(0, _payload).Select(pair =>
            {
                var values = pair.Array(2, 2);
                return (values[0].Integer(0, _payload - 1), values[1].Byte());
            }).ToArray();
            _capacity = FrameLength - _payload;
            if (json.Has("checksum"))
            {
                var checksum = json["checksum"].Object("offset", "start");
                var offset = checksum["offset"].Integer(_payload + 1, FrameLength - 1);
                _capacity = offset - _payload;
                _checksum = (offset, new(true, checksum["start"].Integer(0, offset - 1), offset));
            }
            _status = json.Has("status") ? json["status"].Integer(0, _payload - 1) : -1;
            _success = _status >= 0 ? Bytes(json["success"], 16) : [];
            _retry = json.Has("retry") ? Bytes(json["retry"], 16) : [];
            _retryOther = json.Has("retryOther") && json["retryOther"].Boolean();
            if (json.Has("ack"))
            {
                var ack = json["ack"].Object("mask", "size", "required", "busy");
                _ack = (ack["mask"].HexId(), ack["size"].Integer(1, _capacity), ack["required"].Boolean(), ack["busy"].Byte());
            }
        }

        internal byte[] Encode(ushort command, ReadOnlySpan<byte> payload)
        {
            if (payload.Length > _capacity)
                throw new ArgumentException($"GIP payload is {payload.Length} bytes; frame allows {_capacity}.", nameof(payload));
            var frame = new byte[FrameLength];
            _header.CopyTo(frame, 0);
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(_command), command);
            if (_width == 1) frame[_length] = (byte)payload.Length;
            else BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(_length), (ushort)payload.Length);
            payload.CopyTo(frame.AsSpan(_payload));
            if (_checksum is { } checksum) frame[checksum.Offset] = checksum.Rule.Calculate(frame);
            return frame;
        }

        internal bool TryRead(ReadOnlySpan<byte> frame, ushort command, out ReadOnlySpan<byte> payload, out bool retry)
        {
            payload = default;
            retry = false;
            if (_echoWidth == 1 ? frame[_command] != (byte)(command >> 8) :
                BinaryPrimitives.ReadUInt16BigEndian(frame[_command..]) != command) return false;
            foreach (var (offset, value) in _matches)
                if (frame[offset] != value) return false;
            if (_status >= 0 && !_success.Contains(frame[_status]))
            {
                retry = _retryOther || _retry.Contains(frame[_status]);
                return false;
            }
            var size = _width == 1 ? frame[_length] : BinaryPrimitives.ReadUInt16BigEndian(frame[_length..]);
            if (_ack is { } ack && (command & ack.Mask) != 0)
            {
                if (size != ack.Size && ack.Required) return false;
                if (size == ack.Size && frame[_payload] != 0)
                {
                    retry = frame[_payload] == ack.Busy;
                    return false;
                }
            }
            payload = frame.Slice(_payload, Math.Min(size, _capacity));
            return true;
        }
    }

    private static byte[] Bytes(PackJson json, int maximum) => json.Array(0, maximum).Select(x => x.Byte()).ToArray();
}
