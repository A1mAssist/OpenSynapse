using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static partial class RazerHidMouseProtocol
{
    internal static class PollingData
    {
        private static readonly PackJson Data = TrustedHidData.Load("razer-polling").Object("legacy", "viper184", "high", "links");
        internal static readonly HidByteLookup Legacy = HidByteLookup.Parse(Data["legacy"], 1, 1, 8000);
        internal static readonly HidByteLookup Viper184 = HidByteLookup.Parse(Data["viper184"], 1, 1, 1000);
        internal static readonly HidByteLookup High = HidByteLookup.Parse(Data["high"], 2, 1, 8000);
        private static readonly PackJson Links = Data["links"].Object("highRateOverrides", "acceleratedReceivers",
            "compatibleChildren", "standardCeiling", "acceleratedRates", "highRateProfile", "highRateTransaction", "highRateSize");
        internal static readonly FrozenSet<ushort> HighRateOverrides = Products("highRateOverrides"),
            AcceleratedReceivers = Products("acceleratedReceivers"), CompatibleChildren = Products("compatibleChildren");
        internal static readonly int StandardCeiling = Links["standardCeiling"].Integer(1, 8000);
        internal static readonly byte Profile = Links["highRateProfile"].Byte(), Transaction = Links["highRateTransaction"].Byte(),
            Size = (byte)Links["highRateSize"].Integer(2, 80);
        internal static readonly IReadOnlyList<int> AcceleratedRates = Array.AsReadOnly(Links["acceleratedRates"].Array(1, 16)
            .Select(rate => rate.Integer(1, 8000)).ToArray());

        private static FrozenSet<ushort> Products(string name) => Links[name].Array(1, 256).Select(id => id.HexId()).ToFrozenSet();
    }

    internal static int ParseViper184PollingRate(byte code) => PollingData.Viper184.Read([code]) ??
        throw new InvalidDataException($"Unknown polling-rate code 0x{code:X2}.");

    internal static byte EncodeViper184PollingRate(int hertz) => PollingData.Viper184.Encode(hertz);

    internal static int ParsePollingRate(ReadOnlySpan<byte> response, bool highRate)
    {
        // High-speed firmware can declare one byte and still return the rate in the second.
        var arguments = highRate ? RazerHidStandardProtocol.RawArguments(response) : RazerHidStandardProtocol.Arguments(response, 1);
        var lookup = highRate ? PollingData.High : PollingData.Legacy;
        return lookup.Read(arguments) ?? throw new InvalidDataException(
            $"Unknown {(highRate ? "high " : "")}polling-rate code 0x{lookup.Code(arguments):X2}.");
    }

    private static byte EncodePollingRate(int hertz, bool highRate = false)
    {
        try { return (highRate ? PollingData.High : PollingData.Legacy).Encode(hertz); }
        catch (ArgumentOutOfRangeException) { throw new ArgumentOutOfRangeException(nameof(hertz)); }
    }

    /// <summary>
    /// The command family the catalog prefers before the device has answered either
    /// family. Get and Set must agree, otherwise a device that only declares the set
    /// sequence starts on the wrong family.
    /// </summary>
    internal static bool PrefersHighRate(RazerHidDeviceDefinition device) =>
        device.Transactions.ContainsKey("razer_chroma_misc_get_polling_rate2") ||
        device.CommandSequences.ContainsKey("razer_chroma_misc_set_polling_rate2");

    internal static RazerHidRequest GetPollingRate(
        RazerHidDeviceDefinition device,
        byte profileId = 0x00,
        bool? useHighRate = null)
    {
        var highRate = useHighRate ?? PrefersHighRate(device);
        if (highRate)
        {
            // The middleware bundle pins profile 1 as the first builder argument for the
            // hyper-polling siblings (for example 1532:00C2). The same prefix is applied
            // to the dongle halves that inherit the family, so this matches what Synapse
            // sends; the active-profile read cannot override a declared fixed argument.
            var profile = device.GetFixedArgumentOrNull("razer_chroma_misc_get_polling_rate2", 0);
            var arguments = profile is byte value ? new[] { value } : new[] { profileId };
            return CreateMisc(device, "get_polling_rate2", arguments, size: FrameSize.Catalog);
        }
        return CreateMisc(device, "get_polling_rate", []);
    }

    internal static IReadOnlyList<RazerHidRequest> SetPollingRate(
        RazerHidDeviceDefinition device,
        int hertz,
        byte profileId = 0x00,
        bool? useHighRate = null)
    {
        var highRate = useHighRate ?? PrefersHighRate(device);
        // Discovery resolves the model ladder for the actual receiver before this
        // encoder is used. Sharing a high-speed encoding does not authorize its top rate.
        if (!device.PollingRates.Contains(hertz) &&
            (device.Category == DeviceCategory.Mouse ||
             device.PollingRates.Count > 0 && !(highRate && hertz > 1_000)))
        {
            throw new ArgumentOutOfRangeException(nameof(hertz), "Polling rate is not declared for this device.");
        }
        if (highRate && device.GetFixedArgumentOrNull("razer_chroma_misc_set_polling_rate2", 0) is byte profile)
        {
            return [CreateMisc(device, "set_polling_rate2", [profile, EncodePollingRate(hertz, highRate)], size: FrameSize.Catalog)];
        }
        if (highRate && device.CommandSequences.TryGetValue("razer_chroma_misc_set_polling_rate2", out var sequence))
        {
            var rateCode = EncodePollingRate(hertz, highRate);
            return sequence.Select(step => new RazerHidRequest(
                "razer_chroma_misc_set_polling_rate2",
                RazerFeatureReport.CreateRequest(step.TransactionId, Misc["set_polling_rate2"],
                    [step.FixedArgument0, rateCode]))).ToArray();
        }
        if (highRate)
        {
            return [CreateMisc(device, "set_polling_rate2",
                [profileId, EncodePollingRate(hertz, highRate)])];
        }
        return [CreateMisc(device, "set_polling_rate",
            [EncodePollingRate(hertz)])];
    }
}
