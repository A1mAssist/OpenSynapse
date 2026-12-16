using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public enum RazerKeyboardPollingProtocol
{
    None,
    Profile,
    HighSpeed,
}

/// <summary>Polling settings for a physical keyboard connection, before canonical PID aliasing.</summary>
public sealed class RazerKeyboardPollingCapabilities
{
    private RazerKeyboardPollingCapabilities(RazerKeyboardPollingProtocol protocol, params int[] rates)
    {
        Protocol = protocol;
        Rates = Array.AsReadOnly(rates);
    }

    public RazerKeyboardPollingProtocol Protocol { get; }
    public IReadOnlyList<int> Rates { get; }
    public bool IsSupported => Protocol != RazerKeyboardPollingProtocol.None;

    private static readonly RazerKeyboardPollingCapabilities Unsupported =
        new(RazerKeyboardPollingProtocol.None);
    private static readonly RazerKeyboardPollingCapabilities Profile1K =
        new(RazerKeyboardPollingProtocol.Profile, 1_000, 500, 250, 125);
    private static readonly RazerKeyboardPollingCapabilities HighSpeed1K =
        new(RazerKeyboardPollingProtocol.HighSpeed, 1_000, 500, 250, 125);
    private static readonly RazerKeyboardPollingCapabilities HighSpeed4K =
        new(RazerKeyboardPollingProtocol.HighSpeed, 4_000, 2_000, 1_000, 500, 250, 125);
    private static readonly RazerKeyboardPollingCapabilities HighSpeed8K =
        new(RazerKeyboardPollingProtocol.HighSpeed, 8_000, 4_000, 2_000, 1_000, 500, 250, 125);

    // DeviceInfo / POLLING_RATE(_WIRELESS) and the actual polling task in each local
    // middleware bundle define these connections. Shared protocol builders alone do
    // not admit a product. In particular, BLE identities do not use this HID protocol.
    public static RazerKeyboardPollingCapabilities ForProduct(ushort productId) => productId switch
    {
        // The OLED task uses ordinary profile periods only on the wired 02B3 link.
        0x02B3 => Profile1K,
        0x02B4 or 0x02C9 or 0x02D2 or 0x02D5 => HighSpeed4K,
        // Non-OLED tasks keep the high-speed encoding even at 1 kHz and below.
        0x02CC or 0x02D4 or 0x02D7 or 0x02C4 or 0x02C2 or 0x02F5 or 0x0293 => HighSpeed1K,
        0x026B or 0x026C or 0x0287 or 0x028D or 0x02A5 or 0x02CF or
        0x02D0 or 0x02D1 or 0x02D8 or 0x02E4 or 0x02E5 or 0x02EA or 0x02E6 or
        0x02EB or 0x02F0 or 0x02F4 => HighSpeed8K,
        _ => Unsupported,
    };

    internal string ReadBuilder => Protocol == RazerKeyboardPollingProtocol.Profile
        ? "keyboard_get_profile_polling_rate" : "razer_chroma_misc_get_polling_rate2";
    internal string WriteBuilder => Protocol == RazerKeyboardPollingProtocol.Profile
        ? "keyboard_set_profile_polling_rate" : "razer_chroma_misc_set_polling_rate2";

    internal byte[] CreateReadRequest(byte transactionId, byte profileId) => Protocol switch
    {
        RazerKeyboardPollingProtocol.Profile => RazerKeyboardProtocol.GetProfilePollingRate(transactionId, profileId),
        RazerKeyboardPollingProtocol.HighSpeed => RazerKeyboardProtocol.GetPollingRate(transactionId, profileId),
        _ => throw new NotSupportedException("This keyboard connection has no declared polling control."),
    };

    internal byte[] CreateWriteRequest(byte transactionId, byte profileId, int hertz)
    {
        ValidateRate(hertz);
        return Protocol == RazerKeyboardPollingProtocol.Profile
            ? RazerKeyboardProtocol.SetProfilePollingRate(transactionId, profileId, hertz)
            : RazerKeyboardProtocol.SetPollingRate(transactionId, profileId,
                RazerKeyboardProtocol.PollingCode(hertz)!.Value);
    }

    internal void ValidateRate(int hertz)
    {
        if (!Rates.Contains(hertz))
            throw new ArgumentOutOfRangeException(nameof(hertz),
                "Unsupported polling rate for this keyboard connection.");
    }

    internal int ReadResponse(ReadOnlySpan<byte> response)
    {
        var rate = Protocol switch
        {
            RazerKeyboardPollingProtocol.Profile => RazerKeyboardProtocol.ReadProfilePollingRate(response),
            RazerKeyboardPollingProtocol.HighSpeed => RazerKeyboardProtocol.ReadPollingRate(response),
            _ => throw new NotSupportedException("This keyboard connection has no declared polling control."),
        };
        return rate is int value && Rates.Contains(value)
            ? value
            : throw new InvalidDataException("The keyboard returned a polling rate outside its connection capabilities.");
    }
}
