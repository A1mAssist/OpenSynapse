using System.Buffers.Binary;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

public readonly record struct RazerWirelessDeviceConnectionStatus(byte Status, ushort ProductId);

public readonly record struct RazerWirelessConnectionState(byte ConnectionType, byte Status);

/// <summary>Protocol 25 pairing and receiver state. The transport may rotate the transaction ID.</summary>
public static class RazerPairingProtocol
{
    private static readonly PackJson Spec = TrustedHidData.Load("razer-pairing").Object(
        "pairingTransaction", "scanStart", "scanCancel", "pairMode", "connected", "pair", "scan", "unpair",
        "links", "activeGet", "activeSet", "modeProduct", "linkList", "active", "receivers");
    private static readonly PackJson Receivers = Spec["receivers"].Object("dock", "dockTransaction", "rateBridge", "firmwareProbes");
    internal static readonly ushort Dock = Receivers["dock"].HexId(), RateBridge = Receivers["rateBridge"].HexId();
    internal static readonly byte DockTransaction = Receivers["dockTransaction"].Byte();
    internal static readonly IReadOnlyDictionary<ushort, ushort> FirmwareProbes = Receivers["firmwareProbes"].Array(0, 64)
        .ToDictionary(row => row.Object("pid", "sibling")["pid"].HexId(), row => row["sibling"].HexId());
    private static readonly HidFeatureCommand Pair = HidFeatureCommand.Parse(Spec["pair"]);
    private static readonly HidFeatureCommand Scan = HidFeatureCommand.Parse(Spec["scan"]);
    private static readonly HidFeatureCommand Unpair = HidFeatureCommand.Parse(Spec["unpair"]);
    private static readonly HidFeatureCommand Links = HidFeatureCommand.Parse(Spec["links"]);
    private static readonly HidFeatureCommand ActiveGet = HidFeatureCommand.Parse(Spec["activeGet"]);
    private static readonly HidFeatureCommand ActiveSet = HidFeatureCommand.Parse(Spec["activeSet"]);
    private static readonly PackJson PairFields = Spec["modeProduct"].Object("mode", "productBE");
    private static readonly int Mode = PairFields["mode"].Integer(0, Math.Min(Pair.Size, Scan.Size) - 1);
    private static readonly int Product = PairFields["productBE"].Integer(Mode + 1, Pair.Size - 2);
    private static readonly PackJson List = Spec["linkList"].Object("count", "first", "stride", "status", "productBE");
    private static readonly int First = List["first"].Integer(1, Links.Size - 3);
    private static readonly int Count = List["count"].Integer(0, First - 1);
    private static readonly int Stride = List["stride"].Integer(3, Links.Size - First);
    private static readonly int Status = List["status"].Integer(0, Stride - 1);
    private static readonly int LinkProduct = List["productBE"].Integer(Status + 1, Stride - 2);
    private static readonly PackJson Active = Spec["active"].Object("type", "state");
    private static readonly int Type = Active["type"].Integer(0, Math.Min(ActiveGet.Size, ActiveSet.Size) - 2);
    private static readonly int State = Active["state"].Integer(Type + 1, Math.Min(ActiveGet.Size, ActiveSet.Size) - 1);
    internal static byte PairingTransactionId { get; } = Spec["pairingTransaction"].Byte();
    public static byte ScanStart { get; } = Spec["scanStart"].Byte();
    public static byte ScanCancel { get; } = Spec["scanCancel"].Byte();
    public static byte WirelessLinkConnected { get; } = Spec["connected"].Byte();
    private static readonly byte DefaultMode = Spec["pairMode"].Byte();
    // Shared as the default parameter of the gamepad pairing API.
    public const byte PairModeDefault = 0x01;

    public static byte[] CreateSetDevicePairingModeRequest(byte transactionId, byte mode, ushort productId)
    {
        var payload = new byte[Pair.Size];
        payload[Mode] = mode == PairModeDefault ? DefaultMode : mode;
        BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(Product), productId);
        return Request(transactionId, Pair, payload);
    }

    public static byte[] CreateSetDeviceScanRequest(byte transactionId, byte mode)
    {
        var payload = new byte[Scan.Size];
        payload[Mode] = mode;
        return Request(transactionId, Scan, payload);
    }

    public static byte[] CreateSetDeviceUnpairRequest(byte transactionId, ushort productId)
    {
        Span<byte> payload = stackalloc byte[sizeof(ushort)];
        BinaryPrimitives.WriteUInt16BigEndian(payload, productId);
        return Request(transactionId, Unpair, payload);
    }

    public static byte[] CreateGetMultipleDeviceWirelessConnectionStatusV2Request(byte transactionId) =>
        Request(transactionId, Links);

    internal static bool IsWirelessStatusRequest(ReadOnlySpan<byte> report) =>
        report[RazerFeatureReport.CommandClassOffset] == Links.Class && report[RazerFeatureReport.CommandIdOffset] == Links.Id;

    public static byte[] CreateGetActiveWirelessConnectionStateRequest(byte transactionId) =>
        Request(transactionId, ActiveGet);

    public static byte[] CreateSetActiveWirelessConnectionStateRequest(byte transactionId, byte connectionType, byte state)
    {
        var payload = new byte[ActiveSet.Size];
        payload[Type] = connectionType;
        payload[State] = state;
        return Request(transactionId, ActiveSet, payload);
    }

    public static byte ParsePairingMode(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request) =>
        Payload(response, request, Mode + 1)[Mode];

    public static IReadOnlyList<RazerWirelessDeviceConnectionStatus> ParseMultipleDeviceWirelessConnectionStatusV2(
        ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, First);
        var count = arguments[Count];
        if (First + count * Stride > arguments.Length)
            throw new InvalidOperationException("Razer multiple-device wireless status is truncated.");

        var statuses = new RazerWirelessDeviceConnectionStatus[count];
        for (var index = 0; index < count; index++)
        {
            var entry = arguments[(First + index * Stride)..];
            statuses[index] = new(entry[Status], BinaryPrimitives.ReadUInt16BigEndian(entry[LinkProduct..]));
        }
        return statuses;
    }

    public static RazerWirelessConnectionState ParseActiveWirelessConnectionState(
        ReadOnlySpan<byte> response, ReadOnlySpan<byte> request)
    {
        var arguments = Payload(response, request, State + 1);
        return new(arguments[Type], arguments[State]);
    }

    private static byte[] Request(byte transactionId, HidFeatureCommand command, ReadOnlySpan<byte> payload = default) =>
        RazerFeatureReport.CreateRequest(transactionId, command.Size, command.Class, command.Id, payload);

    private static ReadOnlySpan<byte> Payload(ReadOnlySpan<byte> response, ReadOnlySpan<byte> request, int minimum)
    {
        if (!RazerFeatureReport.MatchesCommand(request, response) ||
            !RazerFeatureReport.IsAcceptedStatus(response[1]) ||
            response[RazerFeatureReport.DataSizeOffset] < minimum ||
            response[RazerFeatureReport.DataSizeOffset] > RazerFeatureReport.Length - RazerFeatureReport.ArgumentsOffset - 2)
            throw new InvalidOperationException("Razer wireless command returned an invalid or unsuccessful feature report.");

        return response.Slice(RazerFeatureReport.ArgumentsOffset, response[RazerFeatureReport.DataSizeOffset]);
    }
}
