using System.Buffers.Binary;

namespace OpenSynapse.Windows.Protocols;

/// <summary>One parsed protocol 30 reply. Status 2 is the middleware's "Command Successful".</summary>
public sealed record RazerBleResponse(
    byte TransactionId,
    byte CommandClass,
    byte CommandId,
    byte Status,
    IReadOnlyList<byte> Payload,
    int HeaderLength)
{
    public bool IsSuccess => Status == RazerBleProtocol30.StatusSuccessful;

    /// <summary>Not Supported / Not Supported in current device mode: the caller should hide the feature.</summary>
    public bool IsUnsupported => RazerBleProtocol30.IsUnsupportedStatus(Status);
}

public sealed record RazerBleFirmware(byte Major, byte Minor, byte Internal, byte Reserved)
{
    public string ToVersionString() => $"{Major}.{Minor}.{Internal}";
}

public enum RazerBleLightingEffect : byte
{
    Off = 0,
    Static = 1,
    Breathing = 2,
    Spectrum = 3,
    Wave = 4,
    Reactive = 5,
    Wheel = 12,
}

public sealed record RazerBleLightingState(
    byte RegionId,
    int BrightnessPercent,
    byte EffectId,
    byte Direction,
    byte Rate,
    IReadOnlyList<byte> Colors);

public sealed record RazerBleButtonAssignment(
    byte ButtonId,
    byte Mode,
    byte FunctionId,
    IReadOnlyList<byte> Data);

/// <summary>UI/profile stage: Index is one-based, including values parsed from GET.</summary>
public sealed record RazerBleDpiStage(byte Index, int X, int Y, int Z);

public sealed record RazerBleDpiStages(byte ActiveStage, IReadOnlyList<RazerBleDpiStage> Stages);

public sealed record RazerBleScrollState(
    byte? Mode,
    bool? SmartReel,
    byte? SmartReelThreshold,
    bool? Acceleration,
    IReadOnlyList<string> Errors);

public readonly record struct RazerBleTimeToDimState(bool Enabled, int Seconds, byte Percentage);
public sealed record RazerBlePowerState(
    int? LowBatteryPercent,
    bool? AutoSleep,
    int? SleepMinutes,
    RazerBleTimeToDimState? TimeToDim,
    IReadOnlyList<string> Errors);

public sealed record RazerBleProfileState(IReadOnlyList<byte> Ids, byte? ActiveId);

/// <summary>
/// Razer protocol 30 over BLE, reconstructed from the middleware class <c>rzDevice30</c>.
/// Requests carry an 8-byte header and no CRC; replies carry a 20-byte header with the
/// status byte at offset 7, falling back to an 8-byte header when the declared length disagrees.
/// </summary>
public static partial class RazerBleProtocol30
{
    public static readonly Guid ServiceUuid = Wire.Uuid("service");
    public static readonly Guid WriteCharacteristicUuid = Wire.Uuid("write");
    public static readonly Guid NotifyCharacteristicUuid = Wire.Uuid("notify");

    public static readonly int RequestHeaderLength = Wire.RequestHeader;
    public static readonly int ResponseHeaderLength = Wire.ResponseHeader;
    /// <summary>Razer sends protocol 30 payloads in 20-byte BLE writes.</summary>
    public static readonly int PayloadChunkLength = Wire.Frame["payloadChunkLength"].Integer(1, 255);
    public static readonly byte MaximumTransactionId = Wire.Frame["maxTransaction"].Byte();
    public static readonly byte StatusSuccessful = Wire.Status["success"].Byte();
    public static readonly byte StatusBusy = Wire.Status["busy"].Byte();
    public static readonly byte StatusFailure = Wire.Status["failure"].Byte();

    // The middleware sends the payload length in 24 bits; >=255 needs an explicit packet size.
    public static readonly int MaximumPayloadLength = Wire.Frame["maxPayload"].Integer(1, 0xFFFFFF);
    private static readonly int FallbackPollingRate = Wire.Polling["fallback"].Integer(1, 8000);

    /// <summary>Polling codes seen in <c>DO.RATE_*</c>; unknown codes fall back to 100 Hz.</summary>
    public static readonly IReadOnlyList<(byte Code, int Hertz)> PollingRates = Array.AsReadOnly(
        Wire.Polling["rates"].Array(1, 255).Select(item =>
        {
            var pair = item.Array(2, 2);
            return (pair[0].Byte(), pair[1].Integer(1, 8000));
        }).ToArray());

    public static byte[] CreateFrame(
        byte transactionId,
        byte commandClass,
        byte commandId,
        byte param6 = 0,
        byte param7 = 0,
        ReadOnlySpan<byte> payload = default)
    {
        if (transactionId > MaximumTransactionId)
        {
            throw new ArgumentOutOfRangeException(nameof(transactionId), $"Protocol 30 transaction ids are 0..{MaximumTransactionId}.");
        }
        if (payload.Length > MaximumPayloadLength)
        {
            throw new ArgumentOutOfRangeException(nameof(payload), $"Protocol 30 payloads above {MaximumPayloadLength} bytes need an explicit packet size.");
        }

        var frame = new byte[RequestHeaderLength + payload.Length];
        frame[Wire.Transaction] = transactionId;
        frame[Wire.Size] = (byte)payload.Length;
        frame[Wire.Size + 1] = (byte)(payload.Length >> 8);
        frame[Wire.Size + 2] = (byte)(payload.Length >> 16);
        frame[Wire.Class] = commandClass;
        frame[Wire.Command] = commandId;
        frame[Wire.Param6] = param6;
        frame[Wire.Param7] = param7;
        payload.CopyTo(frame.AsSpan(RequestHeaderLength));
        return frame;
    }

    internal static bool HasReservedCommand(ReadOnlySpan<byte> response) =>
        response[Wire.Class] == Wire.ReservedCommand[0] && response[Wire.Command] == Wire.ReservedCommand[1] &&
        response[Wire.Param6] == Wire.ReservedCommand[2];

    internal static bool IsUnsupportedStatus(byte status) => Wire.UnsupportedStatuses.Contains(status);

    internal static byte Transaction(ReadOnlySpan<byte> frame) => frame[Wire.Transaction];

    internal static RazerBleResponse WithRequestCommand(RazerBleResponse response, ReadOnlySpan<byte> request) =>
        response with { CommandClass = request[Wire.Class], CommandId = request[Wire.Command] };

    internal static int PayloadLength(ReadOnlySpan<byte> response) =>
        response[Wire.Size] | (response[Wire.Size + 1] << 8) | (response[Wire.Size + 2] << 16);

    public static RazerBleResponse ParseResponse(ReadOnlySpan<byte> response)
    {
        if (response.Length < RequestHeaderLength)
        {
            throw new InvalidOperationException(
                $"Protocol 30 reply is {response.Length} bytes, shorter than the {RequestHeaderLength}-byte header.");
        }

        var declared = PayloadLength(response);
        var headerLength = -1;
        if (response.Length >= ResponseHeaderLength &&
            declared == response.Length - ResponseHeaderLength)
        {
            headerLength = ResponseHeaderLength;
        }
        else if (declared == response.Length - RequestHeaderLength)
        {
            headerLength = RequestHeaderLength;
        }
        else if (Wire.AllowZeroLengthStandardReply && response.Length >= ResponseHeaderLength && declared == 0)
        {
            headerLength = ResponseHeaderLength;
        }

        if (headerLength < 0)
        {
            throw new InvalidOperationException(
                $"Protocol 30 reply declares {declared} payload bytes but carries {response.Length - RequestHeaderLength}.");
        }

        return new RazerBleResponse(
            Transaction(response),
            response[Wire.Class],
            response[Wire.Command],
            response[Wire.StatusOffset],
            response[headerLength..].ToArray(),
            headerLength);
    }

    /// <summary>Returns the complete reply length after reassembling BLE notifications.</summary>
    public static bool TryGetCompleteResponseLength(ReadOnlySpan<byte> response, out int length)
    {
        length = 0;
        if (response.Length < RequestHeaderLength) return false;
        var standard = ResponseHeaderLength + PayloadLength(response);
        if (response.Length >= standard) { length = standard; return true; }
        return false;
    }

    public static byte[] CreateGetDeviceMode(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetDeviceMode));

    public static byte[] CreateSetDeviceMode(byte transactionId, byte mode, byte parameter) =>
        CreateCommand(transactionId, nameof(CreateSetDeviceMode), payload: Wire.Mode.Encode(("mode", mode), ("parameter", parameter)));

    public static byte[] CreateGetSerialNumber(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetSerialNumber));

    public static byte[] CreateGetEdition(byte transactionId) => CreateCommand(transactionId, nameof(CreateGetEdition));

    public static byte ReadEdition(RazerBleResponse response)
    {
        // Protocol 30 returns layout, edition and firmware ID, in that order.
        if (!response.IsSuccess || !IsCommand(response, nameof(CreateGetEdition)) ||
            response.Payload.Count < Wire.Edition.Length)
            throw new InvalidOperationException("Invalid BLE edition information.");
        return response.Payload[Wire.Edition["edition"]];
    }

    public static byte[] CreateGetPollingRate(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetPollingRate));

    public static byte[] CreateSetPollingRate(byte transactionId, int hertz) =>
        CreateCommand(transactionId, nameof(CreateSetPollingRate), payload: [PollingCode(hertz)]);

    /// <summary>The base class reports firmware through class 0x00 command 0x81.</summary>
    public static byte[] CreateGetFirmware(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetFirmware));

    public static byte[] CreateGetBatteryLevel(byte transactionId, byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetBatteryLevel), param7: batteryId);

    public static byte[] CreateGetChargingStatus(byte transactionId, byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetChargingStatus), param7: batteryId);


    public static byte[] CreateGetScrollFreeNotchedMode(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollFreeNotchedMode), param6: classId);

    public static byte[] CreateSetScrollFreeNotchedMode(byte transactionId, byte mode, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollFreeNotchedMode), param6: classId, payload: [mode]);

    // The middleware task runner calls 0x87/0x07 "Smart Reel"; its command description is Auto Switch.
    public static byte[] CreateGetScrollSmartReel(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollSmartReel), param6: classId);

    public static byte[] CreateSetScrollSmartReel(byte transactionId, bool enabled, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollSmartReel), param6: classId, payload: [enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetScrollSmartReelThreshold(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollSmartReelThreshold), param6: classId);

    public static byte[] CreateSetScrollSmartReelThreshold(byte transactionId, byte threshold, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollSmartReelThreshold), param6: classId, payload: [threshold]);

    public static byte[] CreateGetScrollAcceleration(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetScrollAcceleration), param6: classId);

    public static byte[] CreateSetScrollAcceleration(byte transactionId, bool enabled, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetScrollAcceleration), param6: classId, payload: [enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetBatteryCriticalLevel(byte transactionId, byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetBatteryCriticalLevel), param7: batteryId);

    public static int ReadBatteryCriticalPercent(RazerBleResponse response) =>
        ReadBatteryPercent(response);

    public static byte[] CreateSetBatteryCriticalLevel(
        byte transactionId,
        int percent,
        byte batteryId = 0)
    {
        var raw = (byte)Math.Ceiling(Math.Clamp(percent, 0, 100) / 100d * Wire.PercentScale);
        return CreateCommand(transactionId, nameof(CreateSetBatteryCriticalLevel), param7: batteryId, payload: [raw]);
    }

    public static byte[] CreateGetAutoSleep(byte transactionId, byte profileId = 0, byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetAutoSleep), param6: profileId, param7: batteryId);

    public static byte[] CreateSetAutoSleep(
        byte transactionId,
        bool enabled,
        byte profileId = 0,
        byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateSetAutoSleep), param6: profileId, param7: batteryId,
            payload: [enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetSleepTime(byte transactionId, byte profileId = 0, byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetSleepTime), param6: profileId, param7: batteryId);

    public static int ReadSleepMinutes(RazerBleResponse response) =>
        ReadUInt16(response, Wire.SleepTime["minutes"]);

    public static byte[] CreateSetSleepTime(byte transactionId, int minutes)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(minutes, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(minutes, ushort.MaxValue);
        var payload = new byte[Wire.SleepTime.Length];
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(Wire.SleepTime["minutes"]), (ushort)minutes);
        return CreateCommand(transactionId, nameof(CreateSetSleepTime), payload: payload);
    }

    public static byte[] CreateGetTimeToDim(byte transactionId, byte profileId = 0, byte batteryId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetTimeToDim), param6: profileId, param7: batteryId);

    public static RazerBleTimeToDimState ReadTimeToDim(RazerBleResponse response) =>
        response.Payload.Count >= Wire.TimeToDim.Length
            ? new(response.Payload[Wire.TimeToDim["enabled"]] != 0, ReadUInt16(response, Wire.TimeToDim["seconds"]),
                response.Payload[Wire.TimeToDim["percentage"]])
            : throw new InvalidOperationException(
                $"Protocol 30 time-to-dim reply carried {response.Payload.Count} bytes, expected {Wire.TimeToDim.Length}.");

    public static int ReadTimeToDimSeconds(RazerBleResponse response) => ReadTimeToDim(response).Seconds;

    public static byte[] CreateSetTimeToDim(byte transactionId, RazerBleTimeToDimState state,
        byte profileId = 0, byte batteryId = 0)
    {
        if (state.Seconds is < 0 or > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(state));
        var payload = Wire.TimeToDim.Encode(("enabled", state.Enabled ? (byte)1 : (byte)0), ("percentage", state.Percentage));
        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(Wire.TimeToDim["seconds"]), (ushort)state.Seconds);
        return CreateCommand(transactionId, nameof(CreateSetTimeToDim), param6: profileId, param7: batteryId, payload);
    }

    public static bool ReadBoolean(RazerBleResponse response) => First(response) != 0;

    public static byte[] CreateGetProfileIds(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetProfileIds));

    public static IReadOnlyList<byte> ReadProfileIds(RazerBleResponse response) =>
        response.Payload.Where(id => id != 0).Distinct().ToArray();

    public static byte[] CreateGetActiveProfileId(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetActiveProfileId));

    public static byte ReadActiveProfileId(RazerBleResponse response) => First(response);

    public static byte[] CreateSetActiveProfileId(byte transactionId, byte profileId) =>
        CreateCommand(transactionId, nameof(CreateSetActiveProfileId), payload: [profileId]);

    public static byte[] CreateGetRegionIds(byte transactionId) =>
        CreateCommand(transactionId, nameof(CreateGetRegionIds));

    public static IReadOnlyList<byte> ReadRegionIds(RazerBleResponse response) =>
        response.Payload.Select(value => (byte)(value & Wire.RegionMask)).ToArray();

    public static byte[] CreateGetBrightness(byte transactionId, byte profileId, byte regionId) =>
        CreateCommand(transactionId, nameof(CreateGetBrightness), param6: profileId, param7: regionId);

    public static int ReadBrightnessPercent(RazerBleResponse response) =>
        (int)Math.Ceiling(First(response) / (double)Wire.PercentScale * 100);

    public static byte[] CreateSetBrightness(
        byte transactionId,
        byte profileId,
        byte regionId,
        int percent)
    {
        var raw = (byte)Math.Floor(Math.Clamp(percent, 0, 100) / 100d * Wire.PercentScale);
        return CreateCommand(transactionId, nameof(CreateSetBrightness), param6: profileId, param7: regionId, payload: [raw]);
    }

    public static byte[] CreateGetEffect(byte transactionId, byte profileId, byte regionId) =>
        CreateCommand(transactionId, nameof(CreateGetEffect), param6: profileId, param7: regionId);

    public static RazerBleLightingState ReadEffect(RazerBleResponse response, byte regionId)
    {
        var layout = Wire.Effect;
        if (response.Payload.Count < layout.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 Chroma reply carried {response.Payload.Count} bytes, expected at least {layout.Length}.");
        }

        var payload = response.Payload;
        var colorCount = Math.Min(payload[layout["count"]], (payload.Count - layout.Length) / Wire.ColorWidth);
        var colors = payload.Skip(layout.Length).Take(colorCount * Wire.ColorWidth).ToArray();
        return new RazerBleLightingState(regionId, 0, payload[layout["effect"]], payload[layout["direction"]], payload[layout["rate"]], colors);
    }

    public static byte[] CreateSetEffect(
        byte transactionId,
        byte profileId,
        byte regionId,
        RazerBleLightingEffect effect,
        byte flags,
        byte rate,
        ReadOnlySpan<byte> colors)
    {
        if (colors.Length % Wire.ColorWidth != 0 || colors.Length > Wire.ColorWidth * Wire.MaxColors)
        {
            throw new ArgumentOutOfRangeException(nameof(colors), "Chroma colors must be 0-2 RGB triples.");
        }

        var layout = Wire.Effect;
        var payload = new byte[layout.Length + colors.Length];
        payload[layout["effect"]] = (byte)effect;
        payload[layout["direction"]] = flags;
        payload[layout["rate"]] = rate;
        payload[layout["count"]] = (byte)(colors.Length / Wire.ColorWidth);
        colors.CopyTo(payload.AsSpan(layout.Length));
        return CreateCommand(transactionId, nameof(CreateSetEffect), param6: profileId, param7: regionId, payload: payload);
    }

    public static byte[] CreateGetButtonList(byte transactionId, byte classId = 0) =>
        CreateCommand(transactionId, nameof(CreateGetButtonList), param7: classId);

    public static IReadOnlyList<byte> ReadButtonList(RazerBleResponse response) =>
        response.Payload.ToArray();

    public static byte[] CreateGetButtonAssignment(byte transactionId, byte classId, byte buttonId) =>
        CreateCommand(transactionId, nameof(CreateGetButtonAssignment), param6: classId, param7: buttonId);

    public static RazerBleButtonAssignment ReadButtonAssignment(RazerBleResponse response, byte mode)
    {
        if (mode > Wire.MaxMouseMode) throw new ArgumentOutOfRangeException(nameof(mode));
        if (!response.IsSuccess || !IsCommand(response, nameof(CreateGetButtonAssignment)))
            throw new InvalidOperationException("The BLE reply does not match the mouse mapping command.");
        var layout = Wire.ButtonRead;
        var data = response.Payload;
        if (data.Count < layout.Length + mode)
        {
            throw new InvalidOperationException(
                $"Protocol 30 mapping reply carried {data.Count} bytes, expected at least {layout.Length + mode}.");
        }

        var functionId = data[layout["function"] + mode];
        var size = data[layout["size"] + mode];
        var start = Wire.MouseReadData + mode;
        if (size > Wire.MaxMouseData || size > 0 && data.Count <= start + (size - 1) * Wire.MouseReadStride)
            throw new InvalidOperationException("The BLE mouse mapping has truncated or oversized function data.");
        var values = new byte[size];
        for (var index = 0; index < size; index++)
        {
            values[index] = data[start + index * Wire.MouseReadStride];
        }

        return new RazerBleButtonAssignment(data[layout["button"]], mode, functionId, values);
    }

    public static byte[] CreateSetButtonAssignment(
        byte transactionId,
        byte classId,
        byte buttonId,
        byte mode,
        byte functionId,
        ReadOnlySpan<byte> data)
    {
        if (mode > Wire.MaxMouseMode) throw new ArgumentOutOfRangeException(nameof(mode));
        if (data.Length > Wire.MaxMouseData)
        {
            throw new ArgumentOutOfRangeException(nameof(data), $"Protocol 30 button assignments carry at most {Wire.MaxMouseData} data bytes.");
        }

        var layout = Wire.ButtonWrite;
        var payload = new byte[layout.Length + data.Length];
        payload[layout["class"]] = classId;
        payload[layout["button"]] = buttonId;
        payload[layout["mode"]] = mode;
        payload[layout["function"]] = functionId;
        payload[layout["size"]] = (byte)data.Length;
        data.CopyTo(payload.AsSpan(layout.Length));
        return CreateCommand(transactionId, nameof(CreateSetButtonAssignment), param6: classId, param7: buttonId, payload: payload);
    }

    public static byte PollingCode(int hertz) =>
        PollingCodeOrNull(hertz) ?? throw new ArgumentOutOfRangeException(
            nameof(hertz),
            $"Protocol 30 polling rates are {string.Join(", ", PollingRates.Select(item => item.Hertz))} Hz.");

    public static int ReadPollingRate(RazerBleResponse response) =>
        PollingRates.FirstOrDefault(item => item.Code == First(response)).Hertz is var hertz && hertz != 0
            ? hertz
            : FallbackPollingRate;

    public static int ReadBatteryPercent(RazerBleResponse response) =>
        (int)Math.Floor(First(response) / (double)Wire.PercentScale * 100);

    public static byte ReadChargingStatus(RazerBleResponse response) => First(response);

    public static (byte Mode, byte Parameter) ReadDeviceMode(RazerBleResponse response) =>
        (response.Payload[Wire.Mode["mode"]], response.Payload[Wire.Mode["parameter"]]);

    public static RazerBleFirmware ReadFirmware(RazerBleResponse response)
    {
        var layout = Wire.Firmware;
        if (response.Payload.Count < layout.Length)
        {
            throw new InvalidOperationException(
                $"Protocol 30 firmware reply carried {response.Payload.Count} bytes, expected {layout.Length}.");
        }

        return new(response.Payload[layout["major"]], response.Payload[layout["minor"]],
            response.Payload[layout["internal"]], response.Payload[layout["reserved"]]);
    }


    public static string ReadSerialNumber(RazerBleResponse response) =>
        new(response.Payload.Where(value => value >= Wire.SerialMin && value <= Wire.SerialMax).Select(value => (char)value).ToArray());

    private static byte? PollingCodeOrNull(int hertz)
    {
        foreach (var (code, value) in PollingRates)
        {
            if (value == hertz) return code;
        }

        return null;
    }

    private static int ReadUInt16(RazerBleResponse response, int offset)
    {
        if (response.Payload.Count < offset + 2)
        {
            throw new InvalidOperationException(
                $"Protocol 30 reply carried {response.Payload.Count} bytes, expected {offset + 2}.");
        }

        var pair = response.Payload.Skip(offset).Take(2).ToArray();
        return BinaryPrimitives.ReadUInt16LittleEndian(pair);
    }

    private static byte First(RazerBleResponse response)
    {
        if (response.Payload.Count == 0)
        {
            throw new InvalidOperationException("Protocol 30 reply carried no payload.");
        }

        return response.Payload[0];
    }
}
