using OpenSynapse.Core.DevicePacks;
using AudioWire = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire;

namespace OpenSynapse.Windows.Protocols;

internal sealed record RazerSpeakerState(
    int? Volume,
    bool? Muted,
    int? Bass,
    int? EqPreset,
    int? InputSource,
    int? OutputSource,
    int? MicVolume,
    bool? MicMuted,
    string? Error)
{
    internal IReadOnlyList<int>? EqBands { get; init; }
    internal bool? Dolby { get; init; }
}

/// <summary>
/// Class 0x08 audio controls shared by Soma Chroma (0F64) and the Nommo Chroma/Pro
/// families (0517/0518). The two-byte command pair is [profileId, value]; the 65-byte
/// devices keep the same command table on the shorter report.
/// </summary>
internal static class RazerSpeakerAccessoryProtocol
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-speakers")
        .Object("nommo", "pro", "shortReport", "profile", "customPreset", "commands");
    private static readonly HidCommandSet Commands = new(Data["commands"]);
    internal static readonly ushort Nommo = Data["nommo"].HexId(), Pro = Data["pro"].HexId(), ShortReport = Data["shortReport"].HexId();
    internal static readonly byte Profile = Data["profile"].Byte(), CustomPreset = Data["customPreset"].Byte();
    internal static readonly HidFeatureCommand GetVolume = Commands["volume"], SetVolume = Commands["set-volume"],
        GetMute = Commands["mute"], SetMute = Commands["set-mute"],
        GetBass = AudioWire.Command("bass"), SetBass = AudioWire.Command("set-bass"),
        GetEqPreset = AudioWire.Command("eq-preset"), SetEqPreset = AudioWire.Command("set-eq-preset"),
        GetEqSetting = AudioWire.Command("eq-8-band"), SetEqSetting = AudioWire.Command("set-eq-10-band"),
        GetInputSource = AudioWire.Command("audio-source"), SetInputSource = AudioWire.Command("set-audio-source"),
        GetOutputSource = AudioWire.Command("audio-output-source"), SetOutputSource = Commands["set-audio-output-source"],
        GetMicVolume = AudioWire.Command("mic-volume"), SetMicVolume = AudioWire.Command("set-mic-volume"),
        GetMicMute = AudioWire.Command("mic-mute"), SetMicMute = AudioWire.Command("set-mic-mute"),
        GetDolby = AudioWire.Command("dolby"), SetDolby = AudioWire.Command("set-dolby");
    internal static readonly int ProBands = GetEqSetting.Size - AudioWire.First;

    internal static byte[] Scalar(HidFeatureCommand command, int value = 0)
    {
        var data = new byte[command.Size];
        data[AudioWire.Profile] = Profile;
        data[AudioWire.Value] = checked((byte)value);
        return data;
    }

    internal static byte[] EqPayload(IReadOnlyList<int> bands)
    {
        if (bands.Count < 1 || bands.Count > SetEqSetting.Size - AudioWire.First)
            throw new ArgumentOutOfRangeException(nameof(bands));
        var payload = new byte[AudioWire.First + bands.Count];
        payload[AudioWire.ArrayProfile] = Profile;
        for (var index = 0; index < bands.Count; index++)
            payload[AudioWire.First + index] = checked((byte)bands[index]);
        return payload;
    }

    internal static int ReadScalar(byte[] response)
    {
        var data = RazerAccessoryProtocol.Arguments(response);
        if (data.Length == 0) throw new InvalidDataException("Speaker scalar response is empty.");
        return data.Length == 1 ? data[0] : data[AudioWire.Value];
    }

    internal static bool ReadBool(byte[] response) => ReadScalar(response) != 0;
}
