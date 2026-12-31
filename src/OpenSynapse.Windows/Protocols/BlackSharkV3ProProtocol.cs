using OpenSynapse.Core.Profiles;
using Wire = OpenSynapse.Windows.Protocols.BlackSharkWire;
using Valkyrie = OpenSynapse.Windows.Protocols.RazerValkyrieHeadsetProtocol;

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
    public static ushort WiredProductId => Wire.Id("wired");
    public static ushort WirelessProductId => Wire.Id("wireless");
    public static ushort DongleProductId => Wire.Id("dongle");
    public static ushort UsbProductId => Wire.Id("usb");
    // Used by AudioOdessa's product switch. The dedicated channel never admits these PIDs.
    public const ushort HyperSpeedWirelessProductId = 0x0565;
    public const ushort HyperSpeedUsbProductId = 0x056E;

    public static int ReportLength => Valkyrie.ReportLength;
    public static byte ReportId => Valkyrie.ReportId;
    public const byte TransactionId = Valkyrie.TransactionId;
    public static byte StatusOk => Valkyrie.StatusOk;
    public static byte DeviceModeNormal => Wire.Normal;
    public static byte DeviceModeDriver => Wire.Driver;

    internal static byte GetSerial => Wire.Opcode("serial");
    internal static byte GetEqCurve => Wire.Opcode("eq-bands-with-profile");
    internal static byte GetEqOrder => Wire.Opcode("eq-order");
    internal static byte SetSpeakerEqEnabled => Wire.Opcode("set-hardware-eq");
    internal static byte GetMicEqPreset => Wire.Opcode("mic-preset");
    internal static byte GetMicEqBands => Wire.Opcode("mic-bands");
    internal static byte GetHyperSpeedMode => Wire.Opcode("hyper-speed");
    public const int MicEqBandCount = BlackSharkMicEqualizerSettings.BandCount;
    public const int MicEqMaxGain = BlackSharkMicEqualizerSettings.MaxGain;
    public const byte MicPresetDefault = BlackSharkMicEqualizerSettings.DefaultPreset;
    public const byte MicPresetFlat = BlackSharkMicEqualizerSettings.FlatPreset;
    public const byte MicPresetBroadcast = BlackSharkMicEqualizerSettings.BroadcastPreset;
    public const byte MicPresetEsports = BlackSharkMicEqualizerSettings.EsportsPreset;
    public const byte MicPresetCustom = BlackSharkMicEqualizerSettings.CustomPreset;

    public static bool SupportsSpeakerEq(ushort productId) => Wire.Supports(productId, "speaker-eq");
    public static bool SupportsMicEq(ushort productId) => Wire.Supports(productId, "mic-eq");
    public static bool SupportsHyperSpeedMode(ushort productId) => Wire.Supports(productId, "hyper-speed");
    public static bool IsWiredProductId(ushort productId) => Wire.Find(productId)?.Wired == true;
    public static bool IsHyperSpeedProductId(ushort productId) => Wire.Supports(productId, "odessa");
    public static string DescribeProduct(ushort productId) => Wire.Find(productId)?.Name ?? Wire.FallbackName;

    public static byte[] CreateGetBattery(bool wireless = true) =>
        Wire.Encode("battery", wireless);

    /// <summary>Connect packet from Synapse; a headset left in normal mode may not answer it.</summary>
    public static byte[] CreateConnect() =>
        Wire.Encode("firmware", false);

    /// <summary>Dongle-level wireless link status; 1 means the headset is linked.</summary>
    public static byte[] CreateGetWirelessConnectionStatus() =>
        Wire.Encode("wireless-connection-status", false);

    /// <summary>Synapse reads the mode before every session and sets driver mode on connect.</summary>
    public static byte[] CreateGetDeviceMode() =>
        Wire.ModeRequest();

    public static byte[] CreateSetDeviceMode(byte mode) =>
        Wire.ModeRequest(mode);

    public static byte[] CreateGetCharging(bool wireless = true) =>
        Wire.Encode("charging", wireless);

    public static byte[] CreateGetSidetone(bool wireless = true) =>
        Wire.Encode("sidetone-volume", wireless);

    public static byte[] CreateSetSidetone(int level, bool wireless = true)
    {
        if (level < 0 || level > RazerMxicWire.SidetoneMax)
        {
            throw new ArgumentOutOfRangeException(nameof(level), "BlackShark sidetone level must be between 0 and 15.");
        }

        return Wire.Encode("set-sidetone-volume", wireless, [(byte)level]);
    }

    public static byte[] CreateGetAnc(bool wireless = true) =>
        Wire.Encode("anc", wireless);

    public static byte[] CreateSetAnc(BlackSharkAncMode mode, int level, bool wireless = true)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        Span<byte> arguments = stackalloc byte[2];
        arguments[Wire.AncMode] = Wire.AncModes.Encode((byte)mode);
        arguments[Wire.AncLevel] = (byte)NormalizeAncLevel(mode, level);
        return Wire.Encode("set-anc", wireless, arguments);
    }

    internal static int NormalizeAncLevel(BlackSharkAncMode mode, int level) => mode switch
    {
        BlackSharkAncMode.Anc => Math.Clamp(level, Wire.AncMinimum, Wire.AncMaximum),
        BlackSharkAncMode.Ambient => Wire.AmbientLevel,
        _ => Wire.OffLevel,
    };

    public static byte[] CreateGetGameChat(bool wireless = true) =>
        Wire.Encode("game-chat", wireless);

    public static byte[] CreateSetGameChat(int balance, bool wireless = true)
    {
        if (balance < 0 || balance > Wire.GameChatMaximum)
        {
            throw new ArgumentOutOfRangeException(nameof(balance), "BlackShark game/chat balance must be between 0 and 20.");
        }

        // Valkyrie uses the value directly; only AudioBillieT2 inverts it.
        return Wire.Encode("set-game-chat", wireless, [(byte)balance]);
    }

    public static byte[] CreateGetMicEqPreset(bool wireless = true) =>
        Wire.Encode("mic-preset", wireless);

    public static byte[] CreateSetMicEqPreset(byte preset, bool wireless = true)
    {
        if (!IsKnownMicPreset(preset))
        {
            throw new ArgumentOutOfRangeException(nameof(preset), "Unknown BlackShark microphone EQ preset.");
        }

        return Wire.Encode("set-mic-preset", wireless, [preset]);
    }

    public static byte[] CreateGetMicEqBands(bool wireless = true) =>
        Wire.Encode("mic-bands", wireless);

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

        return Wire.Encode("set-mic-bands", wireless, encoded);
    }

    public static byte[] CreateGetHyperSpeedMode(bool wireless = true) =>
        Wire.Encode("hyper-speed", wireless);

    public static byte[] CreateSetHyperSpeedMode(BlackSharkHyperSpeedMode mode, bool wireless = true)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        return Wire.Encode("set-hyper-speed", wireless, [Wire.HyperSpeedModes.Encode((byte)mode)]);
    }

    public static bool IsKnownMicPreset(byte preset) =>
        BlackSharkMicEqualizerSettings.IsKnownPreset(preset);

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
        if (arguments.Length < 1 || Wire.HyperSpeedModes.Read(arguments) is not int mode)
        {
            throw new InvalidDataException("Invalid BlackShark HyperSpeed mode response.");
        }

        return (BlackSharkHyperSpeedMode)mode;
    }

    public static int[] GetNativeMicPresetLevels(byte preset) => Wire.Levels(preset);

    public static bool TryParseResponse(ReadOnlySpan<byte> report, out BlackSharkV3ProResponse response) =>
        Wire.TryParse(report, out response);

    public static bool TryReadResponseFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report, out BlackSharkV3ProResponse response)
    {
        response = default!;
        if (!Wire.Matches(request, report) || !TryParseResponse(report, out response)) return false;
        // Busy/error replies don't carry a reliable slot. An empty order is a valid reply.
        var command = response.CommandClass;
        if (response.Status != StatusOk || (command != GetEqCurve && command != GetEqOrder)) return true;
        var slot = command == GetEqOrder ? response.Arguments[Wire.Position] : response.Arguments[0];
        return slot == request[Wire.Payload] || (command == GetEqOrder && slot == Wire.Empty);
    }

    /// <summary>
    /// Class/id replies echo the request at bytes 7/8 instead of the data class at byte 10.
    /// </summary>
    public static bool TryReadClassIdStatusFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report, out byte status)
    {
        status = 0;
        if (!Wire.ModeMatches(request, report)) return false;
        status = report[Wire.Status];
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

        mode = Wire.ReadMode(report);
        return true;
    }

    public static bool IsSuccessfulClassIdResponseFor(
        ReadOnlySpan<byte> request, ReadOnlySpan<byte> report) =>
        TryReadClassIdStatusFor(request, report, out var status) && status == StatusOk;

    public static BlackSharkAncMode AncModeFromIndex(int index) => index switch
    {
        0 => BlackSharkAncMode.Off,
        1 => BlackSharkAncMode.Anc,
        2 => BlackSharkAncMode.Ambient,
        _ => throw new ArgumentOutOfRangeException(nameof(index)),
    };

    public static bool HasValidCrc(ReadOnlySpan<byte> report) =>
        report.Length >= ReportLength && report[Wire.Checksum] == Valkyrie.Checksum(report);

    public static bool IsSuccessfulResponseFor(
        ReadOnlySpan<byte> request,
        ReadOnlySpan<byte> report) =>
        TryReadResponseFor(request, report, out var response) && response.Status == StatusOk;

    // Keep the original raw-builder contract for callers with custom triplets.
    // Production operations use the named requests and their exact sizes above.
    public static byte[] Create(byte commandClass, byte commandId, bool wireless, params byte[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Length > ReportLength - Wire.Payload)
            throw new ArgumentOutOfRangeException(nameof(arguments), "BlackShark command arguments exceed the report size.");

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[Wire.Size] = checked((byte)(Wire.Payload - Wire.Direction + arguments.Length));
        report[Wire.Command] = commandClass;
        report[Wire.Command + 1] = Wire.RequestCode;
        report[Wire.Command + 2] = commandId;
        arguments.CopyTo(report, Wire.Payload);
        Valkyrie.Address(report, TransactionId, wireless ? Valkyrie.Forward : (byte)0);
        return report;
    }
}
