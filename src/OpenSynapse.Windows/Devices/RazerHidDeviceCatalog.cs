using System.Collections.ObjectModel;
using System.Collections.Frozen;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerHidMatrixDimensions(byte Rows, byte Columns);

/// <summary>
/// The axis a device's Wave effect travels along. The wire direction ids differ per axis:
/// left/right is 1/2, up/down is 3/4, and clockwise/counter-clockwise is 1/2. The value
/// comes from the product bundle's <c>WAVE_DIRECTION</c> declaration.
/// </summary>
public enum RazerWaveDirectionAxis
{
    Unknown,
    LeftRight,
    UpDown,
    Clockwise,
}

internal sealed record RazerHidCommandStep(byte TransactionId, byte FixedArgument0);

public sealed class RazerHidDeviceDefinition
{
    internal RazerHidDeviceDefinition(
        ushort productId,
        string displayName,
        DeviceCategory category,
        IReadOnlySet<string> capabilities,
        int? maximumDpi,
        IReadOnlyList<int> pollingRates,
        RazerHidMatrixDimensions? matrixDimensions,
        TimeSpan deviceWait,
        IReadOnlyDictionary<string, byte> transactions,
        IReadOnlyDictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>> builderArgumentPrefixes,
        RazerHidStorage defaultStorage,
        RazerHidLedZone defaultLedZone,
        IReadOnlyDictionary<string, IReadOnlyList<RazerHidCommandStep>> commandSequences,
        IReadOnlyDictionary<string, byte>? commandSizes = null,
        bool supportsIndependentDpi = true,
        bool usesP1DpiScale = false,
        bool usesLegacyInfo = false,
        bool usesDynamicTransactions = false,
        RazerWaveDirectionAxis waveAxis = RazerWaveDirectionAxis.Unknown)
    {
        ProductId = productId;
        DisplayName = displayName;
        Category = category;
        SourceCapabilities = capabilities;
        MaximumDpi = maximumDpi;
        PollingRates = pollingRates;
        MatrixDimensions = matrixDimensions;
        LayoutSupport = RazerHidLayoutCatalog.GetSupport(matrixDimensions, capabilities.Contains("set_key_row"));
        DeviceWait = deviceWait;
        Transactions = transactions;
        BuilderArgumentPrefixes = builderArgumentPrefixes;
        DefaultStorage = defaultStorage;
        DefaultLedZone = defaultLedZone;
        CommandSequences = commandSequences;
        CommandSizes = commandSizes ?? FrozenDictionary<string, byte>.Empty;
        SupportsIndependentDpi = supportsIndependentDpi;
        UsesP1DpiScale = usesP1DpiScale;
        UsesLegacyInfo = usesLegacyInfo;
        UsesDynamicTransactions = usesDynamicTransactions;
        WaveAxis = waveAxis;
    }

    public const ushort VendorId = 0x1532;
    public ushort ProductId { get; }
    public string DisplayName { get; }
    public DeviceCategory Category { get; }
    public bool UsesReceiverIndicatorModes => Category == DeviceCategory.Mouse;
    // These are the dongleId values declared by the mouse middleware, not the wired siblings.
    public bool HasReceiverIndicator => RazerDeviceTraits.ReceiverIndicator.Contains(ProductId);
    internal IReadOnlySet<string> SourceCapabilities { get; }
    public int? MaximumDpi { get; }
    public int DpiStep => RazerDeviceTraits.DpiStep(ProductId);
    public IReadOnlyList<int> PollingRates { get; }
    public RazerHidMatrixDimensions? MatrixDimensions { get; }
    public RazerHidLayoutSupport LayoutSupport { get; }
    public TimeSpan DeviceWait { get; }
    public RazerHidStorage DefaultStorage { get; }
    public RazerHidLedZone DefaultLedZone { get; }
    internal IReadOnlyDictionary<string, byte> Transactions { get; }
    internal IReadOnlyDictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>> BuilderArgumentPrefixes { get; }
    internal IReadOnlyDictionary<string, IReadOnlyList<RazerHidCommandStep>> CommandSequences { get; }
    internal IReadOnlyDictionary<string, byte> CommandSizes { get; }
    internal bool SupportsIndependentDpi { get; }
    internal bool UsesP1DpiScale { get; }
    internal bool UsesLegacyInfo { get; }
    internal bool UsesDynamicTransactions { get; }
    public RazerWaveDirectionAxis WaveAxis { get; }

    internal bool HasSourceCapability(string capability) => SourceCapabilities.Contains(capability);

    internal byte GetRequiredTransaction(string builderName) =>
        Transactions.TryGetValue(builderName, out var transactionId)
            ? transactionId
            : throw new NotSupportedException(
                $"RazerHid device 1532:{ProductId:X4} has no unambiguous transaction for '{builderName}'.");

    internal RazerHidDeviceDefinition WithDisplayName(string displayName) =>
        new(ProductId, displayName, Category, SourceCapabilities, MaximumDpi, PollingRates,
            MatrixDimensions, DeviceWait, Transactions, BuilderArgumentPrefixes, DefaultStorage,
            DefaultLedZone, CommandSequences, CommandSizes, SupportsIndependentDpi, UsesP1DpiScale,
            UsesLegacyInfo, UsesDynamicTransactions, WaveAxis);

    internal RazerHidDeviceDefinition WithPollingRates(IReadOnlyList<int> pollingRates) =>
        new(ProductId, DisplayName, Category, SourceCapabilities, MaximumDpi, pollingRates,
            MatrixDimensions, DeviceWait, Transactions, BuilderArgumentPrefixes, DefaultStorage,
            DefaultLedZone, CommandSequences, CommandSizes, SupportsIndependentDpi, UsesP1DpiScale,
            UsesLegacyInfo, UsesDynamicTransactions, WaveAxis);

    internal RazerHidDeviceDefinition WithCapabilitiesAndTransactions(
        IReadOnlySet<string> capabilities,
        IReadOnlyDictionary<string, byte> transactions) =>
        new(ProductId, DisplayName, Category, capabilities, MaximumDpi, PollingRates,
            MatrixDimensions, DeviceWait, transactions, BuilderArgumentPrefixes, DefaultStorage,
            DefaultLedZone, CommandSequences, CommandSizes, SupportsIndependentDpi, UsesP1DpiScale,
            UsesLegacyInfo, UsesDynamicTransactions, WaveAxis);

    internal byte GetRequiredFixedArgument(string builderName, int argumentIndex)
    {
        if (argumentIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(argumentIndex));
        }
        if (!BuilderArgumentPrefixes.TryGetValue(builderName, out var prefixes))
        {
            throw new NotSupportedException(
                $"RazerHid device 1532:{ProductId:X4} has no fixed arguments for '{builderName}'.");
        }
        var values = prefixes
            .Where(prefix => prefix.Length > argumentIndex)
            .Select(prefix => prefix.Span[argumentIndex])
            .Distinct()
            .ToArray();
        return values.Length == 1
            ? values[0]
            : throw new NotSupportedException(
                $"RazerHid device 1532:{ProductId:X4} has no single fixed argument {argumentIndex} for '{builderName}'.");
    }

    internal byte? GetFixedArgumentOrNull(string builderName, int argumentIndex) =>
        BuilderArgumentPrefixes.ContainsKey(builderName)
            ? GetRequiredFixedArgument(builderName, argumentIndex)
            : null;

    internal byte GetCommandSize(string builderName, byte fallback) =>
        CommandSizes.TryGetValue(builderName, out var size) ? size : fallback;
}

public sealed partial class RazerHidDeviceCatalog
{
    internal const string SourceCommit = "477f4d6d3ab7e9deb6310d5bd3742560c5cbe80d";
    private const int ExpectedDeviceCount = 264;
    private static readonly ushort[] ReservedProductIds = [0x02C6];
    private static readonly HashSet<ushort> MappingProductIds = [];
    private static readonly HashSet<ushort> SiblingReadProbes = [];
    private static readonly string[] ResourceSuffixes =
    [
        ".Devices.RazerHid.accessories.json",
        ".Devices.RazerHid.keyboards.json",
        ".Devices.RazerHid.laptops.json",
        ".Devices.RazerHid.mice.json",
    ];
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
    private static readonly Lazy<RazerHidDeviceCatalog> BuiltInValue = new(LoadBuiltIn);
    private readonly IReadOnlyDictionary<ushort, RazerHidDeviceDefinition> _byProductId;

    private RazerHidDeviceCatalog(IReadOnlyDictionary<ushort, RazerHidDeviceDefinition> byProductId)
    {
        _byProductId = byProductId;
        Devices = new ReadOnlyCollection<RazerHidDeviceDefinition>(
            byProductId.Values.OrderBy(device => device.ProductId).ToArray());
    }

    public static RazerHidDeviceCatalog BuiltIn => BuiltInValue.Value;
    public IReadOnlyList<RazerHidDeviceDefinition> Devices { get; }

    internal static bool IsLeviathanV2X(ushort productId) => productId == LeviathanV2XProtocol.ProductId;

    // 00C4's 6120 chunk reads the mouse with 00:87, separately from the dock version.
    // Viper V3 HyperSpeed also returns the patch here (2.0.2.0 vs 2.0 on 00:81).
    // Both Pro Click V2 bundles use the same four-byte mouse query (module 12844).
    internal static bool UsesExtendedFirmwareVersion(ushort productId) =>
        RazerDeviceTraits.ExtendedFirmware.Contains(RazerProductAliases.Canonical(productId));

    /// <summary>
    /// Known middleware mapping products. This is a hint for diagnostics and tests; the
    /// runtime button-list probe decides whether the mapping page is exposed.
    /// </summary>
    internal static bool HasOnboardMapping(ushort productId)
    {
        _ = BuiltIn;
        return MappingProductIds.Contains(productId);
    }

    internal static bool IsReadProbe(RazerHidDeviceDefinition device)
    {
        _ = BuiltIn;
        return device.UsesLegacyInfo || SiblingReadProbes.Contains(device.ProductId);
    }

    public RazerHidDeviceDefinition? Find(ushort vendorId, ushort productId) =>
        vendorId == RazerHidDeviceDefinition.VendorId
            ? _byProductId.GetValueOrDefault(productId)
            : null;

    private static RazerHidDeviceCatalog LoadBuiltIn()
    {
        var assembly = typeof(RazerHidDeviceCatalog).Assembly;
        var resourceNames = assembly.GetManifestResourceNames();
        var devices = new Dictionary<ushort, RazerHidDeviceDefinition>();

        foreach (var suffix in ResourceSuffixes)
        {
            var resourceName = resourceNames.SingleOrDefault(name => name.EndsWith(suffix, StringComparison.Ordinal))
                ?? throw new InvalidOperationException($"Missing embedded RazerHid catalog resource '{suffix}'.");
            using var stream = assembly.GetManifestResourceStream(resourceName)
                ?? throw new InvalidOperationException($"Cannot open embedded RazerHid catalog resource '{resourceName}'.");
            var document = JsonSerializer.Deserialize<CatalogDocument>(stream, JsonOptions)
                ?? throw new InvalidOperationException($"RazerHid catalog '{resourceName}' is empty.");
            AddDocument(document, resourceName, devices);
        }

        if (devices.Count != ExpectedDeviceCount)
        {
            throw new InvalidOperationException(
                $"RazerHid catalog contains {devices.Count} devices; expected {ExpectedDeviceCount}.");
        }
        if (ReservedProductIds.Any(devices.ContainsKey))
        {
            throw new InvalidOperationException("RazerHid catalog claims an existing Blade product ID.");
        }

        AddLocallyAdmittedDevices(devices);
        AddReceiverIndicatorCommands(devices);
        ApplyKeyboardPollingCapabilities(devices);

        return new RazerHidDeviceCatalog(devices);
    }

    private static void AddReceiverIndicatorCommands(IDictionary<ushort, RazerHidDeviceDefinition> devices)
    {
        // The product bundle owns these commands, but Synapse sends them to its dongleId.
        foreach (var receiver in devices.Values.Where(device => device.HasReceiverIndicator).ToArray())
        {
            if (!devices.TryGetValue(RazerProductAliases.Canonical(receiver.ProductId), out var product)) continue;
            var capabilities = new HashSet<string>(receiver.SourceCapabilities, StringComparer.Ordinal);
            var transactions = new Dictionary<string, byte>(receiver.Transactions, StringComparer.Ordinal);
            foreach (var capability in new[] { "get_indicator_led_configuration", "set_indicator_led_configuration" })
            {
                var builder = "razer_chroma_misc_" + capability;
                if (!product.Transactions.TryGetValue(builder, out var transaction)) continue;
                transactions.TryAdd(builder, transaction);
                capabilities.Add(capability);
            }
            devices[receiver.ProductId] = receiver.WithCapabilitiesAndTransactions(capabilities, transactions);
        }
    }

    private static void AddDocument(
        CatalogDocument document,
        string sourceName,
        IDictionary<ushort, RazerHidDeviceDefinition> output)
    {
        if (document.SchemaVersion != 1 ||
            document.Source.Repository != "openrazer/openrazer" ||
            document.Source.Commit != SourceCommit)
        {
            throw new InvalidOperationException($"RazerHid catalog '{sourceName}' has an unsupported schema or source.");
        }

        AddDevices(document.Devices, document.CapabilitySets, sourceName, output);
    }

    private static void AddDevices(
        CatalogDevice[] entries, Dictionary<string, string[]> capabilitySets, string sourceName,
        IDictionary<ushort, RazerHidDeviceDefinition> output, bool fillMissing = false)
    {
        foreach (var device in entries)
        {
            if (!ushort.TryParse(device.ProductId, System.Globalization.NumberStyles.HexNumber, null, out var productId) ||
                string.IsNullOrWhiteSpace(device.DisplayName) ||
                !capabilitySets.TryGetValue(device.CapabilitySet, out var capabilities) ||
                device.WaitMicroseconds is < 0 or > 1_000_000 ||
                device.AmbiguousTransactions.Intersect(device.Transactions.Keys, StringComparer.Ordinal).Any() ||
                device.AmbiguousTransactions.Intersect(device.CommandSequences.Keys, StringComparer.Ordinal).Any() ||
                device.Transactions.Keys.Intersect(device.CommandSequences.Keys, StringComparer.Ordinal).Any())
            {
                throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains an invalid device entry.");
            }

            if (fillMissing && output.ContainsKey(productId)) continue;
            var capabilitySet = capabilities.ToFrozenSet(StringComparer.Ordinal);
            if (capabilitySet.Count != capabilities.Length || capabilitySet.Any(string.IsNullOrWhiteSpace))
            {
                throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains invalid capabilities.");
            }
            var transactions = new Dictionary<string, byte>(StringComparer.Ordinal);
            foreach (var (builder, value) in device.Transactions)
            {
                if (string.IsNullOrWhiteSpace(builder) ||
                    !byte.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out var transactionId))
                {
                    throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains an invalid transaction.");
                }
                transactions.Add(builder, transactionId);
            }

            var builderArgumentPrefixes = new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>(StringComparer.Ordinal);
            foreach (var (builder, values) in device.BuilderArgumentPrefixes)
            {
                if (string.IsNullOrWhiteSpace(builder) || values.Length == 0)
                {
                    throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains invalid builder arguments.");
                }
                var prefixes = values.Select(value =>
                {
                    try
                    {
                        var bytes = Convert.FromHexString(value);
                        return bytes.Length is > 0 and <= 80
                            ? new ReadOnlyMemory<byte>(bytes)
                            : throw new FormatException();
                    }
                    catch (FormatException)
                    {
                        throw new InvalidOperationException(
                            $"RazerHid catalog '{sourceName}' contains invalid builder arguments.");
                    }
                }).ToArray();
                builderArgumentPrefixes.Add(builder, Array.AsReadOnly(prefixes));
            }

            CompleteClassicLedFacts(productId, capabilitySet, transactions, builderArgumentPrefixes);

            var commandSequences = new Dictionary<string, IReadOnlyList<RazerHidCommandStep>>(StringComparer.Ordinal);
            foreach (var (builder, steps) in device.CommandSequences)
            {
                if (string.IsNullOrWhiteSpace(builder) || steps.Length < 2 ||
                    steps.Any(step =>
                        !byte.TryParse(step.TransactionId, System.Globalization.NumberStyles.HexNumber, null, out _) ||
                        !byte.TryParse(step.FixedArgument0, System.Globalization.NumberStyles.HexNumber, null, out _)))
                {
                    throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains an invalid command sequence.");
                }
                commandSequences.Add(builder, Array.AsReadOnly(steps.Select(step => new RazerHidCommandStep(
                    byte.Parse(step.TransactionId, System.Globalization.NumberStyles.HexNumber),
                    byte.Parse(step.FixedArgument0, System.Globalization.NumberStyles.HexNumber))).ToArray()));
            }

            var commandSizes = new Dictionary<string, byte>(StringComparer.Ordinal);
            foreach (var (builder, value) in device.CommandSizes ?? [])
            {
                if (string.IsNullOrWhiteSpace(builder) ||
                    !transactions.ContainsKey(builder) ||
                    !byte.TryParse(value, System.Globalization.NumberStyles.HexNumber, null, out var size) ||
                    size is 0 or > 80)
                {
                    throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains invalid command sizes.");
                }
                commandSizes.Add(builder, size);
            }

            RazerHidMatrixDimensions? matrix = device.MatrixDimensions switch
            {
                null => null,
                [> 0 and <= byte.MaxValue, > 0 and <= byte.MaxValue] dimensions =>
                    new((byte)dimensions[0], (byte)dimensions[1]),
                _ => throw new InvalidOperationException($"RazerHid catalog '{sourceName}' contains invalid matrix dimensions."),
            };
            var waveAxis = device.WaveDirection switch
            {
                null => RazerWaveDirectionAxis.Unknown,
                "LeftRight" => RazerWaveDirectionAxis.LeftRight,
                "UpDown" => RazerWaveDirectionAxis.UpDown,
                "CWCCW" => RazerWaveDirectionAxis.Clockwise,
                _ => throw new InvalidOperationException(
                    $"RazerHid catalog '{sourceName}' contains an invalid wave direction."),
            };
            var category = ParseCategory(device.Category);
            if (category == DeviceCategory.Laptop)
            {
                transactions.Remove("razer_chroma_misc_get_indicator_led_configuration");
                transactions.Remove("razer_chroma_misc_set_indicator_led_configuration");
            }
            var definition = new RazerHidDeviceDefinition(
                productId, device.DisplayName.Trim(), category, capabilitySet,
                device.MaximumDpi, Array.AsReadOnly(device.PollRates ?? []), matrix,
                TimeSpan.FromMicroseconds(device.WaitMicroseconds),
                transactions.ToFrozenDictionary(StringComparer.Ordinal),
                builderArgumentPrefixes.ToFrozenDictionary(StringComparer.Ordinal),
                ParseStorage(device.DefaultStorage), ParseLedZone(device.DefaultLedZone),
                commandSequences.ToFrozenDictionary(StringComparer.Ordinal),
                commandSizes.ToFrozenDictionary(StringComparer.Ordinal),
                usesDynamicTransactions: device.DynamicTransactions ?? false,
                waveAxis: waveAxis);
            if (!output.TryAdd(productId, definition))
            {
                throw new InvalidOperationException($"Duplicate RazerHid product ID 1532:{productId:X4}.");
            }
        }
    }

    private static readonly PackJson Extras = TrustedHidData.Load("razer-catalog-extras").Object(
        "devices", "capabilitySets", "probes", "aliases", "onboardMapping");

    private static void AddLocallyAdmittedDevices(IDictionary<ushort, RazerHidDeviceDefinition> devices)
    {
        // DeathAdder 2000 RZ01-0145 ships as 1532:004F, which RazerHid catalogues. Two
        // independent USB ID databases also report 1532:005F as the same product, and
        // 1532:004D as a Cynosa Pro bundle variant. Upstream defines no entry for either,
        // so a 005F owner currently gets no device page at all.
        foreach (var probe in Extras["probes"].Array(0, 64))
        {
            var productId = probe.Object("pid", "sibling")["pid"].HexId();
            if (!devices.TryGetValue(probe["sibling"].HexId(), out var sibling) ||
                devices.ContainsKey(productId))
            {
                continue;
            }

            // An explicit read allowlist, not a write denylist. A builder this file has not
            // seen must default to excluded, so a future RazerHid entry cannot leak a write
            // into the probe.
            string[] readBuilders =
            [
                "razer_chroma_standard_get_firmware_version",
                "razer_chroma_standard_get_serial",
                "razer_chroma_standard_get_device_mode",
                "razer_chroma_misc_get_dpi_xy",
                "razer_chroma_misc_get_polling_rate",
                "razer_chroma_standard_get_led_brightness",
            ];
            var readOnly = sibling.Transactions
                .Where(entry => readBuilders.Contains(entry.Key, StringComparer.Ordinal))
                .ToFrozenDictionary(StringComparer.Ordinal);
            var readOnlyPrefixes = sibling.BuilderArgumentPrefixes
                .Where(entry => readOnly.ContainsKey(entry.Key))
                .ToFrozenDictionary(StringComparer.Ordinal);
            var readOnlyCommandSizes = sibling.CommandSizes
                .Where(entry => readOnly.ContainsKey(entry.Key))
                .ToFrozenDictionary(StringComparer.Ordinal);

            devices.Add(productId, new RazerHidDeviceDefinition(
                productId,
                $"{sibling.DisplayName} (read-only probe)",
                sibling.Category,
                sibling.SourceCapabilities,
                sibling.MaximumDpi,
                Array.AsReadOnly(Array.Empty<int>()), // Read-only probe: no writable ladder.
                sibling.MatrixDimensions,
                sibling.DeviceWait,
                readOnly,
                readOnlyPrefixes,
                sibling.DefaultStorage,
                sibling.DefaultLedZone,
                new Dictionary<string, IReadOnlyList<RazerHidCommandStep>>(),
                readOnlyCommandSizes));
            SiblingReadProbes.Add(productId);
        }

        // Local identity/Chroma (054A) and single-profile mouse (00B8) rows use the same
        // catalog validation without claiming to be part of the pinned upstream snapshot.
        AddDevices(Extras["devices"].Element.Deserialize<CatalogDevice[]>(JsonOptions)!,
            Extras["capabilitySets"].Element.Deserialize<Dictionary<string, string[]>>(JsonOptions)!,
            Extras.Path, devices, fillMissing: true);
        foreach (var alias in Extras["aliases"].Array(0, 64)) AddAlias(alias);
        AddMiddlewareMice();
        ApplyHighRateOverrides(devices);

        AddLegacyReadProbes(devices);

        // The official 00AA bundle declares productId 170 and dongleId 171 with
        // isOBMDevice:true, so both wired and wireless identities expose the OBM pages.
        MappingProductIds.UnionWith(Extras["onboardMapping"].Array(0, 64).Select(id => id.HexId()));

        void AddMiddlewareMice()
        {
            foreach (var (product, entry) in MiddlewareMice)
            {
                if (devices.ContainsKey(product) || !devices.TryGetValue(entry["sibling"].HexId(), out var sibling))
                    continue;

                // The Orochi V2 curve pair comes from a separate sibling, still subject to the same write filter.
                if (entry.Has("batteryCurve") && devices.TryGetValue(entry["batteryCurve"].HexId(), out var source))
                    sibling = MergeBatteryCurve(sibling, source);

                devices.Add(product, CreateMiddlewareMouseDefinition(sibling, product, entry));
                MappingProductIds.Add(product);
            }

            RazerHidDeviceDefinition MergeBatteryCurve(
                RazerHidDeviceDefinition target, RazerHidDeviceDefinition source)
            {
                if (!source.Transactions.TryGetValue("razer_chroma_misc_get_battery_discharge_curve", out var get) ||
                    !source.Transactions.TryGetValue("razer_chroma_misc_set_battery_discharge_curve", out var set))
                {
                    return target;
                }

                var capabilities = new HashSet<string>(target.SourceCapabilities, StringComparer.Ordinal)
                {
                    "get_battery_discharge_curve",
                    "set_battery_discharge_curve",
                };
                var transactions = new Dictionary<string, byte>(target.Transactions, StringComparer.Ordinal)
                {
                    ["razer_chroma_misc_get_battery_discharge_curve"] = get,
                    ["razer_chroma_misc_set_battery_discharge_curve"] = set,
                };
                return target.WithCapabilitiesAndTransactions(capabilities, transactions);
            }
        }

        void AddAlias(PackJson alias)
        {
            alias.Object("pid", "sibling", "name", "legacyPolling");
            var productId = alias["pid"].HexId();
            if (!devices.TryGetValue(alias["sibling"].HexId(), out var sibling) ||
                devices.ContainsKey(productId))
            {
                return;
            }

            var transactions = sibling.Transactions;
            var pollingRates = sibling.PollingRates;
            var commandSequences = sibling.CommandSequences;
            var commandSizes = sibling.CommandSizes;
            var prefixes = sibling.BuilderArgumentPrefixes;
            // Stock SE wireless firmware rejects the high-rate pair even though its sibling supports it.
            if (alias.Has("legacyPolling"))
            {
                var legacy = alias["legacyPolling"].Object("transaction", "rates");
                var transaction = legacy["transaction"].Byte();
                var legacyTransactions = sibling.Transactions
                    .Where(entry => entry.Key is not
                        ("razer_chroma_misc_get_polling_rate2" or "razer_chroma_misc_set_polling_rate2"))
                    .ToDictionary(entry => entry.Key, entry => entry.Value, StringComparer.Ordinal);
                legacyTransactions["razer_chroma_misc_get_polling_rate"] = transaction;
                legacyTransactions["razer_chroma_misc_set_polling_rate"] = transaction;
                transactions = legacyTransactions.ToFrozenDictionary(StringComparer.Ordinal);
                pollingRates = Array.AsReadOnly(legacy["rates"].Array(1, 16).Select(rate => rate.Integer(1, 1000)).ToArray());
                commandSequences = sibling.CommandSequences
                    .Where(entry => entry.Key != "razer_chroma_misc_set_polling_rate2")
                    .ToFrozenDictionary(StringComparer.Ordinal);
                // A command size is only valid for a command the device declares.
                commandSizes = sibling.CommandSizes
                    .Where(entry => entry.Key is not
                        ("razer_chroma_misc_get_polling_rate2" or "razer_chroma_misc_set_polling_rate2"))
                    .ToFrozenDictionary(StringComparer.Ordinal);
                prefixes = sibling.BuilderArgumentPrefixes
                    .Where(entry => entry.Key is not
                        ("razer_chroma_misc_get_polling_rate2" or "razer_chroma_misc_set_polling_rate2"))
                    .ToFrozenDictionary(StringComparer.Ordinal);
            }

            devices.Add(productId, new RazerHidDeviceDefinition(
                productId,
                alias["name"].Text(),
                sibling.Category,
                sibling.SourceCapabilities,
                sibling.MaximumDpi,
                pollingRates,
                sibling.MatrixDimensions,
                sibling.DeviceWait,
                transactions,
                prefixes,
                sibling.DefaultStorage,
                sibling.DefaultLedZone,
                commandSequences,
                commandSizes,
                sibling.SupportsIndependentDpi,
                sibling.UsesP1DpiScale,
                sibling.UsesLegacyInfo,
                sibling.UsesDynamicTransactions,
                sibling.WaveAxis));
        }
    }

    private static void CompleteClassicLedFacts(
        ushort productId,
        IReadOnlySet<string> capabilities,
        IDictionary<string, byte> transactions,
        IDictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>> prefixes)
    {
        ushort[] classicColorMice = [0x001F, 0x0024, 0x0025, 0x0037, 0x003E, 0x003F, 0x0043, 0x0054, 0x005B];
        if (classicColorMice.Contains(productId))
        {
            AddTransaction("razer_chroma_standard_set_led_rgb", 0x3F);
            AddPrefix("razer_chroma_standard_set_led_rgb", new byte[] { 0x01 });
        }

        // Static is the base effect of every lighting family. The generated inventory drops
        // it on many devices even though none/wave/... prove the family exists, so reuse
        // the none builder's transaction and prefixes.
        foreach (var family in new[]
        {
            "razer_chroma_standard_matrix_effect_",
            "razer_chroma_extended_matrix_effect_",
            "razer_chroma_mouse_extended_matrix_effect_",
        })
        {
            if (!transactions.TryGetValue(family + "none", out var noneTransaction) ||
                transactions.ContainsKey(family + "static"))
            {
                continue;
            }
            AddTransaction(family + "static", noneTransaction);
            if (prefixes.TryGetValue(family + "none", out var nonePrefixes))
            {
                foreach (var prefix in nonePrefixes) AddPrefix(family + "static", prefix);
            }
        }

        // RazerHid's Anansi static and macro branches issue these as the second/third
        // report; the source-derived single-builder inventory cannot attribute them.
        if (productId == 0x010F)
        {
            AddTransaction("razer_chroma_standard_set_led_rgb", 0xFF);
            AddPrefix("razer_chroma_standard_set_led_rgb", new byte[] { 0x01, 0x05 });
            AddTransaction("razer_chroma_standard_set_led_blinking", 0xFF);
            AddPrefix("razer_chroma_standard_set_led_blinking", new byte[] { 0x00, 0x07 });
        }

        // Both read handlers use transaction FF; their storage/LED arguments are fixed
        // in the upstream driver even though the call sites have no PID switch.
        if (capabilities.Contains("get_macro_effect"))
        {
            AddTransaction("razer_chroma_standard_get_led_effect", 0xFF);
            AddPrefix("razer_chroma_standard_get_led_effect", new byte[] { 0x01, 0x07 });
        }
        if (capabilities.Contains("get_logo_active"))
        {
            AddTransaction("razer_chroma_standard_get_led_effect", 0xFF);
            AddPrefix("razer_chroma_standard_get_led_effect", new byte[] { 0x01, 0x04 });
        }

        void AddPrefix(string builder, ReadOnlyMemory<byte> prefix)
        {
            if (!prefixes.TryGetValue(builder, out var existing))
            {
                prefixes.Add(builder, Array.AsReadOnly([prefix]));
                return;
            }
            if (!existing.Any(value => value.Span.SequenceEqual(prefix.Span)))
            {
                prefixes[builder] = Array.AsReadOnly(existing.Append(prefix).ToArray());
            }
        }

        void AddTransaction(string builder, byte transactionId)
        {
            if (!transactions.ContainsKey(builder))
            {
                transactions.Add(builder, transactionId);
            }
        }
    }

    private static DeviceCategory ParseCategory(string value) => value switch
    {
        "accessory" => DeviceCategory.Accessory,
        "keyboard" => DeviceCategory.Keyboard,
        "laptop" => DeviceCategory.Laptop,
        "mouse" => DeviceCategory.Mouse,
        "mouse-mat" => DeviceCategory.MouseMat,
        "monitor" => DeviceCategory.Monitor,
        _ => throw new InvalidOperationException($"Unsupported RazerHid category '{value}'."),
    };

    private static RazerHidStorage ParseStorage(string? value) => value switch
    {
        null => RazerHidStorage.Persistent,
        "00" => RazerHidStorage.Temporary,
        "01" => RazerHidStorage.Persistent,
        _ => throw new InvalidOperationException($"Unsupported RazerHid storage '{value}'."),
    };

    private static RazerHidLedZone ParseLedZone(string? value) => value switch
    {
        null => RazerHidLedZone.All,
        "00" => RazerHidLedZone.All,
        "01" => RazerHidLedZone.ScrollWheel,
        "04" => RazerHidLedZone.Logo,
        "05" => RazerHidLedZone.Backlight,
        "07" => RazerHidLedZone.Macro,
        "08" => RazerHidLedZone.Game,
        "10" => RazerHidLedZone.RightSide,
        "11" => RazerHidLedZone.LeftSide,
        "20" => RazerHidLedZone.Charging,
        "21" => RazerHidLedZone.FastCharging,
        "22" => RazerHidLedZone.FullyCharged,
        _ => throw new InvalidOperationException($"Unsupported RazerHid LED zone '{value}'."),
    };

    private sealed record CatalogDocument(
        int SchemaVersion,
        CatalogSource Source,
        Dictionary<string, string[]> CapabilitySets,
        CatalogDevice[] Devices);

    private sealed record CatalogSource(string Repository, string Commit);

    private sealed record CatalogDevice(
        string ProductId,
        string DisplayName,
        string Category,
        string CapabilitySet,
        int? MaximumDpi,
        int[]? PollRates,
        int[]? MatrixDimensions,
        int WaitMicroseconds,
        Dictionary<string, string> Transactions,
        Dictionary<string, string[]> BuilderArgumentPrefixes,
        string? DefaultStorage,
        string? DefaultLedZone,
        Dictionary<string, CatalogCommandStep[]> CommandSequences,
        Dictionary<string, string>? CommandSizes,
        string[] AmbiguousTransactions,
        bool? DynamicTransactions,
        string? WaveDirection);

    private sealed record CatalogCommandStep(string TransactionId, string FixedArgument0);
}
