namespace OpenSynapse.Windows.Protocols;

public enum BlackSharkAncMode : byte
{
    Off = 0x00,
    Anc = 0x01,
    Ambient = 0x50,
}

public enum BlackSharkHyperSpeedMode : byte
{
    Range = 0x00,
    UltraLowLatency = 0x01,
}

public sealed record BlackSharkV3ProResponse(
    byte Status,
    byte CommandClass,
    byte Subtype,
    byte[] Arguments);

/// <summary>
/// Razer BlackShark V3 Pro HID command frames. Report 0x02 is a 64-byte
/// output report; byte 9 carries the transport (0x80 wireless, 0x00 wired),
/// byte 10 the command class, byte 12 the command, and byte 62 the XOR CRC.
/// </summary>
public static class BlackSharkV3ProProtocol
{
    public const ushort WiredProductId = 0x0576;
    public const ushort WirelessProductId = 0x0577;
    public const ushort HyperSpeedWirelessProductId = 0x0565;
    public const ushort HyperSpeedUsbProductId = 0x056E;

    /// <summary>
    /// Hardware enumerated the 2.4 GHz dongle as 0x101B and the USB cable as 0x101C.
    /// RazerHid lists 0x0576/0x0577, so both naming schemes are accepted. The control
    /// report shape is shared with other Razer headsets, so callers must also check the
    /// product name or one of the observed PIDs.
    /// </summary>
    public const ushort DongleProductId = 0x101B;
    public const ushort UsbProductId = 0x101C;
    public const int ReportLength = 64;
    public const byte ReportId = 0x02;
    public const byte TransactionId = 0x60;
    public const byte StatusOk = 2;

    private const byte BatteryClass = 0x21;
    private const byte ChargingClass = 0x2A;
    private const byte SidetoneReadClass = 0x19;
    private const byte SidetoneSetClass = 0x99;
    private const byte AncReadClass = 0x12;
    private const byte AncSetClass = 0x92;
    internal const byte GameChatReadClass = 0xE5;
    internal const byte GameChatSetClass = 0xE4;
    private const byte WirelessStatusClass = 0x20;
    private const byte DeviceModeClass = 0x00;
    private const byte DeviceModeGetCommand = 0x84;
    private const byte DeviceModeSetCommand = 0x04;

    public const byte DeviceModeNormal = 0;
    public const byte DeviceModeDriver = 3;

    internal const byte GetEqCurve = 0x15, SetEqCurve = 0x95;
    internal const byte GetSerial = 0x00;
    internal const byte GetSpeakerEqEnabled = 0x1E, SetSpeakerEqEnabled = 0x9E;
    internal const byte GetEqOrder = 0x60, SetEqOrder = 0xE0, EqBatch = 0xE1;
    internal const byte GetMicEqPreset = 0x16, SetMicEqPreset = 0x96;
    internal const byte GetMicEqBands = 0x17, SetMicEqBands = 0x97;
    internal const byte GetHyperSpeedMode = 0x5F, SetHyperSpeedMode = 0xDF;
    public const int MicEqBandCount = 10;
    public const int MicEqMaxGain = 12;
    public const byte MicPresetDefault = 32;
    public const byte MicPresetFlat = 33;
    public const byte MicPresetBroadcast = 34;
    public const byte MicPresetEsports = 35;
    public const byte MicPresetCustom = 255;

    public static bool SupportsSpeakerEq(ushort productId) =>
        productId is WiredProductId or WirelessProductId or DongleProductId or UsbProductId;

    public static bool SupportsMicEq(ushort productId) =>
        productId is WiredProductId or WirelessProductId or DongleProductId or UsbProductId;

    public static bool SupportsHyperSpeedMode(ushort productId) =>
        productId is WirelessProductId or DongleProductId;

    public static bool IsWiredProductId(ushort productId) =>
        productId is WiredProductId or UsbProductId or HyperSpeedUsbProductId;

    public static bool IsHyperSpeedProductId(ushort productId) =>
        productId is HyperSpeedWirelessProductId or HyperSpeedUsbProductId;

    public static string DescribeProduct(ushort productId) => productId switch
    {
        WiredProductId => "Razer BlackShark V3 Pro (USB)",
        UsbProductId => "Razer BlackShark V3 Pro (USB)",
        DongleProductId => "Razer BlackShark V3 Pro (2.4 GHz dongle)",
        WirelessProductId => "Razer BlackShark V3 Pro (2.4 GHz receiver)",
        HyperSpeedWirelessProductId => "Razer BlackShark V2 HyperSpeed (2.4 GHz dongle)",
        HyperSpeedUsbProductId => "Razer BlackShark V2 HyperSpeed (USB)",
        _ => "Razer BlackShark V3 Pro",
    };

    public static byte[] CreateGetBattery(bool wireless = true) =>
        Create(BatteryClass, 0x00, wireless);

    /// <summary>Connect packet from Synapse; a headset left in normal mode may not answer it.</summary>
    public static byte[] CreateConnect() =>
        CreateForDirection(0x02, 0x00, 0x00);

    /// <summary>Dongle-level wireless link status; 1 means the headset is linked.</summary>
    public static byte[] CreateGetWirelessConnectionStatus() =>
        CreateForDirection(WirelessStatusClass, 0x00, 0x00);

    /// <summary>Synapse reads the mode before every session and sets driver mode on connect.</summary>
    public static byte[] CreateGetDeviceMode() =>
        CreateClassId(DeviceModeClass, DeviceModeGetCommand);

    public static byte[] CreateSetDeviceMode(byte mode) =>
        CreateClassId(DeviceModeClass, DeviceModeSetCommand, mode);

    public static byte[] CreateGetCharging(bool wireless = true) =>
        Create(ChargingClass, 0x00, wireless);

    public static byte[] CreateGetSidetone(bool wireless = true) =>
        Create(SidetoneReadClass, 0x00, wireless);

    public static byte[] CreateSetSidetone(int level, bool wireless = true)
    {
        if (level is < 0 or > 15)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "BlackShark sidetone level must be between 0 and 15.");
        }

        return Create(SidetoneSetClass, 0x01, wireless, checked((byte)level));
    }

    public static byte[] CreateGetAnc(bool wireless = true) =>
        Create(AncReadClass, 0x00, wireless);

    public static byte[] CreateSetAnc(BlackSharkAncMode mode, int level, bool wireless = true)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        var normalizedLevel = mode == BlackSharkAncMode.Anc
            ? Math.Clamp(level, 1, 4)
            : mode == BlackSharkAncMode.Ambient ? 1 : 0;
        return Create(AncSetClass, 0x02, wireless,
            (byte)mode, checked((byte)normalizedLevel));
    }

    public static byte[] CreateGetGameChat(bool wireless = true) =>
        Create(GameChatReadClass, 0x00, wireless);

    public static byte[] CreateSetGameChat(int balance, bool wireless = true)
    {
        if (balance is < 0 or > 20)
        {
            throw new ArgumentOutOfRangeException(nameof(balance), "BlackShark game/chat balance must be between 0 and 20.");
        }

        // Valkyrie uses the value directly; only AudioBillieT2 inverts it.
        return Create(GameChatSetClass, 0x01, wireless, checked((byte)balance));
    }

    public static byte[] CreateGetMicEqPreset(bool wireless = true) =>
        Create(GetMicEqPreset, 0x00, wireless);

    public static byte[] CreateSetMicEqPreset(byte preset, bool wireless = true)
    {
        if (!IsKnownMicPreset(preset))
        {
            throw new ArgumentOutOfRangeException(nameof(preset), "Unknown BlackShark microphone EQ preset.");
        }

        return Create(SetMicEqPreset, 0x01, wireless, preset);
    }

    public static byte[] CreateGetMicEqBands(bool wireless = true) =>
        Create(GetMicEqBands, 0x00, wireless);

    public static byte[] CreateSetMicEqBands(IReadOnlyList<int> levels, bool wireless = true)
    {
        ArgumentNullException.ThrowIfNull(levels);
        if (levels.Count != MicEqBandCount)
        {
            throw new ArgumentException(
                $"BlackShark microphone EQ requires {MicEqBandCount} bands.", nameof(levels));
        }

        var encoded = new byte[MicEqBandCount];
        for (var index = 0; index < levels.Count; index++)
        {
            var level = levels[index];
            if (level is < -MicEqMaxGain or > MicEqMaxGain)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(levels),
                    $"BlackShark microphone EQ gain must be between -{MicEqMaxGain} and {MicEqMaxGain} dB.");
            }

            encoded[index] = RazerValkyrieHeadsetProtocol.EncodeEqBandLevel(checked((sbyte)level));
        }

        return Create(SetMicEqBands, checked((byte)encoded.Length), wireless, encoded);
    }

    public static byte[] CreateGetHyperSpeedMode(bool wireless = true) =>
        Create(GetHyperSpeedMode, 0x00, wireless);

    public static byte[] CreateSetHyperSpeedMode(BlackSharkHyperSpeedMode mode, bool wireless = true)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return Create(SetHyperSpeedMode, 0x01, wireless, (byte)mode);
    }

    public static bool IsKnownMicPreset(byte preset) =>
        preset is MicPresetDefault or MicPresetFlat or MicPresetBroadcast or MicPresetEsports or MicPresetCustom;

    public static byte ReadMicEqPreset(ReadOnlySpan<byte> arguments)
    {
        if (arguments.Length < 1)
        {
            throw new InvalidDataException("BlackShark microphone EQ preset response is short.");
        }

        var preset = arguments[0];
        if (!IsKnownMicPreset(preset))
        {
            throw new InvalidDataException($"Unknown BlackShark microphone EQ preset: {preset}.");
        }

        return preset;
    }

    public static int[] ReadMicEqBands(ReadOnlySpan<byte> arguments)
    {
        if (arguments.Length < MicEqBandCount)
        {
            throw new InvalidDataException("BlackShark microphone EQ band response is short.");
        }

        var levels = new int[MicEqBandCount];
        for (var index = 0; index < levels.Length; index++)
        {
            var level = (int)RazerValkyrieHeadsetProtocol.DecodeEqBandLevel(arguments[index]);
            if (level is < -MicEqMaxGain or > MicEqMaxGain)
            {
                throw new InvalidDataException(
                    $"Invalid BlackShark microphone EQ gain at band {index + 1}: {level} dB.");
            }

            levels[index] = level;
        }

        return levels;
    }

    public static BlackSharkHyperSpeedMode ReadHyperSpeedMode(ReadOnlySpan<byte> arguments)
    {
        if (arguments.Length < 1 || arguments[0] > 1)
        {
            throw new InvalidDataException("Invalid BlackShark HyperSpeed mode response.");
        }

        return (BlackSharkHyperSpeedMode)arguments[0];
    }

    public static int[] GetNativeMicPresetLevels(byte preset) => preset switch
    {
        MicPresetDefault => [-5, -4, -4, -3, -2, 1, 2, 3, 3, 3],
        MicPresetFlat => [0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        MicPresetBroadcast => [5, 4, 3, 1, -1, 0, 2, 3, 4, 4],
        MicPresetEsports => [-6, -5, -5, -4, 0, 1, 1, 1, 1, 1],
        MicPresetCustom => [],
        _ => throw new ArgumentOutOfRangeException(nameof(preset)),
    };

    public static bool TryParseResponse(ReadOnlySpan<byte> report, out BlackSharkV3ProResponse response)
    {
        response = default!;
        if (report.Length < ReportLength)
        {
            return false;
        }

        var count = ResponseDataLength(report[10]);
        if (count < 0 || !RazerValkyrieHeadsetProtocol.TryReadResponse(
                report, [report[10], 0x01, (byte)count], report[2], out var status, out var data))
        {
            return false;
        }

        response = new BlackSharkV3ProResponse(status, report[10], report[11], data);
        return true;
    }

    public static bool TryReadResponseFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report, out BlackSharkV3ProResponse response)
    {
        response = default!;
        return request.Length >= ReportLength && report.Length >= ReportLength &&
            report[2] == request[2] && report[10] == request[10] &&
            TryParseResponse(report, out response) &&
            (response.Status != StatusOk || request[10] is not (GetEqCurve or GetEqOrder) ||
             response.Arguments[0] == request[13] || (request[10] == GetEqOrder && response.Arguments[0] == 0xFF));
    }

    /// <summary>
    /// Class/id replies echo the request at bytes 7/8 instead of the data class at byte 10.
    /// </summary>
    public static bool TryReadClassIdStatusFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report, out byte status)
    {
        status = 0;
        if (request.Length < ReportLength || report.Length < ReportLength ||
            report[0] != ReportId || report[2] != TransactionId ||
            report[7] != request[7] || report[8] != request[8])
        {
            return false;
        }

        status = report[1];
        return true;
    }

    public static bool TryReadDeviceModeFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report, out byte mode)
    {
        mode = 0;
        if (!TryReadClassIdStatusFor(request, report, out var status) || status != StatusOk)
        {
            return false;
        }

        // Synapse's wired reader takes byte 10; its dongle reader takes data[0] (byte 12).
        // A class/id reply puts a length at byte 10 and the first data byte at 12, so prefer
        // byte 12 when byte 10 looks like a length.
        mode = report[12] <= 9 && report[10] is 1 or 2 ? report[12] : report[10];
        return true;
    }

    public static bool IsSuccessfulClassIdResponseFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report) =>
        TryReadClassIdStatusFor(request, report, out var status) && status == StatusOk;

    // Reply lengths come from the 0576 bundle's command table, not response byte 12.
    private static int ResponseDataLength(byte command) => command switch
    {
        GetSerial => 15,
        0x02 => 24,
        GetEqOrder => 6,
        GetEqCurve => 11,
        GetMicEqBands => 10,
        GetMicEqPreset or SetMicEqPreset or SetMicEqBands or GetHyperSpeedMode or SetHyperSpeedMode => 1,
        WirelessStatusClass => 1,
        SetEqCurve or SetEqOrder or EqBatch or GetSpeakerEqEnabled or SetSpeakerEqEnabled => 1,
        AncReadClass or AncSetClass => 2,
        BatteryClass or ChargingClass or SidetoneReadClass or SidetoneSetClass or
            GameChatReadClass or GameChatSetClass => 1,
        _ => -1,
    };

    public static BlackSharkAncMode AncModeFromIndex(int index) => index switch
    {
        0 => BlackSharkAncMode.Off,
        1 => BlackSharkAncMode.Anc,
        2 => BlackSharkAncMode.Ambient,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    public static bool HasValidCrc(ReadOnlySpan<byte> report)
    {
        if (report.Length < ReportLength)
        {
            return false;
        }

        byte crc = 0;
        for (var index = 0; index < 62; index++)
        {
            crc ^= report[index];
        }

        return crc == report[62];
    }

    public static bool IsSuccessfulResponseFor(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> report) =>
        TryReadResponseFor(request, report, out var response) && response.Status == StatusOk;

    public static byte[] Create(byte commandClass, byte commandId, bool wireless, params byte[] arguments) =>
        CreateForDirection(commandClass, commandId, wireless ? (byte)0x80 : (byte)0x00, arguments);

    private static byte[] CreateForDirection(
        byte commandClass,
        byte commandId,
        byte direction,
        params byte[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length > ReportLength - 13)
        {
            throw new ArgumentOutOfRangeException(nameof(arguments), "BlackShark command arguments exceed the report size.");
        }

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = TransactionId;
        report[6] = checked((byte)(4 + arguments.Length));
        report[9] = direction;
        report[10] = commandClass;
        report[11] = 0x00;
        report[12] = commandId;
        arguments.CopyTo(report, 13);

        byte crc = 0;
        for (var index = 0; index < 62; index++)
        {
            crc ^= report[index];
        }

        report[62] = crc;
        return report;
    }

    private static byte[] CreateClassId(byte commandClass, byte commandId, params byte[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length > ReportLength - 12)
        {
            throw new ArgumentOutOfRangeException(nameof(arguments), "BlackShark class/id arguments exceed the report size.");
        }

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[2] = TransactionId;
        report[6] = checked((byte)(arguments.Length + 1));
        report[7] = commandClass;
        report[8] = commandId;
        report[9] = 0x00;
        arguments.CopyTo(report, 10);

        byte crc = 0;
        for (var index = 0; index < 62; index++)
        {
            crc ^= report[index];
        }

        report[62] = crc;
        return report;
    }
}
