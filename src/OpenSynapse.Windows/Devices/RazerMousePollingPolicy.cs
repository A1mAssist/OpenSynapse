using OpenSynapse.Core.Devices;
using Polling = OpenSynapse.Windows.Protocols.RazerHidMouseProtocol.PollingData;

namespace OpenSynapse.Windows.Devices;

/// <summary>Polling rates belong to a mouse model and its physical receiver, not its command encoder.</summary>
internal static class RazerMousePollingPolicy
{
    // Link eligibility and rate ceilings: docs/MOUSE_POLLING_POLICY.md.
    // Apply after choosing the endpoint: an independently enumerated child can
    // use its stock receiver even while another receiver reports it as paired.
    internal static RazerHidDeviceDefinition ForConnection(
        RazerHidDeviceDefinition definition,
        ushort? parentProductId = null,
        string? devicePath = null)
    {
        if (definition.Category != DeviceCategory.Mouse) return definition;

        var physicalProductId = DeviceIdParser.TryParse(devicePath, out var vendorId, out var endpointId) &&
            vendorId == RazerHidDeviceDefinition.VendorId ? endpointId : parentProductId;
        if (physicalProductId is null || physicalProductId == definition.ProductId) return definition;

        var rates = definition.PollingRates;
        if (rates.Count == 0) return definition;
        if (Polling.AcceleratedReceivers.Contains(physicalProductId.Value) &&
            (rates.Any(rate => rate > Polling.StandardCeiling) || Polling.CompatibleChildren.Contains(definition.ProductId)))
        {
            // Keep an explicitly declared model limit. A successful 00:C0 read only
            // identifies the encoding; it cannot turn a 4 kHz ladder into an 8 kHz one.
            if (!rates.Any(rate => rate > Polling.StandardCeiling)) rates = Polling.AcceleratedRates;
            if (!definition.Transactions.ContainsKey("razer_chroma_misc_get_polling_rate2") ||
                (!definition.Transactions.ContainsKey("razer_chroma_misc_set_polling_rate2") &&
                 !definition.CommandSequences.ContainsKey("razer_chroma_misc_set_polling_rate2")))
                definition = RazerHidDeviceCatalog.WithHighRatePolling(definition);
        }
        else
        {
            // Ordinary multi-device receivers do not acquire HyperPolling merely
            // because the paired mouse implements the same high-speed commands.
            rates = Array.AsReadOnly(rates.Where(rate => rate <= Polling.StandardCeiling).ToArray());
        }

        return definition.PollingRates.SequenceEqual(rates) ? definition : definition.WithPollingRates(rates);
    }

    internal static void ValidateRate(RazerHidDeviceConnection connection, int hertz)
    {
        if (connection.Definition.Category == DeviceCategory.Mouse &&
            !connection.EffectivePollingRates.Contains(hertz))
        {
            throw new ArgumentOutOfRangeException(nameof(hertz), hertz,
                "Polling rate is not supported by this mouse connection.");
        }
    }
}
