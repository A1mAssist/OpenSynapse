namespace OpenSynapse.Windows.Protocols;

// Compatibility entry point for the original PID 0032 integration.
public static class RazerOuroborosMappingProtocol
{
    public const ushort ProductId = 0x0032;
    public const byte PreservedNativeFunction = RazerLegacyMouseMappingProtocol.PreservedNativeFunction;
    internal static int RecordLength => RazerLegacyMouseMappingProtocol.RecordLength;
    internal static uint Notify => RazerLegacyMouseMappingProtocol.Notify;
    private static RazerLegacyMouseMappingProtocol Protocol => RazerLegacyMouseMappingProtocol.ForProduct(ProductId);
    public static IReadOnlyList<byte> ButtonIds => Protocol.ButtonIds;
    internal static RazerLegacyMappingTableProtocol Table => Protocol.Table;
    public static void ValidateInput(byte button, byte mode) => Protocol.ValidateInput(button, mode);
    public static RazerHidButtonAssignment DefaultAssignment(byte button, byte mode = 0) => Protocol.DefaultAssignment(button, mode);
    public static bool IsSupportedAction(byte function, IReadOnlyList<byte> data) => Protocol.IsSupportedAction(function, data);
    internal static void ValidateAssignment(RazerHidButtonAssignment assignment) => Protocol.ValidateAssignment(assignment);
    public static RazerHidButtonAssignment? DecodeNative(IReadOnlyList<byte> data) => Protocol.DecodeNative(data);
    internal static byte[] Source(byte button, uint? mappingType = null, uint modifier = 0) => Protocol.Source(button, mappingType, modifier);
    internal static byte[] Armed(byte button) => Protocol.Armed(button);
    internal static bool UsesNativeDpi(RazerHidButtonAssignment assignment) => Protocol.UsesNativeDpi(assignment);
    internal static byte[] ManagedRecord(RazerHidButtonAssignment assignment) => Protocol.ManagedRecord(assignment);
    internal static bool IsManagedRecord(byte[] record, byte button) => Protocol.IsManagedRecord(record, button);
    internal static bool TryGetButton(ReadOnlySpan<byte> record, out byte button) => Protocol.TryGetButton(record, out button);
    internal static IReadOnlyList<BladeMappingInputEvent> ParseInput(ReadOnlyMemory<byte> memory) => Protocol.ParseInput(memory);
    internal static byte[] GetMappingsRequest() => Protocol.GetMappingsRequest();
    internal static IReadOnlyList<byte[]> ParseMappings(ReadOnlySpan<byte> reply) => Protocol.ParseMappings(reply);
    internal static byte[] SetMappingsRequest(IReadOnlyList<byte[]> records) => Protocol.SetMappingsRequest(records);
    internal static byte[] Find(IReadOnlyList<byte[]> records, byte button) => Protocol.Find(records, button);
    internal static string EncodeSnapshot(IReadOnlyList<byte[]> records) => Protocol.EncodeSnapshot(records);
    internal static IReadOnlyList<byte[]> DecodeSnapshot(string snapshot) => Protocol.DecodeSnapshot(snapshot);
    internal static string EncodeOwnedMappings(IReadOnlyList<byte[]> records) => Protocol.EncodeOwnedMappings(records);
    internal static IReadOnlyList<byte[]> DecodeOwnedMappings(string snapshot) => Protocol.DecodeOwnedMappings(snapshot);
    internal static void CheckStatus(ReadOnlySpan<byte> reply) => Protocol.CheckStatus(reply);
}
