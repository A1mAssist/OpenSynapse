namespace OpenSynapse.Core.DevicePacks;

internal readonly record struct HidReportChecksum(bool Xor, int Start, int? End = null)
{
    internal byte Calculate(ReadOnlySpan<byte> report)
    {
        var value = 0;
        foreach (var item in report[Start..(End ?? report.Length)])
            value = Xor ? value ^ item : value + item;
        return (byte)(value & 255);
    }

    internal static HidReportChecksum ParseXor(PackJson json, int end)
    {
        json.Object("start");
        return new(true, json["start"].Integer(0, end - 1), end);
    }
}
