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
    private static readonly IReadOnlyDictionary<ushort, RazerKeyboardPollingCapabilities> Products = LoadProducts();

    // Use physical link IDs, not aliases: a wired sibling does not admit the BLE link.
    public static RazerKeyboardPollingCapabilities ForProduct(ushort productId) => Products.GetValueOrDefault(productId, Unsupported);

    private static Dictionary<ushort, RazerKeyboardPollingCapabilities> LoadProducts()
    {
        var links = RazerKeyboardProtocol.Data["polling"].Object("profile1k", "high1k", "high4k", "high8k");
        var result = new Dictionary<ushort, RazerKeyboardPollingCapabilities>();
        Add("profile1k", RazerKeyboardPollingProtocol.Profile, RazerKeyboardProtocol.ProfileRates.Entries.Select(p => p.Value));
        foreach (var limit in new[] { 1, 4, 8 })
            Add($"high{limit}k", RazerKeyboardPollingProtocol.HighSpeed,
                RazerKeyboardProtocol.PollingRates.Select(p => p.Hertz).Where(rate => rate <= limit * 1000));
        return result;

        void Add(string group, RazerKeyboardPollingProtocol protocol, IEnumerable<int> rates)
        {
            var capability = new RazerKeyboardPollingCapabilities(protocol, rates.ToArray());
            foreach (var id in links[group].Array(1, 256))
                if (!result.TryAdd(id.HexId(), capability)) throw id.Error("duplicate polling link");
        }
    }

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
