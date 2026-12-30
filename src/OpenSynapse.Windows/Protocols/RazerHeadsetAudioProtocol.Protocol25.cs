using System.Text;
using Wire = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire;
using Io = OpenSynapse.Windows.Protocols.RazerHeadsetAudioWire.Io;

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
        Wire.ScalarRequest(transactionId, "spatial-mode", ReadProfile);

    public static byte[] SetSpatialMode(byte transactionId, byte mode)
    {
        if (mode > 3) throw new ArgumentOutOfRangeException(nameof(mode));
        return Wire.ScalarRequest(transactionId, "set-spatial-mode", WriteProfile, mode);
    }

    public static byte ReadSpatialMode(ReadOnlySpan<byte> response)
    {
        var value = ReadValue(response);
        return value <= 3 ? value : throw new InvalidDataException($"Invalid Leviathan spatial mode: {value}.");
    }

    public static byte[] GetAudioOutputSource(byte transactionId) =>
        Wire.ScalarRequest(transactionId, "audio-output-source", AudioOutputSourceProfile);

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

        return Wire.ScalarRequest(transactionId, "set-audio-output-source", profile, source);
    }

    public static byte ReadAudioOutputSource(ReadOnlySpan<byte> response)
    {
        var data = Available(response, Wire.Value + 1);
        if (data[Wire.Profile] != AudioOutputSourceProfile)
            throw new InvalidDataException(
                $"Leviathan audio output source returned profile {data[Wire.Profile]}, expected {AudioOutputSourceProfile}.");

        return data[Wire.Value] <= 1 ? data[Wire.Value]
            : throw new InvalidDataException($"Invalid Leviathan audio output source: {data[Wire.Value]}.");
    }

    public static byte[] GetAudioIoStatus(byte transactionId) =>
        Create(transactionId, "audio-io-status");

    public static RazerAudioIoStatus ReadAudioIoStatus(ReadOnlySpan<byte> response)
    {
        var data = Available(response, Io.Compact);
        var full = data.Length == Io.Full;
        return new(data[Io.Headphone] != 0, data[Io.Usb] != 0, data[Io.Aux] != 0,
            full ? data[Io.Spdif] != 0 : null, full ? data[Io.Bluetooth] != 0 : null);
    }

    internal static byte NextTransaction(byte current) => current == Wire.TransactionMax ? (byte)0 : (byte)(current + 1);

    // Unlike the length-prefixed feature-91 serial, compact reports carry a printable run.
    internal static string ReadProtocol25SerialNumber(ReadOnlySpan<byte> response)
    {
        var text = new StringBuilder();
        foreach (var value in GetArguments(response))
        {
            if (value is >= 0x20 and < 0x7F) text.Append((char)value);
            else if (text.Length > 0) break;
        }
        return text.ToString();
    }

    internal static byte ReadProtocol25Edition(ReadOnlySpan<byte> response) => Available(response, Wire.Edition + 1)[Wire.Edition];
}
