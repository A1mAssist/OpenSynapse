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
    private static readonly OpenSynapse.Core.DevicePacks.PackJson Links = RazerKeyboardProtocol.Data["polling"].Object(
        "transaction", "profileGet", "profileSet", "profile1k", "high1k", "high4k", "high8k");
    internal static readonly byte DefaultTransaction = Links["transaction"].Byte();
    private static readonly string ProfileGet = Links["profileGet"].Text(), ProfileSet = Links["profileSet"].Text();
    private static readonly IReadOnlyDictionary<ushort, RazerKeyboardPollingCapabilities> Products = LoadProducts();

    // Use physical link IDs, not aliases: a wired sibling does not admit the BLE link.
    public static RazerKeyboardPollingCapabilities ForProduct(ushort productId) => Products.GetValueOrDefault(productId, Unsupported);

    private static Dictionary<ushort, RazerKeyboardPollingCapabilities> LoadProducts()
    {
        var result = new Dictionary<ushort, RazerKeyboardPollingCapabilities>();
        Add("profile1k", RazerKeyboardPollingProtocol.Profile, RazerKeyboardProtocol.ProfileRates.Entries.Select(p => p.Value));
        foreach (var limit in new[] { 1, 4, 8 })
            Add($"high{limit}k", RazerKeyboardPollingProtocol.HighSpeed,
                RazerKeyboardProtocol.PollingRates.Select(p => p.Hertz).Where(rate => rate <= limit * 1000));
        return result;

        void Add(string group, RazerKeyboardPollingProtocol protocol, IEnumerable<int> rates)
        {
            var capability = new RazerKeyboardPollingCapabilities(protocol, rates.ToArray());
            foreach (var id in Links[group].Array(1, 256))
                if (!result.TryAdd(id.HexId(), capability)) throw id.Error("duplicate polling link");
        }
    }

    internal string ReadBuilder => Protocol == RazerKeyboardPollingProtocol.Profile
        ? ProfileGet : RazerHidMouseProtocol.PollingData.Extended.Get.Name;
    internal string WriteBuilder => Protocol == RazerKeyboardPollingProtocol.Profile
        ? ProfileSet : RazerHidMouseProtocol.PollingData.Extended.Set.Name;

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
