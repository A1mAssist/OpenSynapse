using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Protocols;
using Polling = OpenSynapse.Windows.Protocols.RazerHidMouseProtocol.PollingData;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceCatalog
{
    private static readonly PackJson Middleware = TrustedHidData.Load("razer-middleware-mice").Object("writeEvidence", "mice");
    private static readonly FrozenDictionary<ushort, PackJson> MiddlewareMice = Middleware["mice"].Array(1, 256)
        .ToDictionary(row => row.Object("pid", "name", "sibling", "maxDpi", "rates", "writes", "singleAxis",
            "hideLighting", "batteryCurve")["pid"].HexId()).ToFrozenDictionary();

    // No evidence (e.g. 00A2, whose source names 00A3) means no write ladder or probed write capability.
    internal static bool IsMiddlewareMouseReadOnly(ushort productId) =>
        MiddlewareMice.TryGetValue(productId, out var entry) && !entry.Has("writes");

    internal static IReadOnlySet<RazerHidBackendCapability> ApplyWriteEvidence(
        ushort productId, IReadOnlySet<RazerHidBackendCapability> capabilities) =>
        IsMiddlewareMouseReadOnly(productId)
            ? capabilities.Where(c => c.ToString().EndsWith("Read", StringComparison.Ordinal)).ToFrozenSet()
            : capabilities;

    private static RazerHidDeviceDefinition CreateMiddlewareMouseDefinition(
        RazerHidDeviceDefinition sibling, ushort productId, PackJson entry)
    {
        var allowedWrites = entry.Has("writes")
            ? Middleware["writeEvidence"][entry["writes"].Identifier()].Array(1, 32).Select(group => group.Text()).ToArray()
            : Array.Empty<string>();
        var pollingRates = entry["rates"].Array(0, 16).Select(rate => rate.Integer(1, 8000)).ToArray();
        // The inherited 35K matrix reports returned busy on V4 hardware.
        var hideLighting = entry.Has("hideLighting") && entry["hideLighting"].Boolean();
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
        return new RazerHidDeviceDefinition(productId, entry["name"].Text(), sibling.Category, sourceCapabilities,
            entry["maxDpi"].Integer(1, ushort.MaxValue), Array.AsReadOnly(allowedWrites.Length == 0 ? [] : pollingRates),
            hideLighting ? null : sibling.MatrixDimensions, sibling.DeviceWait, transactions, prefixes,
            sibling.DefaultStorage, sibling.DefaultLedZone, commandSequences, commandSizes,
            supportsIndependentDpi: !entry.Has("singleAxis") || !entry["singleAxis"].Boolean());

        bool ExcludeLighting(string name) => hideLighting &&
            (name.Contains("brightness", StringComparison.Ordinal) || name.Contains("effect", StringComparison.Ordinal) ||
             name.Contains("led", StringComparison.Ordinal) || name.Contains("matrix", StringComparison.Ordinal) ||
             name == "set_key_row");

        static bool IsCurrentDpiReadCapability(string name) =>
            name is "get_dpi_xy" or "get_dpi_xy_byte";

        static bool IsCurrentDpiReadBuilder(string name) =>
            name == RazerFeatureReport.Operations.GetDpi.Name || name == RazerFeatureReport.Operations.GetScaledDpi.Name;
    }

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
            [Polling.Extended.Get.Name] = Polling.Transaction,
            [Polling.Extended.Set.Name] = Polling.Transaction,
        };
        var prefixes = new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>(
            device.BuilderArgumentPrefixes, StringComparer.Ordinal)
        {
            [Polling.Extended.Get.Name] = [new ReadOnlyMemory<byte>([Polling.Profile])],
            [Polling.Extended.Set.Name] = [new ReadOnlyMemory<byte>([Polling.Profile])],
        };
        var commandSizes = new Dictionary<string, byte>(device.CommandSizes, StringComparer.Ordinal)
        {
            [Polling.Extended.Get.Name] = Polling.Size,
            [Polling.Extended.Set.Name] = Polling.Size,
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
