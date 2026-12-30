namespace OpenSynapse.Windows.Protocols;

public static partial class RazerBleProtocol30
{
    public static byte[] CreateGetKeyList(byte transactionId, byte profileId) =>
        CreateCommand(transactionId, nameof(CreateGetKeyList), param6: profileId);

    public static IReadOnlyList<byte> ReadKeyList(RazerBleResponse response)
    {
        RequireKeyMappingReply(response, nameof(CreateGetKeyList));
        var keys = response.Payload;
        if (keys.Any(key => key == 0) || keys.Distinct().Count() != keys.Count)
            throw new InvalidOperationException("The BLE keyboard returned an invalid key list.");
        return keys.ToArray();
    }

    public static byte[] CreateGetKeyAssignment(byte transactionId, byte profileId, byte keyId, byte mode)
    {
        ValidateKeyMapping(keyId, mode);
        return CreateCommand(transactionId, nameof(CreateGetKeyAssignment), param6: profileId, param7: keyId);
    }

    public static RazerBleButtonAssignment ReadKeyAssignment(RazerBleResponse response, byte keyId, byte mode)
    {
        ValidateKeyMapping(keyId, mode);
        RequireKeyMappingReply(response, nameof(CreateGetKeyAssignment));
        // V1 replies carry [mode, function, data...]; the key/profile are only in the request.
        var data = response.Payload;
        var layout = Wire.KeyRead;
        if (data.Count < layout.Length || data.Count > layout.Length + Wire.MaxKeyData || data[layout["mode"]] != mode)
            throw new InvalidOperationException("The BLE key mapping is truncated or belongs to another mode.");
        return new(keyId, mode, data[layout["function"]], data.Skip(layout.Length).ToArray());
    }

    public static byte[] CreateSetKeyAssignment(byte transactionId, byte profileId, byte keyId,
        byte mode, byte functionId, ReadOnlySpan<byte> data)
    {
        ValidateKeyMapping(keyId, mode);
        if (data.Length > Wire.MaxKeyData) throw new ArgumentOutOfRangeException(nameof(data));
        var layout = Wire.KeyWrite;
        var payload = new byte[layout.Length + data.Length];
        payload[layout["function"]] = functionId;
        data.CopyTo(payload.AsSpan(layout.Length));
        return CreateCommand(transactionId, nameof(CreateSetKeyAssignment), param6: profileId, param7: keyId, payload: payload);
    }

    private static void ValidateKeyMapping(byte keyId, byte mode)
    {
        if (keyId == 0) throw new ArgumentOutOfRangeException(nameof(keyId));
        if (mode != Wire.NormalKeyboardMode) throw new NotSupportedException("This BLE keyboard mapping protocol supports only the normal layer.");
    }

    internal static void RequireSetKeyAssignmentReply(RazerBleResponse response) =>
        RequireKeyMappingReply(response, nameof(CreateSetKeyAssignment));

    private static void RequireKeyMappingReply(RazerBleResponse response, string command)
    {
        if (!response.IsSuccess || !IsCommand(response, command))
            throw new InvalidOperationException("The BLE reply does not match the keyboard mapping command.");
    }
}
