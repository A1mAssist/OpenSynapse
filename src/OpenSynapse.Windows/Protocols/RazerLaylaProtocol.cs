using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public enum RazerLaylaInput
{
    Click = 0, DoubleClick = 1, TripleClick = 2, Hold = 3,
    SourceClick = 4, SourceDoubleClick = 5, Clockwise = 6, Anticlockwise = 7,
}

/// <summary>0566/rzDevice30Layla and rzHardwareEventsProtocolLaylaParser.</summary>
public static class RazerLaylaProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-layla").Object("vendor", "product", "gatt",
        "lengthType", "retryLittleEndianAbove", "timeoutMs", "restoreTimeoutMs", "mode", "input");
    private static readonly PackJson Gatt = Data["gatt"].Object("service", "write", "notify");
    private static readonly PackJson Input = Data["input"].Object("reportId", "minimumLength", "priority");
    private static readonly PackJson Mode = Data["mode"].Object("id", "enter", "restore");
    private static readonly byte ModeId = Mode["id"].Byte(), Enter = Mode["enter"].Byte(), Restore = Mode["restore"].Byte();
    private static readonly PackJson Frame = TrustedHidData.Load("razer-ble30")["frame"];
    private static readonly int Header = RazerBleProtocol30.RequestHeaderLength,
        Size = Frame["lengthOffset"].Integer(0, Header - 3), Class = Frame["classOffset"].Integer(0, Header - 1),
        Command = Frame["commandOffset"].Integer(0, Header - 1), Status = Frame["statusOffset"].Integer(0, Header - 1),
        RetryLittleEndianAbove = Data["retryLittleEndianAbove"].Integer(1, 0xFFFFFF);

    internal static readonly ushort VendorId = Data["vendor"].HexId();
    public static readonly ushort ProductId = Data["product"].HexId();
    public static readonly Guid ServiceUuid = Guid.ParseExact(Gatt["service"].Text(), "D");
    public static readonly Guid WriteUuid = Guid.ParseExact(Gatt["write"].Text(), "D");
    public static readonly Guid NotifyUuid = Guid.ParseExact(Gatt["notify"].Text(), "D");
    internal static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(Data["timeoutMs"].Integer(1, 10000));
    internal static readonly TimeSpan RestoreTimeout = TimeSpan.FromMilliseconds(Data["restoreTimeoutMs"].Integer(1, 10000));
    internal static readonly byte InputReport = Input["reportId"].Byte();
    internal static readonly int InputLength = Input["minimumLength"].Integer(2, 255);
    private static readonly HidByteLookup[] Inputs;

    static RazerLaylaProtocol()
    {
        Data["lengthType"].Require("u24be");
        var occupied = new HashSet<int> { 0 };
        Inputs = Input["priority"].Array(1, InputLength - 1)
            .Select(field => HidByteLookup.Parse(field, InputLength, 0, (int)RazerLaylaInput.Anticlockwise, occupied)).ToArray();
    }

    public static byte[] CreateFrame(byte transaction, byte commandClass, byte command, ReadOnlySpan<byte> payload = default) =>
        CreateFrame(transaction, commandClass, command, 0, payload);

    public static byte[] CreateFrame(
        byte transaction,
        byte commandClass,
        byte command,
        byte param6,
        ReadOnlySpan<byte> payload = default) =>
        WithLaylaLength(RazerBleProtocol30.CreateFrame(transaction, commandClass, command, param6, 0, payload));

    internal static byte[] CreateMode(byte transaction, bool restore) =>
        WithLaylaLength(RazerBleProtocol30.CreateSetDeviceMode(transaction, ModeId, restore ? Restore : Enter));

    private static byte[] WithLaylaLength(byte[] frame)
    {
        frame.AsSpan(Size, 3).Reverse();
        return frame;
    }

    public static RazerBleResponse ParseResponse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < Header) throw new InvalidOperationException("Layla reply has no complete header.");
        var length = (bytes[Size] << 16) | (bytes[Size + 1] << 8) | bytes[Size + 2];
        // The local Electron strategy accepts this firmware length anomaly.
        if (length > RetryLittleEndianAbove) length = RazerBleProtocol30.PayloadLength(bytes);
        if (bytes.Length != Header + length) throw new InvalidOperationException("Layla reply length mismatch.");
        return new(RazerBleProtocol30.Transaction(bytes), bytes[Class], bytes[Command], bytes[Status], bytes[Header..].ToArray(), Header);
    }

    public static RazerLaylaInput? ParseInput(ReadOnlySpan<byte> report)
    {
        if (report.Length < InputLength || report[0] != InputReport) return null;
        // A nonzero unknown code still suppresses lower-priority inputs.
        foreach (var input in Inputs)
            if (input.Code(report) != 0) return (RazerLaylaInput?)input.Read(report);
        return null;
    }
}
