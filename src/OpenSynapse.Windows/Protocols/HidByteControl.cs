using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

// An indexed byte control with flags, an echoed selector and a two's-complement request checksum.
internal sealed class HidByteControl
{
    private readonly HidReportRequest _template;
    private readonly HidReportChecksum _sum;
    private readonly int _sumOffset, _flagOffset, _valueOffset;
    private readonly byte _writeFlag;
    internal int CommandOffset { get; }
    internal byte ReportId { get; }
    internal byte ReadFlag { get; }
    internal HidOutputPlan Plan { get; }

    internal HidByteControl(PackJson data, int length)
    {
        data.Object("transport", "command", "flagOffset", "readFlag", "writeFlag", "valueOffset", "negativeSum");
        _template = HidReportRequest.Parse(data["command"], length, null, "u8");
        ReportId = _template.Encode()[0];
        var checksum = data["negativeSum"].Object("start", "offset");
        _sumOffset = checksum["offset"].Integer(4, length - 1);
        _sum = new(false, checksum["start"].Integer(0, _sumOffset - 1), _sumOffset);
        CommandOffset = data["command"]["input"]["offset"].Integer(1, _sumOffset - 1);
        _flagOffset = data["flagOffset"].Integer(1, _sumOffset - 1);
        _valueOffset = data["valueOffset"].Integer(1, _sumOffset - 1);
        ReadFlag = data["readFlag"].Byte();
        _writeFlag = data["writeFlag"].Byte();
        Plan = new(data["transport"], length);
        if (_template.Length != length || ReadFlag == _writeFlag ||
            new[] { _flagOffset, CommandOffset, _valueOffset }.Distinct().Count() != 3 ||
            !Plan.Echoes(CommandOffset) || Plan.InputLength != length || !Plan.Timeout.HasValue)
            throw data.Error("invalid-byte-control-layout");
    }

    internal byte[] Create(byte command, byte value, bool read)
    {
        var report = _template.Encode(value: command);
        report[_flagOffset] = read ? ReadFlag : _writeFlag;
        report[_valueOffset] = value;
        report[_sumOffset] = unchecked((byte)-_sum.Calculate(report));
        return report;
    }

    internal byte ParseValue(ReadOnlySpan<byte> response, byte command)
    {
        if (response.Length < Plan.InputLength || response[0] != Plan.InputId(ReportId) || response[CommandOffset] != command)
            throw new InvalidDataException("HID byte-control response does not match the requested report and selector.");
        return response[_valueOffset];
    }
}
