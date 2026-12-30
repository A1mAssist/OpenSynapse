using System.Collections.Frozen;
using Polling = OpenSynapse.Windows.Protocols.RazerHidMouseProtocol.PollingData;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceCatalog
{
    private static RazerHidDeviceDefinition CreateMiddlewareMouseDefinition(
        RazerHidDeviceDefinition sibling,
        ushort productId,
        string displayName,
        int maximumDpi,
        int[] pollingRates)
    {
        var allowedWrites = GetMiddlewareMouseWriteEvidence(productId);
        // Razer's profile runner reads and verifies DPI through the stage table. Newer
        // middleware firmware rejects the legacy current-DPI GET (07:85) that the older
        // sibling declares, so do not inherit that read when a stage table is available.
        var supportsDpiStages = sibling.SourceCapabilities.Contains("get_dpi_stages");
        var sourceCapabilities = sibling.SourceCapabilities.Where(capability =>
            !ExcludeLighting(capability) &&
            !(supportsDpiStages && IsCurrentDpiReadCapability(capability)) &&
            (!IsWriteCapability(capability) || allowedWrites.Any(group => Matches(group, capability))))
            .ToFrozenSet(StringComparer.Ordinal);
        var transactions = sibling.Transactions.Where(item =>
                !ExcludeLighting(item.Key) &&
                !(supportsDpiStages && IsCurrentDpiReadBuilder(item.Key)) &&
                (!IsWriteBuilder(item.Key) || allowedWrites.Any(group => Matches(group, item.Key))))
            .ToFrozenDictionary(StringComparer.Ordinal);
        var prefixes = sibling.BuilderArgumentPrefixes.Where(item => transactions.ContainsKey(item.Key))
            .ToFrozenDictionary(StringComparer.Ordinal);
        var commandSequences = sibling.CommandSequences.Where(item =>
                !ExcludeLighting(item.Key) &&
                (!IsWriteBuilder(item.Key) || allowedWrites.Any(group => Matches(group, item.Key))))
            .ToFrozenDictionary(StringComparer.Ordinal);
        var commandSizes = sibling.CommandSizes.Where(item =>
                transactions.ContainsKey(item.Key) || commandSequences.ContainsKey(item.Key))
            .ToFrozenDictionary(StringComparer.Ordinal);
        return Copy(sourceCapabilities, transactions, prefixes, commandSequences, commandSizes,
            supportsIndependentDpi: productId != 0x00E0 && productId != 0x0063 && productId != 0x0074 && productId != 0x00A2);

        RazerHidDeviceDefinition Copy(
            IReadOnlySet<string> capabilities,
            IReadOnlyDictionary<string, byte> copiedTransactions,
            IReadOnlyDictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>> copiedPrefixes,
            IReadOnlyDictionary<string, IReadOnlyList<RazerHidCommandStep>> copiedSequences,
            IReadOnlyDictionary<string, byte> copiedSizes,
            bool supportsIndependentDpi) => new(
                productId, displayName, sibling.Category, capabilities, maximumDpi,
                Array.AsReadOnly(IsMiddlewareMouseReadOnly(productId) ? Array.Empty<int>() : pollingRates),
                SuppressesUnverifiedMouseLighting(productId) ? null : sibling.MatrixDimensions, sibling.DeviceWait,
                copiedTransactions, copiedPrefixes, sibling.DefaultStorage, sibling.DefaultLedZone,
                copiedSequences, copiedSizes, supportsIndependentDpi);

        bool ExcludeLighting(string name) => (productId == 0x00E0 || SuppressesUnverifiedMouseLighting(productId)) &&
            (name.Contains("brightness", StringComparison.Ordinal) || name.Contains("effect", StringComparison.Ordinal) ||
             name.Contains("led", StringComparison.Ordinal) || name.Contains("matrix", StringComparison.Ordinal) ||
             name == "set_key_row");

        static bool IsCurrentDpiReadCapability(string name) =>
            name is "get_dpi_xy" or "get_dpi_xy_byte";

        static bool IsCurrentDpiReadBuilder(string name) =>
            name is "razer_chroma_misc_get_dpi_xy" or "razer_chroma_misc_get_dpi_xy_byte";
    }

    private static FrozenSet<string> GetMiddlewareMouseWriteEvidence(ushort productId) => (productId switch
    {
        0x0063 or 0x0074 => new[] { "dpi", "poll" },
        0x0069 or 0x0075 or 0x0093 or 0x00E7 or 0x00E8 =>
            ["dpi", "dpi_stages", "poll", "idle", "low_battery"],
        0x00E0 => ["dpi", "dpi_stages", "poll", "idle", "low_battery", "battery_curve"],
        0x00DD or 0x00E5 or 0x00E6 or 0x00EF or 0x00F0 or 0xB005 or 0xB007 =>
            ["dpi", "dpi_stages", "poll", "idle", "low_battery"],
        0x00E2 or 0x00E3 =>
            ["dpi", "dpi_stages", "poll", "idle", "low_battery",
             "scroll_mode", "scroll_acceleration", "scroll_smart_reel"],
        0x00EA or 0x00EB => ["dpi", "dpi_stages", "poll", "idle", "low_battery"],
        // This directory's main declares productId:163 (00A3), not target 00A2.
        0x00A2 => [],
        0xB00A or 0xB00B =>
            ["dpi", "dpi_stages", "poll", "idle", "low_battery",
             "scroll_mode", "scroll_acceleration", "scroll_smart_reel", "brightness", "effect", "custom_frame"],
        _ => [],
    }).ToFrozenSet(StringComparer.Ordinal);

    internal static bool IsMiddlewareMouseReadOnly(ushort productId) => productId == 0x00A2;

    // The inherited 35K matrix frames returned busy on this family; keep the lighting
    // gate independent of the USB protocol-25 battery command selection.
    private static bool SuppressesUnverifiedMouseLighting(ushort productId) =>
        productId is 0x00E2 or 0x00E3 or 0x00EA or 0x00EB;

    private static bool IsWriteCapability(string capability) =>
        capability.StartsWith("set_", StringComparison.Ordinal) || capability is "add_macro" or "delete_macro";

    private static bool IsWriteBuilder(string builder) =>
        !builder.Contains("_get_", StringComparison.Ordinal) &&
        (builder.Contains("set_", StringComparison.Ordinal) ||
         builder.Contains("_effect_", StringComparison.Ordinal) ||
         builder.Contains("_brightness", StringComparison.Ordinal));

    private static bool Matches(string group, string value) => group switch
    {
        "dpi" => value.Contains("dpi_xy", StringComparison.Ordinal),
        "dpi_stages" => value.Contains("dpi_stages", StringComparison.Ordinal),
        "poll" => value.Contains("poll_rate", StringComparison.Ordinal) ||
            value.Contains("polling_rate", StringComparison.Ordinal),
        "idle" => value.Contains("idle_time", StringComparison.Ordinal),
        "low_battery" => value.Contains("low_battery", StringComparison.Ordinal),
        "battery_curve" => value.Contains("battery_discharge_curve", StringComparison.Ordinal),
        "scroll_mode" => value.Contains("scroll_mode", StringComparison.Ordinal),
        "scroll_acceleration" => value.Contains("scroll_acceleration", StringComparison.Ordinal),
        "scroll_smart_reel" => value.Contains("scroll_smart_reel", StringComparison.Ordinal),
        "brightness" => value.Contains("brightness", StringComparison.Ordinal),
        "effect" => value.Contains("effect", StringComparison.Ordinal),
        "custom_frame" => value.Contains("custom_frame", StringComparison.Ordinal) || value == "set_key_row",
        _ => false,
    };

    // Some model and dongle rows declare only legacy polling despite bundle evidence for 00:C0/40.
    // A stock 00DF stays legacy; only the connection policy can upgrade it on an accelerated master.
    private static void ApplyHighRateOverrides(IDictionary<ushort, RazerHidDeviceDefinition> devices)
    {
        foreach (var id in Polling.HighRateOverrides)
            if (devices.TryGetValue(id, out var device)) devices[id] = WithHighRatePolling(device);
    }

    internal static RazerHidDeviceDefinition WithHighRatePolling(RazerHidDeviceDefinition device)
    {
        var transactions = new Dictionary<string, byte>(device.Transactions, StringComparer.Ordinal)
        {
            ["razer_chroma_misc_get_polling_rate2"] = Polling.Transaction,
            ["razer_chroma_misc_set_polling_rate2"] = Polling.Transaction,
        };
        var prefixes = new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>(
            device.BuilderArgumentPrefixes, StringComparer.Ordinal)
        {
            ["razer_chroma_misc_get_polling_rate2"] = [new ReadOnlyMemory<byte>([Polling.Profile])],
            ["razer_chroma_misc_set_polling_rate2"] = [new ReadOnlyMemory<byte>([Polling.Profile])],
        };
        var commandSizes = new Dictionary<string, byte>(device.CommandSizes, StringComparer.Ordinal)
        {
            ["razer_chroma_misc_get_polling_rate2"] = Polling.Size,
            ["razer_chroma_misc_set_polling_rate2"] = Polling.Size,
        };

        return new RazerHidDeviceDefinition(
            device.ProductId,
            device.DisplayName,
            device.Category,
            device.SourceCapabilities,
            device.MaximumDpi,
            device.PollingRates,
            device.MatrixDimensions,
            device.DeviceWait,
            transactions,
            prefixes,
            device.DefaultStorage,
            device.DefaultLedZone,
            device.CommandSequences,
            commandSizes,
            // Rebuilding the definition must not drop evidence the bundle already gave us.
            device.SupportsIndependentDpi,
            device.UsesP1DpiScale,
            device.UsesLegacyInfo,
            device.UsesDynamicTransactions,
            device.WaveAxis);
    }
}
