using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;
using Wire = OpenSynapse.Windows.Protocols.RazerMxicWire;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Razer AudioValkyrie / AudioBillie 64-byte HID audio channel (report id 2).
/// The bundle's general sender writes a three-byte command at 10..12 and its payload
/// at 13, uses the fixed 0x60 audio transaction id, XORs bytes 0..61 into byte 62,
/// and leaves byte 63 zero. The wired Billie and Valkyrie chunks keep byte 9 at zero;
/// only dongle-forwarded host commands set 0x80 there.
/// </summary>
public static class RazerValkyrieHeadsetProtocol
{
    private static readonly PackJson Layout = Wire.Data["valkyrie"].Object("reportId", "transaction", "rollingMax", "forward",
        "statusOffset", "success", "retry", "unsupported", "transactionOffset", "sizeOffset", "directionOffset",
        "commandOffset", "checksumOffset", "checksum");
    public static byte ReportId { get; } = Layout["reportId"].Byte();
    public static int ReportLength => Wire.Length;
    public const byte TransactionId = 0x60;
    public static byte StatusOk { get; } = Layout["success"].Byte();
    private static readonly byte[] Retry = Layout["retry"].Array(2, 2).Select(x => x.Byte()).ToArray();
    public static byte StatusResend => Retry[0];
    public static byte StatusResendAlternate => Retry[1];
    internal static readonly byte Unsupported = Layout["unsupported"].Byte(), Forward = Layout["forward"].Byte();
    internal static readonly int RollingMax = Layout["rollingMax"].Integer(1, 255 - TransactionId);
    internal static readonly int CommandOffset = Layout["commandOffset"].Integer(5, ReportLength - 4);
    private static readonly int Payload = CommandOffset + 3,
        Status = Layout["statusOffset"].Integer(1, CommandOffset - 1),
        Transaction = Layout["transactionOffset"].Integer(1, CommandOffset - 1),
        Size = Layout["sizeOffset"].Integer(1, CommandOffset - 1),
        Direction = Layout["directionOffset"].Integer(1, CommandOffset - 1),
        ChecksumOffset = Layout["checksumOffset"].Integer(Payload, ReportLength - 1);
    private static readonly HidReportChecksum Xor = HidReportChecksum.ParseXor(Layout["checksum"], ChecksumOffset);

    static RazerValkyrieHeadsetProtocol()
    {
        if (Layout["transaction"].Byte() != TransactionId || new HashSet<int> { Status, Transaction, Size, Direction }.Count != 4 ||
            new HashSet<byte> { StatusOk, StatusResend, StatusResendAlternate, Unsupported }.Count != 4)
            throw Layout.Error("invalid-valkyrie-layout");
    }

    public const int TenBandCount = 10;
    public const int EqBandsWithProfileLength = TenBandCount + 1;

    public static readonly byte[] GetEdition = Wire.Request("edition");
    public static readonly byte[] EditionHeader = Wire.Header("edition");

    public static readonly byte[] GetBattery = Wire.Request("battery");
    public static readonly byte[] BatteryHeader = Wire.Header("battery");

    public static readonly byte[] GetCharging = Wire.Request("charging");
    public static readonly byte[] ChargingHeader = Wire.Header("charging");

    public static readonly byte[] GetEqPreset = Wire.Request("eq-preset");
    public static readonly byte[] EqPresetHeader = Wire.Header("eq-preset");
    public static readonly byte[] SetEqPresetCommand = Wire.Request("set-eq-preset");
    public static readonly byte[] SetEqPresetHeader = Wire.Header("set-eq-preset");

    // The shared equalizer helpers send the profile-prefixed tuple: a one-byte
    // selector on read and the selector plus ten bands on write. The bare tuple is
    // kept for the alternate shape documented during the first CDN pass.
    public static readonly byte[] GetEqBandsBare = Wire.Request("eq-bands");
    public static readonly byte[] EqBandsBareHeader = Wire.Header("eq-bands");
    public static readonly byte[] SetEqBandsBareCommand = Wire.Request("set-eq-bands");
    public static readonly byte[] GetEqBandsWithProfile = Wire.Request("eq-bands-with-profile");
    public static readonly byte[] EqBandsWithProfileHeader = Wire.Header("eq-bands-with-profile");
    public static readonly byte[] SetEqBandsWithProfileCommand = Wire.Request("set-eq-bands-with-profile");
    public static readonly byte[] SetEqBandsHeader = Wire.Header("set-eq-bands");

    public static readonly byte[] GetMicPreset = Wire.Request("mic-preset");
    public static readonly byte[] MicPresetHeader = Wire.Header("mic-preset");
    public static readonly byte[] SetMicPresetCommand = Wire.Request("set-mic-preset");
    public static readonly byte[] SetMicPresetHeader = Wire.Header("set-mic-preset");

    public static readonly byte[] GetMicBands = Wire.Request("mic-bands");
    public static readonly byte[] MicBandsHeader = Wire.Header("mic-bands");
    public static readonly byte[] SetMicBandsCommand = Wire.Request("set-mic-bands");
    public static readonly byte[] SetMicBandsHeader = Wire.Header("set-mic-bands");

    public static readonly byte[] GetMicMute = Wire.Request("mic-mute");
    public static readonly byte[] MicMuteHeader = Wire.Header("mic-mute");
    public static readonly byte[] SetMicMuteCommand = Wire.Request("set-mic-mute");
    public static readonly byte[] SetMicMuteHeader = Wire.Header("set-mic-mute");

    // The eight AudioValkyrie bundles expose AudioMxicDevice's sidetone and ANC
    // triplets; the Billie/Bastet, T3, MXIC and dedicated BlackShark paths do not.
    public static readonly byte[] GetSidetone = Wire.Request("sidetone");
    public static readonly byte[] SidetoneHeader = Wire.Header("sidetone");
    public static readonly byte[] SetSidetoneCommand = Wire.Request("set-sidetone");
    public static readonly byte[] SetSidetoneHeader = Wire.Header("set-sidetone");

    // getANCStatusAndLevel and setANCStatusAndLevel use a two-byte state/level payload.
    public static readonly byte[] GetAnc = Wire.Request("anc");
    public static readonly byte[] AncHeader = Wire.Header("anc");
    public static readonly byte[] SetAncCommand = Wire.Request("set-anc");
    public static readonly byte[] SetAncHeader = Wire.Header("set-anc");

    private static readonly ushort[] SidetoneAncProductIds =
    [
        0x0579, 0x057A, 0x0A4E, 0x0A51, 0x0A55, 0x0A58, 0x101E, 0x101F,
    ];

    public static readonly IReadOnlySet<ushort> SupportsSidetone =
        SidetoneAncProductIds.ToFrozenSet();

    public static readonly IReadOnlySet<ushort> SupportsAnc =
        SidetoneAncProductIds.ToFrozenSet();

    // Only a dongle forwards this query; wired profiles have no radio link to report.
    public static readonly byte[] GetWirelessConnectionStatus = Wire.Request("wireless-connection-status");
    public static readonly byte[] WirelessConnectionStatusHeader = Wire.Header("wireless-connection-status");

    public static byte[] CreateGetEdition() => CreateRequest(GetEdition);

    public static byte[] CreateGetBattery() => CreateRequest(GetBattery);

    public static byte[] CreateGetCharging() => CreateRequest(GetCharging);

    public static byte[] CreateGetEqPreset() => CreateRequest(GetEqPreset);

    public static byte[] CreateSetEqPreset(byte preset) =>
        CreateRequest(SetEqPresetCommand, [preset]);

    public static byte[] CreateGetEqBands(bool withProfile) =>
        withProfile
            ? CreateRequest(GetEqBandsWithProfile, Wire.Prefix("live"))
            : CreateRequest(GetEqBandsBare);

    public static byte[] CreateSetEqBands(ReadOnlySpan<byte> bands, bool withProfile)
    {
        if (bands.Length != TenBandCount)
        {
            throw new ArgumentException("Equalizer data must contain 10 bands.", nameof(bands));
        }

        if (!withProfile)
        {
            return CreateRequest(SetEqBandsBareCommand, bands);
        }

        return CreateRequest(SetEqBandsWithProfileCommand, [.. Wire.Prefix("live"), .. bands]);
    }

    public static byte[] CreateGetMicPreset() => CreateRequest(GetMicPreset);

    public static byte[] CreateSetMicPreset(byte preset) =>
        CreateRequest(SetMicPresetCommand, [preset]);

    public static byte[] CreateGetMicBands() => CreateRequest(GetMicBands);

    public static byte[] CreateSetMicBands(ReadOnlySpan<byte> bands)
    {
        if (bands.Length != TenBandCount)
        {
            throw new ArgumentException("Equalizer data must contain 10 bands.", nameof(bands));
        }

        return CreateRequest(SetMicBandsCommand, bands);
    }

    public static byte[] CreateGetMicMute() => CreateRequest(GetMicMute);

    public static byte[] CreateGetSidetone() => CreateRequest(GetSidetone);

    public static byte[] CreateSetSidetone(bool enabled) =>
        CreateRequest(SetSidetoneCommand, [enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateGetAnc() => CreateRequest(GetAnc);

    public static byte[] CreateSetAnc(RazerAncState state, byte level) =>
        CreateRequest(SetAncCommand, [(byte)state, level]);

    public static byte[] CreateGetWirelessConnectionStatus() =>
        CreateRequest(GetWirelessConnectionStatus);

    public static byte[] CreateSetMicMute(bool muted) =>
        CreateRequest(SetMicMuteCommand, [muted ? (byte)1 : (byte)0]);

    public static byte[] CreateRequest(
        ReadOnlySpan<byte> command,
        ReadOnlySpan<byte> data = default,
        byte transactionId = TransactionId,
        byte direction = 0x00)
    {
        if (command.Length != 3)
        {
            throw new ArgumentException(
                "An AudioValkyrie command must be a three-byte triplet.", nameof(command));
        }

        if (data.Length > ChecksumOffset - Payload)
            throw new ArgumentException("AudioValkyrie command and data exceed the report capacity.");

        var report = new byte[ReportLength];
        report[0] = ReportId;
        report[Size] = (byte)(command.Length + data.Length + 1);
        command.CopyTo(report.AsSpan(CommandOffset));
        data.CopyTo(report.AsSpan(Payload));
        Address(report, transactionId, direction);
        return report;
    }

    internal static void Address(Span<byte> report, byte transactionId, byte direction)
    {
        report[Transaction] = transactionId;
        report[Direction] = direction;
        report[ChecksumOffset] = Checksum(report);
    }

    public static bool IsSuccess(byte status) => status == StatusOk;

    public static bool IsResend(byte status) =>
        Retry.Contains(status);

    public static bool TryReadResponse(
        ReadOnlySpan<byte> report,
        ReadOnlySpan<byte> expectedHeader,
        out byte status,
        out byte[] data) =>
        TryReadResponse(report, expectedHeader, TransactionId, out status, out data);

    public static bool TryReadResponse(
        ReadOnlySpan<byte> report,
        ReadOnlySpan<byte> expectedHeader,
        byte transactionId,
        out byte status,
        out byte[] data)
    {
        status = 0;
        data = [];
        // Firmware may omit the reply length or CRC. Match the echoed opcode and
        // reply discriminator; the expected triplet supplies the payload length.
        if (report.Length < ReportLength || report[0] != ReportId || report[Transaction] != transactionId ||
            expectedHeader.Length < 3 || !report.Slice(CommandOffset, 2).SequenceEqual(expectedHeader[..2]) ||
            expectedHeader[2] > report.Length - Payload) return false;

        status = report[Status];
        data = report.Slice(Payload, expectedHeader[2]).ToArray();
        return true;
    }

    public static byte ReadEdition(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0];
    }

    public static byte ReadBatteryPercent(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return Math.Min(value[0], (byte)100);
    }

    public static bool ReadChargingStatus(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0] == 1;
    }

    public static byte ReadEqPreset(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0];
    }

    public static byte[] ReadEqBands(ReadOnlySpan<byte> value, bool withProfile)
    {
        if (!withProfile)
        {
            Require(value, TenBandCount);
            return value[..TenBandCount].ToArray();
        }

        Require(value, EqBandsWithProfileLength);
        return value[1..EqBandsWithProfileLength].ToArray();
    }

    public static byte ReadMicPreset(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0];
    }

    public static byte[] ReadMicBands(ReadOnlySpan<byte> value)
    {
        Require(value, TenBandCount);
        return value[..TenBandCount].ToArray();
    }

    public static bool ReadMicMute(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0] == 1;
    }

    public static bool ReadSidetone(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0] != 0;
    }

    public static (RazerAncState State, byte Level) ReadAnc(ReadOnlySpan<byte> value)
    {
        Require(value, 2);
        return ((RazerAncState)value[0], value[1]);
    }

    public static bool ReadWirelessConnectionStatus(ReadOnlySpan<byte> value) =>
        value.Length >= 1 && value[0] == 1;

    /// <summary>
    /// The bundles store an EQ level as sign-magnitude: -12 becomes 140 (128 + 12),
    /// while +12 stays 12. The service passes these bytes through unchanged.
    /// </summary>
    public static byte EncodeEqBandLevel(sbyte level) =>
        level < 0 ? (byte)(128 + Math.Abs((int)level)) : (byte)level;

    public static sbyte DecodeEqBandLevel(byte raw) =>
        raw > 128 ? (sbyte)(128 - raw) : (sbyte)raw;

    internal static byte Checksum(ReadOnlySpan<byte> report) => Xor.Calculate(report);

    private static void Require(ReadOnlySpan<byte> value, int length)
    {
        if (value.Length < length)
        {
            throw new InvalidDataException(
                $"AudioValkyrie response has {value.Length} data bytes; {length} required.");
        }
    }
}
