using System.Text;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Protocol 25 keyboard commands taken from the middleware bundles of the Huntsman V3 and
/// Pro Type families. Every request uses the shared 90-byte RazerHid envelope, so the
/// builders below only declare data size, class, command and arguments.
/// </summary>
public static class RazerKeyboardProtocol
{
    public const int ReportLength = RazerFeatureReport.Length;
    public const int ArgumentsOffset = RazerFeatureReport.ArgumentsOffset;

    /// <summary>
    /// The DualLinkKeyboard middleware module sends every command with 0x80 | sequence.
    /// The RazerHid catalogue already carries high-bank transactions for its dual-link
    /// keyboards; these are the remaining dongles handled by the protocol-25 keyboard page.
    /// The wireless bundles also declare isDualLinkDevice for the five dongles below.
    /// </summary>
    public static bool UsesDualLinkTransaction(ushort productId) =>
        productId is 0x02C9 or 0x02D2 or 0x02C2 or 0x02F5
            or 0x0271 or 0x0290 or 0x0296 or 0x02BA or 0x02D5;

    // The 8 kHz keyboards encode the polling period as a bit mask, not as hertz.
    public static readonly IReadOnlyList<(byte Code, int Hertz)> PollingRates =
    [
        (0x01, 8_000),
        (0x02, 4_000),
        (0x04, 2_000),
        (0x08, 1_000),
        (0x10, 500),
        (0x20, 250),
        (0x40, 125),
    ];

    public static byte[] GetExtendedFirmware(byte transactionId) =>
        Create(transactionId, 4, 0x00, 0x87);

    public static byte[] GetStandardFirmware(byte transactionId) =>
        Create(transactionId, 2, 0x00, 0x81);

    public static byte[] GetSerialNumber(byte transactionId) =>
        Create(transactionId, 22, 0x00, 0x82);

    // Pro Type family answers the serial on the class 1 command instead.
    public static byte[] GetSerialNumberAlt(byte transactionId) =>
        Create(transactionId, 0, 0x01, 0x83);

    public static byte[] GetGameModeState(byte transactionId) =>
        Create(transactionId, 4, 0x00, 0x88);

    // The middleware writes only the mode byte and leaves the rest of the four-byte
    // payload zero; the firmware derives the key cover and lifted fields itself.
    public static byte[] SetGameModeState(byte transactionId, byte gameMode) =>
        Create(transactionId, 4, 0x00, 0x08, gameMode);

    public static byte[] GetGameLedState(byte transactionId) =>
        Create(transactionId, 3, 0x03, 0x80, [0x00, 0x08]);

    public static byte[] SetGameLedState(byte transactionId, bool enabled) =>
        Create(transactionId, 3, 0x03, 0x00, [0x00, 0x08, enabled ? (byte)1 : (byte)0]);

    public static byte[] GetActiveProfile(byte transactionId) =>
        Create(transactionId, 1, 0x05, 0x84, 0x00);

    // The 8 kHz boards configure polling through the USB high-speed pair, and both
    // commands carry the profile id in the first byte. The wired 02B3 OLED board
    // instead uses the regular per-profile polling period below.
    public static byte[] GetPollingRate(byte transactionId) =>
        GetPollingRate(transactionId, profileId: 0);

    public static byte[] GetPollingRate(byte transactionId, byte profileId) =>
        Create(transactionId, 2, 0x00, 0xC0, profileId);

    public static byte[] SetPollingRate(byte transactionId, byte code) =>
        SetPollingRate(transactionId, profileId: 0, code);

    public static byte[] SetPollingRate(byte transactionId, byte profileId, byte code) =>
        Create(transactionId, 2, 0x00, 0x40, profileId, code);

    public static byte[] GetProfilePollingRate(byte transactionId, byte profileId) =>
        Create(transactionId, 2, 0x00, 0x8E, profileId);

    public static byte[] SetProfilePollingRate(byte transactionId, byte profileId, int hertz) =>
        Create(transactionId, 2, 0x00, 0x0E, profileId, hertz switch
        {
            1_000 => 0x01,
            500 => 0x02,
            250 => 0x04,
            125 => 0x08,
            _ => throw new ArgumentOutOfRangeException(nameof(hertz), "Unsupported profile polling rate."),
        });

    public static byte[] GetBatteryLevel(byte transactionId) =>
        Create(transactionId, 2, 0x07, 0x80);

    public static byte[] GetChargingStatus(byte transactionId) =>
        Create(transactionId, 2, 0x07, 0x84);

    public static Version ReadFirmware(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 2);
        return new Version(data[0], data[1]);
    }

    public static string ReadSerialNumber(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 1);
        var end = 0;
        while (end < data.Length && data[end] != 0 && data[end] is >= 0x20 and < 0x7F)
        {
            end++;
        }

        return Encoding.ASCII.GetString(data[..end]).Trim();
    }

    public static (byte GameMode, byte KeyCover, byte Lifted) ReadGameModeState(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 3);
        return (data[0], data[1], data[2]);
    }

    public static bool ReadGameLedState(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 3);
        return data[2] switch
        {
            0 => false,
            1 => true,
            _ => throw new InvalidDataException("Razer returned an invalid game LED state."),
        };
    }

    public static byte ReadActiveProfileId(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        Require(data, 1);
        return data[0];
    }

    public static int? ReadPollingRate(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        // The existing high-speed HID path accepts firmware that declares one data
        // byte while keeping the rate in argument 1, as the original driver does.
        RequirePollingPayload(response, 1);
        Require(data, 2);
        var code = data[1];
        foreach (var (candidate, hertz) in PollingRates)
        {
            if (candidate == code)
            {
                return hertz;
            }
        }

        return null;
    }

    public static int? ReadProfilePollingRate(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        RequirePollingPayload(response, 2);
        Require(data, 2);
        return data[1] switch
        {
            0x01 => 1_000,
            0x02 => 500,
            0x04 => 250,
            0x08 => 125,
            _ => null,
        };
    }

    public static byte ReadBatteryPercent(ReadOnlySpan<byte> response)
    {
        var data = BatteryArguments(response);
        return (byte)(data[1] * 100 / 255);
    }

    public static bool ReadChargingStatus(ReadOnlySpan<byte> response)
    {
        var data = BatteryArguments(response);
        return data[1] != 0;
    }

    public static byte? PollingCode(int hertz)
    {
        foreach (var (code, value) in PollingRates)
        {
            if (value == hertz)
            {
                return code;
            }
        }

        return null;
    }

    private static byte[] Create(
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        params byte[] arguments) =>
        RazerFeatureReport.CreateRequest(transactionId, dataSize, commandClass, commandId, arguments);

    private static ReadOnlySpan<byte> Arguments(ReadOnlySpan<byte> response)
    {
        if (response.Length != RazerFeatureReport.Length)
        {
            throw new InvalidDataException(
                $"Razer feature reports are {RazerFeatureReport.Length} bytes; got {response.Length}.");
        }

        return response[RazerFeatureReport.ArgumentsOffset..];
    }

    private static ReadOnlySpan<byte> BatteryArguments(ReadOnlySpan<byte> response)
    {
        var data = Arguments(response);
        var declaredLength = response[6];
        if (declaredLength < 2)
        {
            throw new InvalidDataException(
                $"Razer battery response declares {declaredLength} data bytes; 2 required.");
        }

        return data[..declaredLength];
    }

    private static void Require(ReadOnlySpan<byte> data, int length)
    {
        if (data.Length < length)
        {
            throw new InvalidDataException($"Razer response has {data.Length} data bytes; {length} required.");
        }
    }

    private static void RequirePollingPayload(ReadOnlySpan<byte> response, byte minimumLength)
    {
        if (response[6] < minimumLength)
            throw new InvalidDataException($"Razer polling response declares {response[6]} data bytes; {minimumLength} required.");
    }
}
