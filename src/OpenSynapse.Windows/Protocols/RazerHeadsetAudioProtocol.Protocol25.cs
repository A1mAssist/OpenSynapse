namespace OpenSynapse.Windows.Protocols;

public enum RazerAudioOutputSource : byte
{
    Soundbar = 0,
    Headset = 1,
}

public readonly record struct RazerAudioIoStatus(
    bool Headphone,
    bool Usb,
    bool AuxIn,
    bool? SpdifIn,
    bool? Bluetooth);

public static partial class RazerHeadsetAudioProtocol
{
    // The 0548 bundle stores and applies audioOutputSource against profile 1,
    // independently of the spatial mode fields which write profile 0.
    public const byte AudioOutputSourceProfile = 0x01;

    public static byte[] GetEdition(byte transactionId) =>
        Create(transactionId, "edition");

    public static byte[] GetSpatialMode(byte transactionId) =>
        Create(transactionId, "spatial-mode", ReadProfile);

    public static byte[] SetSpatialMode(byte transactionId, byte mode)
    {
        if (mode > 3) throw new ArgumentOutOfRangeException(nameof(mode));
        return Create(transactionId, "set-spatial-mode", WriteProfile, mode);
    }

    public static byte ReadSpatialMode(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 2);
        return data[1] <= 3 ? data[1]
            : throw new InvalidDataException($"Invalid Leviathan spatial mode: {data[1]}.");
    }

    public static byte[] GetAudioOutputSource(byte transactionId) =>
        Create(transactionId, "audio-output-source", AudioOutputSourceProfile);

    public static byte[] SetAudioOutputSource(
        byte transactionId,
        byte source,
        byte profile = AudioOutputSourceProfile)
    {
        if (source > 1)
        {
            throw new ArgumentOutOfRangeException(nameof(source),
                "Leviathan audio output source accepts 0 (soundbar) or 1 (headset).");
        }

        return Create(transactionId, "set-audio-output-source", profile, source);
    }

    public static byte ReadAudioOutputSource(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 2);
        if (data[0] != AudioOutputSourceProfile)
        {
            throw new InvalidDataException(
                $"Leviathan audio output source returned profile {data[0]}, expected {AudioOutputSourceProfile}.");
        }

        return data[1] <= 1
            ? data[1]
            : throw new InvalidDataException($"Invalid Leviathan audio output source: {data[1]}.");
    }

    public static byte[] GetAudioIoStatus(byte transactionId) =>
        Create(transactionId, "audio-io-status");

    public static RazerAudioIoStatus ReadAudioIoStatus(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        if (data.Length == 5)
        {
            return new RazerAudioIoStatus(
                data[0] != 0,
                data[1] != 0,
                data[2] != 0,
                data[3] != 0,
                data[4] != 0);
        }

        if (data.Length >= 3)
        {
            return new RazerAudioIoStatus(
                data[0] != 0,
                data[1] != 0,
                data[2] != 0,
                null,
                null);
        }

        throw new InvalidDataException(
            $"Leviathan audio I/O status has {data.Length} bytes; at least 3 are required.");
    }

    internal static ReadOnlySpan<byte> GetArguments(ReadOnlySpan<byte> response) => Arguments(response);
}
