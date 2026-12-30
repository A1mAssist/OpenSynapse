using System.Collections.Frozen;
using Wire = OpenSynapse.Windows.Protocols.RazerMxicWire;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Razer's MXIC audio channel, used by the 2023 BlackShark V2 Pro (1532:0555)
/// and the Barracuda Pro identities (0539/053B, report id 1 / short envelope).
/// Requests are 64-byte output reports with a 50 41 sync word and a little-endian
/// payload length. Responses use 50 49 sync words and may carry several sub-responses.
/// </summary>
public static class RazerMxicHeadsetProtocol
{
    public const ushort ProductId = 0x0555;
    public const byte ReportId = 2;
    /// <summary>
    /// Mabel T1 (0539/053B) drops the two zero bytes before the 50 41 sync word and
    /// sends report id 1, so its command starts at 8 instead of 10. Its response
    /// replies carry a packet length at byte 2 and start the PI frame at byte 3.
    /// </summary>
    public static byte MabelT1ReportId => Wire.MabelId;
    public static int ReportLength => Wire.Length;
    public static byte StatusOk => Wire.Success;
    public static byte RazerCommand => Wire.AudioType;
    public static byte RemoteCommand => Wire.RemoteType;
    public const int TenBandCount = 10;

    public static readonly byte[] GetFirmware = Wire.Request("firmware");
    public static readonly byte[] FirmwareHeader = Wire.Header("firmware");

    public static readonly byte[] GetBattery = Wire.Request("battery");
    public static readonly byte[] BatteryHeader = Wire.Header("battery");

    public static readonly byte[] GetWirelessConnectionStatus = Wire.Request("wireless-connection-status");
    public static readonly byte[] WirelessConnectionStatusHeader = Wire.Header("wireless-connection-status");

    public static readonly byte[] GetCharging = Wire.Request("charging");
    public static readonly byte[] ChargingHeader = Wire.Header("charging");

    public static readonly byte[] GetEqPreset = Wire.Request("eq-preset");
    public static readonly byte[] EqPresetHeader = Wire.Header("eq-preset");
    public static readonly byte[] SetEqPresetCommand = Wire.Request("set-eq-preset");
    public static readonly byte[] SetEqPresetHeader = Wire.Header("set-eq-preset");

    // 0555 AudioMxicDevice: get/setSpeakerPresetEQGroup (standard=1, esports=2).
    public static readonly byte[] GetEqGroup = Wire.Request("eq-group");
    public static readonly byte[] EqGroupHeader = Wire.Header("eq-group");
    public static readonly byte[] SetEqGroupHeader = Wire.Header("set-eq-group");

    public static byte[] CreateSetEqGroup(byte group) => group is 1 or 2
        ? CreateRequest(Wire.Request("set-eq-group"), [group])
        : throw new ArgumentOutOfRangeException(nameof(group));

    public static readonly byte[] GetEqBands = Wire.Request("eq-bands");
    public static readonly byte[] EqBandsHeader = Wire.Header("eq-bands");
    public static readonly byte[] SetEqBandsCommand = Wire.Request("set-eq-bands");
    public static readonly byte[] SetEqBandsHeader = Wire.Header("set-eq-bands");

    public static readonly byte[] GetMicMute = Wire.Request("mic-mute");
    public static readonly byte[] MicMuteHeader = Wire.Header("mic-mute");
    public static readonly byte[] SetMicMuteCommand = Wire.Request("set-mic-mute");
    public static readonly byte[] SetMicMuteHeader = Wire.Header("set-mic-mute");

    // AudioMxicDevice: getSidetone [18,0,0], setSidetone [98,0,1].
    public static readonly byte[] GetSidetone = Wire.Request("sidetone");
    public static readonly byte[] SidetoneHeader = Wire.Header("sidetone");
    public static readonly byte[] SetSidetoneCommand = Wire.Request("set-sidetone");
    public static readonly byte[] SetSidetoneHeader = Wire.Header("set-sidetone");
    public static readonly byte[] GetSidetoneVolume = Wire.Request("sidetone-volume");
    public static readonly byte[] SidetoneVolumeHeader = Wire.Header("sidetone-volume");
    public static readonly byte[] SetSidetoneVolumeCommand = Wire.Request("set-sidetone-volume");
    public static readonly byte[] SetSidetoneVolumeHeader = Wire.Header("set-sidetone-volume");

    // getANCStatusAndLevel and setANCStatusAndLevel use a two-byte state/level payload.
    public static readonly byte[] GetAnc = Wire.Request("anc");
    public static readonly byte[] AncHeader = Wire.Header("anc");
    public static readonly byte[] SetAncCommand = Wire.Request("set-anc");
    public static readonly byte[] SetAncHeader = Wire.Header("set-anc");

    public static readonly byte[] GetAudioDnd = Wire.Request("audio-dnd");
    public static readonly byte[] AudioDndHeader = Wire.Header("audio-dnd");
    public static readonly byte[] SetAudioDndCommand = Wire.Request("set-audio-dnd");
    public static readonly byte[] SetAudioDndHeader = Wire.Header("set-audio-dnd");

    /// <summary>
    /// Products whose audio channel uses this 64-byte MXIC envelope. The
    /// Barracuda Pro/2.4 identities (0539, 053B, 0583, 0584) select AudioMxicDevice,
    /// whose legacy triplets are the ones below. The
    /// BlackShark V3 Xbox/PlayStation identities select AudioValkyrie, which uses a
    /// different 64-byte frame and is handled by <c>RazerValkyrieHeadsetService</c>.
    /// The Hammerhead V3 and BlackShark V3 X families use their own 0x18 dialects
    /// but share this envelope, so their IDs are still listed for transport dispatch.
    /// </summary>
    private static readonly FrozenSet<ushort> ProductIds = new ushort[]
    {
        ProductId,
        0x0539,
        0x053A,
        0x053B,
        0x053C,
        0x0583,
        0x0584,
        0x0A61,
        0x0A64,
        0x0A68,
        0x0A6C,
        0x0A81,
        0x0A54,
        0x0A5B,
        0x057C,
        0x057D,
        0x05B6,
        0x1021,
        0x1022,
        0x05AB,
        0x05AD,
        0x059F,
        0x05B9,
        0x05B3,
    }.ToFrozenSet();

    public static bool IsSupported(ushort productId) => ProductIds.Contains(productId);

    // 0584 (Barracuda 2.4) derives its own power state from getWirelessConnectionStatus,
    // so the reply is authoritative there. 0583 gets the same command from the
    // AudioMxicDevice base but hardcodes isPowerOn true, so it stays out. The MabelT1
    // (0539/053A/053B) and Class18/Protocol40 dialects use a different report envelope
    // and stay out until their reply is measured.
    private static readonly FrozenSet<ushort> WirelessConnectionStatusProductIds =
        new ushort[] { ProductId, 0x0584 }.ToFrozenSet();

    public static bool SupportsWirelessConnectionStatus(ushort productId) =>
        WirelessConnectionStatusProductIds.Contains(productId);

    // AudioMxicDevice proves sidetone in its bundle (get 18 00 00 -> header 18 01 01,
    // set 98 00 01 + state -> header 98 01 01) for the six Mxic64 identities, and
    // rzDevice25ValkyrieT3 exposes the same feature on class 0x18 source 3.
    private static readonly FrozenSet<ushort> SidetoneProductIds = new ushort[]
    {
        0x0539,
        0x053A,
        0x053B,
        0x053C,
        ProductId,
        0x0583,
        0x0584,
        0x057C,
        0x057D,
        0x05B6,
        0x05B3,
        0x0A54,
        0x0A5B,
        0x1021,
        0x1022,
    }.ToFrozenSet();

    // AudioMxicDevice's class carries ANC, but 0555's own bundle does not enable it:
    // no feature flag, no ANC strings, and it never answers 12 00 00. No other Mxic64
    // identity asks for it either, so the shared class alone is not evidence.
    private static readonly FrozenSet<ushort> AncProductIds = Array.Empty<ushort>().ToFrozenSet();

    public static bool SupportsSidetone(ushort productId) => SidetoneProductIds.Contains(productId);

    public static bool SupportsAnc(ushort productId) => AncProductIds.Contains(productId);

    private static readonly FrozenSet<ushort> MabelT1ProductIds = new ushort[]
    {
        0x0539,
        0x053A,
        0x053B,
        0x053C,
    }.ToFrozenSet();

    public static bool UsesMabelT1(ushort productId) => MabelT1ProductIds.Contains(productId);

    /// <summary>
    /// BillieT3H uses the class 0x18 controls in a Protocol40 feature envelope.
    /// </summary>
    private static readonly FrozenSet<ushort> Class18ProductIds = new ushort[]
    {
        0x059F,
    }.ToFrozenSet();

    public static bool UsesClass18Commands(ushort productId) => Class18ProductIds.Contains(productId);

    /// <summary>
    /// BlackShark V3 X identities (0A54, 1022) select rzDevice25ValkyrieT3: the same
    /// [dataSize, class, id] tuples on class 0x18, sent as 64-byte report id 7 instead
    /// of 2. Its EQ band getter only carries the two prefix bytes.
    /// </summary>
    private static readonly FrozenSet<ushort> ValkyrieT3ProductIds = new ushort[]
    {
        0x057C,
        0x057D,
        0x05B6,
        0x05B3,
        0x0A54,
        0x0A5B,
        0x1021,
        0x1022,
    }.ToFrozenSet();

    public static bool UsesValkyrieT3Commands(ushort productId) => ValkyrieT3ProductIds.Contains(productId);

    /// <summary>
    /// Razer Mako X (05AD) selects rzDeviceJolie. It uses the same 64-byte report-id-7
    /// feature channel as rzDevice25ValkyrieT3, but its ten-band setter carries the
    /// group and preset before the bands.
    /// </summary>
    private static readonly FrozenSet<ushort> JolietProductIds = new ushort[]
    {
        0x05AB,
        0x05AD,
    }.ToFrozenSet();

    public static bool UsesJolietCommands(ushort productId) => JolietProductIds.Contains(productId);

    // rzDevice40 constants: He=[2,24,128] Be=[4,24,0] [12,24,129] Ve=[12,24,1]
    // Ye=[2,24,132] Xe=[3,24,4]. TD={Speaker:1,Mic:2}. The Class18 devices read
    // and write the live profile 0; Joliet overrides that with profile 1 below.
    public static byte ValkyrieReportId => RazerValkyrieT3Protocol.ReportId;
    public static readonly byte[] EqPresetHeaderClass18 = Wire.Prefix("eq");
    public static readonly byte[] EqBandsHeaderClass18 = Wire.Prefix("eq");
    // BillieT3H reads and writes the microphone through profile 1.
    public static readonly byte[] MicMuteHeaderClass18 = Wire.Prefix("mic-control");
    public static readonly byte[] AudioDndRequestValkyrie = RazerValkyrieT3Protocol.Tuple("dnd");
    public static readonly byte[] AudioDndHeaderClass18 = Wire.Prefix("live");
    public static readonly byte[] SetAudioDndCommandValkyrie = RazerValkyrieT3Protocol.Tuple("set-dnd");

    public static byte[] CreateGetEqPresetClass18() =>
        RazerProtocol40HeadsetProtocol.CreateRequest("eq-preset", Wire.Prefix("eq"));

    public static byte[] CreateSetEqPresetClass18(byte preset) =>
        RazerProtocol40HeadsetProtocol.CreateRequest("set-eq-preset", [.. Wire.Prefix("preset"), preset]);

    public static byte[] CreateGetEqBandsClass18() =>
        RazerProtocol40HeadsetProtocol.CreateRequest("eq-bands-class18", Wire.Prefix("eq"));

    public static byte[] CreateSetEqBandsClass18(ReadOnlySpan<byte> bands)
    {
        RequireBands(bands);
        return RazerProtocol40HeadsetProtocol.CreateRequest("set-eq-bands", [.. Wire.Prefix("eq"), .. bands]);
    }

    public static byte[] CreateGetMicMuteClass18(byte reportId = ReportId) =>
        RazerProtocol40HeadsetProtocol.CreateRequest("mic-state-class18", Wire.Prefix("mic-control"));

    public static byte[] CreateSetMicMuteClass18(bool muted, byte reportId = ReportId) =>
        RazerProtocol40HeadsetProtocol.CreateRequest("set-mic-state", [.. Wire.Prefix("mic-control"), muted ? (byte)1 : (byte)0]);

    public static byte[] CreateGetAudioDnd(ushort productId) =>
        UsesValkyrieT3Commands(productId)
            ? RazerValkyrieT3Protocol.Create("dnd", Wire.Prefix("live"))
            : UsesClass18Commands(productId)
                ? RazerProtocol40HeadsetProtocol.CreateRequest("dnd", Wire.Prefix("live"))
                : CreateRequest(
                    GetAudioDnd,
                    reportId: UsesMabelT1(productId) ? MabelT1ReportId : ReportId);

    public static byte[] CreateSetAudioDnd(ushort productId, bool enabled)
    {
        var state = enabled ? (byte)1 : (byte)0;
        return UsesValkyrieT3Commands(productId)
            ? RazerValkyrieT3Protocol.Create("set-dnd", [.. Wire.Prefix("live"), state])
            : UsesClass18Commands(productId)
                ? RazerProtocol40HeadsetProtocol.CreateRequest("set-dnd", [.. Wire.Prefix("live"), state])
                : CreateRequest(
                    SetAudioDndCommand,
                    [state],
                    UsesMabelT1(productId) ? MabelT1ReportId : ReportId);
    }

    public static byte[] CreateGetSidetone(ushort productId) =>
        UsesValkyrieT3Commands(productId)
            ? RazerValkyrieT3Protocol.Create("mic-state", Wire.Prefix("sidetone"))
            : CreateRequest(
                GetSidetone,
                reportId: UsesMabelT1(productId) ? MabelT1ReportId : ReportId);

    public static byte[] CreateSetSidetone(ushort productId, bool enabled)
    {
        var state = enabled ? (byte)1 : (byte)0;
        return UsesValkyrieT3Commands(productId)
            ? RazerValkyrieT3Protocol.Create("set-mic-state", [.. Wire.Prefix("sidetone"), state])
            : CreateRequest(
                SetSidetoneCommand,
                [state],
                UsesMabelT1(productId) ? MabelT1ReportId : ReportId);
    }

    public static byte[] CreateGetSidetoneVolume(ushort productId) =>
        CreateRequest(
            GetSidetoneVolume,
            reportId: UsesMabelT1(productId) ? MabelT1ReportId : ReportId);

    public static byte[] CreateSetSidetoneVolume(ushort productId, byte percent) =>
        CreateRequest(
            SetSidetoneVolumeCommand,
            [SidetonePercentToRaw(percent)],
            UsesMabelT1(productId) ? MabelT1ReportId : ReportId);

    // AudioMxicDevice rounds up on read and down on write, so 70% is raw 10 and
    // reads back as 67%.
    public static byte ReadSidetonePercent(ReadOnlySpan<byte> value) =>
        value.Length >= 1 && value[0] <= Wire.SidetoneMax
            ? (byte)Math.Ceiling(value[0] * 100d / Wire.SidetoneMax)
            : throw new InvalidDataException(
                "MXIC sidetone volume response is missing a level in 0..15.");

    public static byte SidetonePercentToRaw(byte percent) =>
        (byte)(Math.Clamp(percent, (byte)0, (byte)100) / 100d * Wire.SidetoneMax);

    // rzDevice25ValkyrieT3: S=[2,24,128] A=[4,24,0] U=[2,24,129] E=[12,24,1]. The second
    // payload byte is the preset group (0/1, validated by setPresetEQIndex), not a source.
    public static readonly byte[] EqHeaderValkyrie = Wire.Prefix("eq");
    public static readonly byte[] SidetoneHeaderValkyrie = Wire.Prefix("sidetone");

    public static byte[] CreateGetEqPresetValkyrie() =>
        RazerValkyrieT3Protocol.Create("eq-preset", Wire.Prefix("eq"));

    public static byte[] CreateSetEqPresetValkyrie(byte preset) =>
        RazerValkyrieT3Protocol.Create("set-eq-preset", [.. Wire.Prefix("preset"), preset]);

    public static byte[] CreateGetEqBandsValkyrie() =>
        RazerValkyrieT3Protocol.Create("eq-bands", Wire.Prefix("eq"));

    public static byte[] CreateSetEqBandsValkyrie(ReadOnlySpan<byte> bands)
    {
        RequireBands(bands);
        return RazerValkyrieT3Protocol.Create("set-eq-bands", [.. Wire.Prefix("eq"), .. bands]);
    }

    // Joliet reads EQ with [profile, 0] and receives [profile, speaker]. Its
    // setter carries the group and preset before the bands. Bass stays on profile 0.
    public static readonly byte[] JolietBassHeader = Wire.Prefix("live");
    public static readonly byte[] EqPresetHeaderJoliet = Wire.Prefix("joliet-eq");
    public static readonly byte[] EqBandsHeaderJoliet = Wire.Prefix("joliet-eq");

    public static byte[] CreateGetEqPresetJoliet() =>
        RazerValkyrieT3Protocol.Create("eq-preset", Wire.Prefix("joliet-read"));

    public static byte[] CreateSetEqPresetJoliet(byte preset) =>
        RazerValkyrieT3Protocol.Create("set-eq-preset", [.. Wire.Prefix("joliet-preset"), preset]);

    public static byte[] CreateGetEqBandsJoliet() =>
        RazerValkyrieT3Protocol.Create("joliet-bands", Wire.Prefix("joliet-read"));

    public static byte[] CreateSetEqBandsJoliet(byte preset, ReadOnlySpan<byte> bands)
    {
        RequireBands(bands);
        return RazerValkyrieT3Protocol.Create("set-joliet-bands", [.. Wire.Prefix("joliet-preset"), preset, .. bands]);
    }

    public static byte[] CreateGetBassJoliet() =>
        RazerValkyrieT3Protocol.Create("bass", Wire.Prefix("live"));

    public static byte[] CreateSetBassJoliet(byte level)
    {
        if (level > 100) throw new ArgumentOutOfRangeException(nameof(level));
        return RazerValkyrieT3Protocol.Create("set-bass", [.. Wire.Prefix("live"), level]);
    }

    public static byte ReadBass(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0];
    }

    /// <summary>The class 0x18 EQ-preset reply carries [profile, source, group, preset].</summary>
    public static byte ReadEqPresetClass18(ReadOnlySpan<byte> value)
    {
        Require(value, 2);
        return value[1];
    }

    public static byte[] CreateRemoteMode(bool enabled, byte reportId = ReportId) =>
        Wire.Encode(reportId, RemoteCommand, [Wire.RemoteCommand], [enabled ? (byte)1 : (byte)0]);

    public static byte[] CreateRequest(
        ReadOnlySpan<byte> command,
        ReadOnlySpan<byte> data = default,
        byte reportId = ReportId)
    {
        if (command.IsEmpty)
        {
            throw new ArgumentException("An MXIC command is required.", nameof(command));
        }

        return Wire.Encode(reportId, RazerCommand, command, data);
    }

    public static byte[] CreateSetEqPreset(byte preset, byte reportId = ReportId) =>
        CreateRequest(SetEqPresetCommand, [preset], reportId);

    public static byte[] CreateSetEqBands(ReadOnlySpan<byte> bands, byte reportId = ReportId)
    {
        RequireBands(bands);
        return CreateRequest(SetEqBandsCommand, bands, reportId);
    }

    public static byte[] CreateSetMicMute(bool muted, byte reportId = ReportId) =>
        CreateRequest(SetMicMuteCommand, [muted ? (byte)1 : (byte)0], reportId);

    public static bool TryReadValue(
        ReadOnlySpan<byte> report,
        ReadOnlySpan<byte> expectedHeader,
        out byte[] value) =>
        TryReadValue(report, ReportId, expectedHeader, out value);

    public static bool TryReadValue(
        ReadOnlySpan<byte> report,
        byte reportId,
        ReadOnlySpan<byte> expectedHeader,
        out byte[] value)
    {
        if (!report.IsEmpty && report[0] == StatusOk) report = report[1..];
        return Wire.TryRead(report, reportId, expectedHeader, out value, out var remaining) && remaining == 0;
    }

    internal static bool TryReadMabelT1Value(
        ReadOnlySpan<byte> report, ReadOnlySpan<byte> expectedHeader,
        out byte[] value, out int remaining) =>
        Wire.TryRead(report, MabelT1ReportId, expectedHeader, out value, out remaining);

    public static Version ReadFirmware(ReadOnlySpan<byte> value)
    {
        Require(value, 4);
        return new Version(value[0], value[1], value[2], value[3]);
    }

    public static byte ReadBatteryPercent(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        if (value[0] > 100)
        {
            throw new InvalidDataException(
                $"MXIC battery level {value[0]} is outside 0..100.");
        }

        return value[0];
    }

    public static bool ReadChargingStatus(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0] == 1;
    }

    public static bool ReadWirelessConnectionStatus(ReadOnlySpan<byte> value) =>
        value.Length >= 1 && value[0] == 1;

    public static byte ReadEqPreset(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0];
    }

    public static byte[] ReadEqBands(ReadOnlySpan<byte> value)
    {
        Require(value, TenBandCount);
        return value[..TenBandCount].ToArray();
    }

    public static bool ReadMicMute(ReadOnlySpan<byte> value)
    {
        Require(value, 1);
        return value[0] == 1;
    }

    public static bool ReadAudioDnd(ushort productId, ReadOnlySpan<byte> value)
    {
        // The class 0x18 reply is [profile, state]; transports that strip the
        // profile byte hand back only the state.
        if (UsesClass18Commands(productId) || UsesValkyrieT3Commands(productId))
        {
            Require(value, 1);
            return value.Length >= 2 ? value[1] == 1 : value[0] == 1;
        }

        Require(value, 1);
        return value[0] == 1;
    }

    private static void RequireBands(ReadOnlySpan<byte> bands)
    {
        if (bands.Length != TenBandCount)
            throw new ArgumentException("Equalizer data must contain 10 bands.", nameof(bands));
    }

    private static void Require(ReadOnlySpan<byte> value, int length)
    {
        if (value.Length < length)
        {
            throw new InvalidDataException(
                $"MXIC response has {value.Length} data bytes; {length} required.");
        }
    }
}
