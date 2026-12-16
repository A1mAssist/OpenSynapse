using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

/// <summary>Polling rates belong to a mouse model and its physical receiver, not its command encoder.</summary>
internal static class RazerMousePollingPolicy
{
    private static readonly IReadOnlyList<int> EightKilohertzRates =
        Array.AsReadOnly([125, 500, 1_000, 2_000, 4_000, 8_000]);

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
        if (IsAcceleratedReceiver(physicalProductId.Value) &&
            (rates.Any(rate => rate > 1_000) || SupportsAcceleratedReceiver(definition.ProductId)))
        {
            // Keep an explicitly declared model limit. A successful 00:C0 read only
            // identifies the encoding; it cannot turn a 4 kHz ladder into an 8 kHz one.
            if (!rates.Any(rate => rate > 1_000)) rates = EightKilohertzRates;
            if (!definition.Transactions.ContainsKey("razer_chroma_misc_get_polling_rate2") ||
                (!definition.Transactions.ContainsKey("razer_chroma_misc_set_polling_rate2") &&
                 !definition.CommandSequences.ContainsKey("razer_chroma_misc_set_polling_rate2")))
                definition = RazerHidDeviceCatalog.WithHighRatePolling(definition);
        }
        else
        {
            // Ordinary multi-device receivers do not acquire HyperPolling merely
            // because the paired mouse implements the same high-speed commands.
            rates = Array.AsReadOnly(rates.Where(rate => rate <= 1_000).ToArray());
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

    // The product mains enable highSpeedPollingRate; their loaded shared oD()
    // branch requires the dongle identity and an accelerated master. Stock
    // dongle POLLING_RATE lists stay at 125/500/1000. Model limits and sources:
    // docs/MOUSE_POLLING_POLICY.md.
    private static bool SupportsAcceleratedReceiver(ushort productId) => productId is
        0x00A6 or // Viper V2 Pro
        0x00AB or // Basilisk V3 Pro
        0x00B0 or // Cobra Pro
        0x00B7 or // DeathAdder V3 Pro
        0x00B8 or // Viper V3 HyperSpeed (same PID as its stock receiver)
        0x00C1 or // Viper V3 Pro
        0x00C3 or // DeathAdder V3 Pro HyperPolling
        0x00C5 or // DeathAdder V3 HyperSpeed
        0x00CD or // Basilisk V3 Pro 35K
        0x00D7 or // Basilisk V3 Pro 35K Phantom Green Edition
        0x00DB or // Cobra HyperSpeed
        0x00DF or // Viper V3 Pro SE (stock receiver remains legacy)
        0x00E8;   // Naga V3 Pro

    private static bool IsAcceleratedReceiver(ushort productId) => productId is
        0x00A4 or // Mouse Dock Pro
        0x00B3 or // HyperPolling Wireless Dongle
        0x00F1;   // Mouse Dock V2 Pro
}
