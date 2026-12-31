using System.Buffers.Binary;
using System.Text;
using Compressor = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire.Compressor;
using Eq = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire.Eq;
using Wire = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire;

namespace OpenSynapse.Windows.Protocols;

public enum RazerAudioSource : byte
{
    None = 0,
    Spdif = 1,
    Aux = 2,
    Bluetooth = 3,
    Usb = 4,
}

public enum RazerAncState : byte
{
    Off = 0,
    On = 1,
    Ambient = 80,
}

/// <summary>One 08:9A parametric EQ record; gain is signed tenths of a decibel and Q is tenths.</summary>
public readonly record struct RazerParametricEqBand(
    byte Profile,
    byte Direction,
    byte Index,
    byte BandStatus,
    ushort Frequency,
    sbyte GainTenths,
    byte QFactorTenths,
    byte FilterType)
{
    public bool Enabled => BandStatus == 1;
}

/// <summary>One 08:9D compressor setting; db is zero or negative and ratio is tenths.</summary>
public readonly record struct RazerMicCompressor(
    byte Profile,
    byte Mode,
    sbyte Db,
    ushort RatioTenths,
    ushort AttackTime,
    ushort ReleaseTime)
{
    public bool Enabled => Mode != 0;
}

public enum RazerMicReverbRoomMode : byte
{
    Small = 0,
    Medium = 1,
    Large = 2,
    Plate = 3,
}

/// <summary>
/// Razer's protocol 25 audio commands. The middleware builds them as the same 90-byte
/// RazerHid envelope used by every other feature-report device: data size at 5, class at 6,
/// command at 7, arguments at 8, XOR checksum at 88 over bytes 2..87. This class emits the
/// 91-byte Windows report (report id prefix) and reads arguments from
/// <see cref="RazerFeatureReport.ArgumentsOffset"/>.
/// </summary>
public static partial class RazerHeadsetAudioProtocol
{
    public const byte ReadProfile = 0x00;
    public const byte WriteProfile = 0x00;
    public static byte MicReturnSwitchSize => Wire.Command("mic-return").Size;
    public const int TenBandCount = 10;
    public const int EightBandCount = 8;
    public const int ParametricEqBandCount = 10;
    public static int ParametricEqSettingSize => Wire.Command("peq").Size;
    public static int ParametricEqStatusSize => Wire.Command("peq-status").Size;
    public const int ParametricEqStatusCount = 10;
    public static int SeirenHpfStateSize => Wire.Command("seiren-hpf").Size;
    public static int MicCompressorSize => Wire.Command("compressor").Size;
    public static int MicReverbSize => Wire.Command("reverb").Size;
    public const byte MicDeEsserMax = 100;
    public const byte MicReverbIntensityMax = 100;
    public const sbyte MicLimiterMinDb = -60;
    public static int DolbyStateSize => Wire.Command("dolby").Size;
    public const byte AudioPromptAll = 0xFF;

    /// <summary>Audio-input control source id the middleware uses for AI noise suppression.</summary>
    public const byte NoiseSuppressionSource = 3;

    /// <summary>AI noise suppression is an amount, not a switch; 100 is full strength.</summary>
    public const byte NoiseSuppressionFullAmount = 100;

    public static readonly IReadOnlyList<int> TenBandFrequencies =
        [31, 63, 125, 250, 500, 1_000, 2_000, 4_000, 8_000, 16_000];

    public static readonly IReadOnlyList<int> EightBandFrequencies =
        [31, 63, 125, 250, 500, 1_000, 2_000, 4_000];

    public static byte[] GetFirmware(byte transactionId) =>
        Create(transactionId, "firmware");

    public static byte[] GetSerialNumber(byte transactionId) =>
        Create(transactionId, "serial");

    public static byte[] GetBatteryLevel(byte transactionId) =>
        Create(transactionId, "battery");

    public static byte[] GetChargingStatus(byte transactionId) =>
        Create(transactionId, "charging");

    public static byte[] GetEqPreset(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "eq-preset", profile);

    public static byte[] SetEqPreset(byte transactionId, byte preset, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-eq-preset", profile, preset);

    public static byte[] GetEqBands(byte transactionId, bool tenBand = true, byte profile = ReadProfile) =>
        Wire.ArrayRequest(transactionId, tenBand ? "eq-10-band" : "eq-8-band", profile);

    public static byte[] SetEqBands(
        byte transactionId,
        ReadOnlySpan<byte> bands,
        byte profile = WriteProfile)
    {
        if (bands.Length is not (TenBandCount or EightBandCount))
        {
            throw new ArgumentException("Equalizer data must contain 10 or 8 bands.", nameof(bands));
        }

        return Wire.ArrayRequest(transactionId, bands.Length == TenBandCount ? "set-eq-10-band" : "set-eq-8-band", profile, bands);
    }

    // The middleware allocates nine bytes for this read but seeds only the selector.
    public static byte[] GetParametricEqSetting(
        byte transactionId,
        byte band,
        byte direction = 0x00,
        byte profile = ReadProfile)
    {
        var data = new byte[ParametricEqSettingSize];
        data[Eq.Profile] = profile;
        data[Eq.Direction] = direction;
        data[Eq.Index] = band;
        return RazerFeatureReport.CreateRequest(transactionId, Wire.Command("peq"), data);
    }

    public static byte[] SetParametricEqSetting(byte transactionId, RazerParametricEqBand band)
    {
        var data = new byte[ParametricEqSettingSize];
        data[Eq.Profile] = band.Profile;
        data[Eq.Direction] = band.Direction;
        data[Eq.Index] = band.Index;
        data[Eq.Status] = band.BandStatus;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(Eq.Frequency), band.Frequency);
        data[Eq.Gain] = unchecked((byte)band.GainTenths);
        data[Eq.Q] = band.QFactorTenths;
        data[Eq.Filter] = band.FilterType;
        return RazerFeatureReport.CreateRequest(transactionId, Wire.Command("set-peq"), data);
    }

    public static byte[] GetParametricEqStatus(byte transactionId, byte profile = ReadProfile) =>
        Wire.ArrayRequest(transactionId, "peq-status", profile);

    public static byte[] SetParametricEqStatus(
        byte transactionId,
        byte profile,
        ReadOnlySpan<byte> statuses)
    {
        if (statuses.Length != ParametricEqStatusCount)
        {
            throw new ArgumentException(
                $"Parametric EQ status requires {ParametricEqStatusCount} bytes.",
                nameof(statuses));
        }

        return Wire.ArrayRequest(transactionId, "set-peq-status", profile, statuses);
    }

    // Seiren V3 Pro exposes HPF separately from the Feature91 microphone HPF path.
    public static byte[] GetSeirenHighPassFilter(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "seiren-hpf", profile);

    public static byte[] SetSeirenHighPassFilter(
        byte transactionId,
        byte profile,
        byte state)
    {
        if (state > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(state), "Seiren HPF state must be 0..5.");
        }

        return Wire.ScalarRequest(transactionId, "set-seiren-hpf", profile, state);
    }

    // The middleware allocates the full nine-byte compressor payload for reads and seeds the profile.
    public static byte[] GetMicCompressor(byte transactionId, byte profile = ReadProfile)
    {
        var data = new byte[MicCompressorSize];
        data[Compressor.Profile] = profile;
        return RazerFeatureReport.CreateRequest(transactionId, Wire.Command("compressor"), data);
    }

    public static byte[] SetMicCompressor(byte transactionId, RazerMicCompressor compressor)
    {
        if (compressor.Db > 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(compressor), "Razer mic compressor db must be zero or negative.");
        }

        var data = new byte[MicCompressorSize];
        data[Compressor.Profile] = compressor.Profile;
        data[Compressor.Mode] = compressor.Mode;
        data[Compressor.Db] = unchecked((byte)compressor.Db);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(Compressor.Ratio), compressor.RatioTenths);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(Compressor.Attack), compressor.AttackTime);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(Compressor.Release), compressor.ReleaseTime);
        return RazerFeatureReport.CreateRequest(transactionId, Wire.Command("set-compressor"), data);
    }

    public static byte[] GetMicDeEsser(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "de-esser", profile);

    public static byte[] SetMicDeEsser(byte transactionId, byte value, byte profile = WriteProfile)
    {
        if (value > MicDeEsserMax)
        {
            throw new ArgumentOutOfRangeException(
                nameof(value), $"Razer mic de-esser value must be between 0 and {MicDeEsserMax}.");
        }

        return Wire.ScalarRequest(transactionId, "set-de-esser", profile, value);
    }

    public static byte[] GetMicReverb(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "reverb", profile);

    public static byte[] SetMicReverb(
        byte transactionId,
        RazerMicReverbRoomMode roomMode,
        byte intensity,
        byte profile = WriteProfile)
    {
        if (!Enum.IsDefined(roomMode))
        {
            throw new ArgumentOutOfRangeException(nameof(roomMode));
        }

        if (intensity > MicReverbIntensityMax)
        {
            throw new ArgumentOutOfRangeException(
                nameof(intensity), $"Razer mic reverb intensity must be between 0 and {MicReverbIntensityMax}.");
        }

        return Wire.ScalarRequest(transactionId, "set-reverb", profile, (byte)roomMode, intensity);
    }

    public static byte[] GetMicLimiter(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "limiter", profile);

    public static byte[] SetMicLimiter(
        byte transactionId,
        sbyte thresholdDb,
        byte profile = WriteProfile)
    {
        if (thresholdDb is < MicLimiterMinDb or > 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(thresholdDb), $"Razer mic limiter threshold must be between {MicLimiterMinDb} and 0 dB.");
        }

        return Wire.ScalarRequest(transactionId, "set-limiter", profile, unchecked((byte)thresholdDb));
    }

    public static byte[] GetMicReturnSwitch(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "mic-return", profile);

    /// <summary>
    /// Return switch is the middleware's mic monitoring (sidetone) path: 0 passes the mic
    /// ADC straight through, 1 routes it back through the return channel.
    /// </summary>
    public static byte[] SetMicReturnSwitch(byte transactionId, bool enabled, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-mic-return", profile, enabled ? (byte)0x01 : (byte)0x00);

    public static bool ReadMicReturnSwitch(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, MicReturnSwitchSize);
        return data[Wire.Value] != 0;
    }

    public static byte[] GetBass(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "bass", profile);

    public static byte[] SetBass(byte transactionId, byte level, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-bass", profile, level);

    public static byte[] GetMicMute(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "mic-mute", profile);

    public static byte[] SetMicMute(byte transactionId, bool mute, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-mic-mute", profile, mute ? (byte)1 : (byte)0);

    public static byte[] GetMicVolume(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "mic-volume", profile);

    public static byte[] SetMicVolume(byte transactionId, byte volume, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-mic-volume", profile, volume);

    public static byte[] GetAudioSource(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "audio-source", profile);

    public static byte[] SetAudioSource(byte transactionId, RazerAudioSource source, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-audio-source", profile, (byte)source);

    public static byte[] GetNoiseSuppression(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "noise-amount", profile);

    // The switch lives on the audio-input control command; 08:1C only carries the amount.
    public static byte[] GetAudioInputControlState(
        byte transactionId,
        byte sourceId = NoiseSuppressionSource,
        byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "audio-input-control", profile, sourceId);

    public static byte[] SetAudioInputControlState(
        byte transactionId,
        bool enabled,
        byte sourceId = NoiseSuppressionSource,
        byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-audio-input-control", profile, sourceId, enabled ? (byte)1 : (byte)0);

    public static byte[] SetNoiseSuppression(byte transactionId, bool enabled, byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-noise-amount", profile,
            enabled ? NoiseSuppressionFullAmount : (byte)0);

    // The middleware declares one argument byte for this read but the firmware answers with
    // profileId, state and level.
    public static byte[] GetAnc(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "anc", profile);

    public static byte[] SetAnc(
        byte transactionId,
        RazerAncState state,
        byte level,
        byte profile = WriteProfile) =>
        Wire.ScalarRequest(transactionId, "set-anc", profile, (byte)state, level);

    // The family's device handlers write 24:05; the shared rzDevice25 table's 24:15 is
    // not referenced by those handlers.
    public static byte[] GetAudioDnd(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "dnd", profile);

    public static byte[] SetAudioDnd(
        byte transactionId,
        byte state,
        byte profile = WriteProfile)
    {
        RequireOnOff(state, nameof(state));
        return Wire.ScalarRequest(transactionId, "set-dnd", profile, state);
    }

    // Prompt index 255 addresses every prompt; responses carry profile, index and state.
    public static byte[] GetAudioVoicePrompts(
        byte transactionId,
        byte promptIndex = AudioPromptAll,
        byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "voice-prompt", profile, promptIndex);

    public static byte[] SetAudioVoicePrompts(
        byte transactionId,
        byte state,
        byte promptIndex = AudioPromptAll,
        byte profile = WriteProfile)
    {
        RequireOnOff(state, nameof(state));
        return Wire.ScalarRequest(transactionId, "set-voice-prompt", profile, promptIndex, state);
    }

    public static byte[] GetAudioAutoPause(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "auto-pause", profile);

    public static byte[] SetAudioAutoPause(
        byte transactionId,
        byte state,
        byte profile = WriteProfile)
    {
        RequireOnOff(state, nameof(state));
        return Wire.ScalarRequest(transactionId, "set-auto-pause", profile, state);
    }

    // The handler allocates two bytes for this read but seeds only the profile.
    public static byte[] GetAudioGestureControl(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "gesture", profile);

    public static byte[] SetAudioGestureControl(
        byte transactionId,
        byte state,
        byte profile = WriteProfile)
    {
        RequireOnOff(state, nameof(state));
        return Wire.ScalarRequest(transactionId, "set-gesture", profile, state);
    }

    // The handler allocates the full eleven-byte Dolby payload and seeds two bytes.
    public static byte[] GetDolbyState(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "dolby", profile);

    public static byte[] SetDolbyState(
        byte transactionId,
        byte state,
        byte profile = WriteProfile)
    {
        RequireOnOff(state, nameof(state));
        return Wire.ScalarRequest(transactionId, "set-dolby", profile, state);
    }

    public static byte[] GetEqNightMode(byte transactionId, byte profile = ReadProfile) =>
        Wire.ScalarRequest(transactionId, "night-mode", profile);

    public static byte[] SetEqNightMode(
        byte transactionId,
        byte state,
        byte profile = WriteProfile)
    {
        RequireOnOff(state, nameof(state));
        return Wire.ScalarRequest(transactionId, "set-night-mode", profile, state);
    }

    public static Version ReadFirmware(ReadOnlySpan<byte> response)
    {
        var data = Available(response, Math.Max(Wire.Major, Wire.Minor) + 1);
        return new Version(data[Wire.Major], data[Wire.Minor]);
    }

    public static string ReadSerialNumber(ReadOnlySpan<byte> response)
    {
        var data = Available(response, Wire.SerialStart);
        var length = Math.Min(data[Wire.SerialLength], Math.Min(data.Length - Wire.SerialStart, Wire.SerialCapacity));
        return Encoding.ASCII.GetString(data.Slice(Wire.SerialStart, length)).TrimEnd('\0');
    }

    public static byte ReadBatteryPercent(ReadOnlySpan<byte> response) =>
        (byte)(Available(response, Wire.Battery + 1)[Wire.Battery] * 100 / 255);

    public static bool ReadChargingStatus(ReadOnlySpan<byte> response) => Available(response, Wire.Battery + 1)[Wire.Battery] != 0;

    public static byte ReadEqPreset(ReadOnlySpan<byte> response) => ReadValue(response);

    public static byte[] ReadEqBands(ReadOnlySpan<byte> response, bool tenBand)
    {
        var expected = tenBand ? TenBandCount : EightBandCount;
        return Available(response, Wire.First + expected).Slice(Wire.First, expected).ToArray();
    }

    public static RazerParametricEqBand ReadParametricEqSetting(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, ParametricEqSettingSize);
        return new(data[Eq.Profile], data[Eq.Direction], data[Eq.Index], data[Eq.Status],
            BinaryPrimitives.ReadUInt16BigEndian(data[Eq.Frequency..]), unchecked((sbyte)data[Eq.Gain]),
            data[Eq.Q], data[Eq.Filter]);
    }

    public static (byte Profile, byte[] Statuses) ReadParametricEqStatus(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, ParametricEqStatusSize);
        return (data[Wire.ArrayProfile], data.Slice(Wire.First, ParametricEqStatusCount).ToArray());
    }

    public static (byte Profile, byte State) ReadSeirenHighPassFilter(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, SeirenHpfStateSize);
        return (data[Wire.Profile], data[Wire.Value]);
    }

    public static byte ReadBass(ReadOnlySpan<byte> response) => ReadValue(response);
    public static bool ReadMicMute(ReadOnlySpan<byte> response) => ReadOnOff(response);
    public static byte ReadMicVolume(ReadOnlySpan<byte> response) => ReadValue(response);
    public static RazerAudioSource ReadAudioSource(ReadOnlySpan<byte> response) => (RazerAudioSource)ReadValue(response);
    public static bool ReadNoiseSuppression(ReadOnlySpan<byte> response) => ReadOnOff(response);

    public static RazerMicCompressor ReadMicCompressor(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, MicCompressorSize);
        return new(data[Compressor.Profile], data[Compressor.Mode], unchecked((sbyte)data[Compressor.Db]),
            BinaryPrimitives.ReadUInt16BigEndian(data[Compressor.Ratio..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[Compressor.Attack..]),
            BinaryPrimitives.ReadUInt16BigEndian(data[Compressor.Release..]));
    }

    public static byte ReadMicDeEsser(ReadOnlySpan<byte> response) => ReadValue(response);

    public static (RazerMicReverbRoomMode RoomMode, byte Intensity) ReadMicReverb(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response, MicReverbSize);
        return ((RazerMicReverbRoomMode)data[Wire.Value], data[Wire.Extra]);
    }

    public static sbyte ReadMicLimiter(ReadOnlySpan<byte> response) => unchecked((sbyte)ReadValue(response));
    public static bool ReadAudioInputControlState(ReadOnlySpan<byte> response) => Available(response, Wire.Extra + 1)[Wire.Extra] != 0;

    public static (RazerAncState State, byte Level) ReadAnc(ReadOnlySpan<byte> response)
    {
        var data = Available(response, Wire.Extra + 1);
        return ((RazerAncState)data[Wire.Value], data[Wire.Extra]);
    }

    public static bool ReadAudioDnd(ReadOnlySpan<byte> response) => ReadOnOff(response);

    public static (byte PromptIndex, bool Enabled) ReadAudioVoicePrompts(ReadOnlySpan<byte> response)
    {
        var data = Available(response, Wire.Extra + 1);
        return (data[Wire.Value], data[Wire.Extra] != 0);
    }

    public static bool ReadAudioAutoPause(ReadOnlySpan<byte> response) => ReadOnOff(response);
    public static bool ReadAudioGestureControl(ReadOnlySpan<byte> response) => ReadOnOff(response);
    public static bool ReadDolbyState(ReadOnlySpan<byte> response) => ReadOnOff(response);
    public static bool ReadEqNightMode(ReadOnlySpan<byte> response) => ReadOnOff(response);

    private static byte[] Create(byte transactionId, string command) =>
        RazerProtocol25FeatureProtocol.CreateCommand(transactionId, command);

    // Some 91-byte devices keep the request's shorter size in their replies (ANC, DND).
    // The compact transports expose only their declared bytes. Fixed records also check the 91-byte size below.
    internal static ReadOnlySpan<byte> GetArguments(ReadOnlySpan<byte> response)
    {
        if (response.Length == RazerFeatureReport.Length)
            return response[RazerFeatureReport.ArgumentsOffset..];

        if (RazerProtocol25FeatureProtocol.TryReadPayload(response, out var payload)) return payload;

        throw new InvalidDataException(RazerProtocol25FeatureProtocol.AcceptsLength(response.Length)
            ? "Protocol-25 audio response declares too many data bytes."
            : $"Razer audio reports must be 64, 65 or {RazerFeatureReport.Length} bytes; got {response.Length}.");
    }

    private static ReadOnlySpan<byte> Available(ReadOnlySpan<byte> response, int minimum)
    {
        var data = GetArguments(response);
        if (data.Length < minimum)
            throw new InvalidDataException($"Razer response has {data.Length} data bytes; {minimum} required.");
        return data;
    }

    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response, int minimum)
    {
        var data = Available(response, minimum);
        if (response.Length == RazerFeatureReport.Length && response[RazerFeatureReport.DataSizeOffset] < minimum)
        {
            throw new InvalidDataException(
                $"Razer response declares {response[RazerFeatureReport.DataSizeOffset]} data bytes; {minimum} required.");
        }

        return data;
    }

    private static byte ReadValue(ReadOnlySpan<byte> response) => Available(response, Wire.Value + 1)[Wire.Value];
    private static bool ReadOnOff(ReadOnlySpan<byte> response) => ReadValue(response) != 0;

    private static void RequireOnOff(byte value, string paramName)
    {
        if (value > 1)
        {
            throw new ArgumentOutOfRangeException(paramName, "Razer audio switches accept 0 or 1.");
        }
    }
}
