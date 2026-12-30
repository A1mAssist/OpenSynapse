using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static partial class RazerHidMouseProtocol
{
    internal static class PollingData
    {
        internal static readonly HidFeatureOperations.Rate Standard = Feature.Polling("single"), Extended = Feature.Polling("profile");
        internal static HidByteLookup High => Extended.Lookup;
        internal static HidFeatureOperations.Rate Select(bool highRate) => highRate ? Extended : Standard;
        private static readonly PackJson Links = TrustedHidData.Load("razer-polling").Object("links")["links"].Object("highRateOverrides", "acceleratedReceivers",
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

    internal static int ParseViper184PollingRate(byte code) => PollingData.Standard.Lookup.Read([code]) ??
        throw new InvalidDataException($"Unknown polling-rate code 0x{code:X2}.");

    internal static byte EncodeViper184PollingRate(int hertz) => PollingData.Standard.Lookup.Encode(hertz);

    internal static int ParsePollingRate(ReadOnlySpan<byte> response, bool highRate) =>
        PollingData.Select(highRate).Read(Feature.Frame, response);

    /// <summary>
    /// The command family the catalog prefers before the device has answered either
    /// family. Get and Set must agree, otherwise a device that only declares the set
    /// sequence starts on the wrong family.
    /// </summary>
    internal static bool PrefersHighRate(RazerHidDeviceDefinition device) =>
        device.Transactions.ContainsKey(PollingData.Extended.Get.Name) ||
        device.CommandSequences.ContainsKey(PollingData.Extended.Set.Name);

    internal static RazerHidRequest GetPollingRate(
        RazerHidDeviceDefinition device,
        byte profileId = 0x00,
        bool? useHighRate = null)
    {
        var rate = PollingData.Select(useHighRate ?? PrefersHighRate(device));
        var get = rate.Get;
        var fixedProfile = rate.ProfileOffset is int offset ? device.GetFixedArgumentOrNull(get.Name, offset) : null;
        var size = rate.ProfileOffset.HasValue ? device.GetCommandSize(get.Name, get.Size) : get.Size;
        return EncodeRate(get, device.GetRequiredTransaction(get.Name), size, rate.Payload(fixedProfile ?? profileId));
    }

    private static RazerHidRequest EncodeRate(HidFeatureOperations.Binding binding, byte tx, byte size, byte[] payload) =>
        new(binding.Name, Feature.Frame.Encode(tx, Misc[binding.Key] with { Size = size }, payload));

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
             device.PollingRates.Count > 0 && !(highRate && hertz > PollingData.StandardCeiling)))
        {
            throw new ArgumentOutOfRangeException(nameof(hertz), "Polling rate is not declared for this device.");
        }
        var rate = PollingData.Select(highRate);
        var set = rate.Set;
        byte code;
        try { code = rate.Lookup.Encode(hertz); }
        catch (ArgumentOutOfRangeException) { throw new ArgumentOutOfRangeException(nameof(hertz)); }
        if (rate.ProfileOffset is int offset)
        {
            if (device.GetFixedArgumentOrNull(set.Name, offset) is byte profile)
                return [EncodeRate(set, device.GetRequiredTransaction(set.Name), device.GetCommandSize(set.Name, set.Size),
                    rate.Payload(profile, code))];
            if (device.CommandSequences.TryGetValue(set.Name, out var sequence))
                return sequence.Select(step => EncodeRate(set, step.TransactionId, set.Size, rate.Payload(step.FixedArgument0, code))).ToArray();
        }
        return [Request(device, set, rate.Payload(profileId, code))];
    }
}
