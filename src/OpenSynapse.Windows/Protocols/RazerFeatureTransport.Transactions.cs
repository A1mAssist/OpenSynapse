using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    [Flags]
    private enum CatalogFact : ulong
    {
        Child = 1, Distinct = 2, Host = 4, HostKeyboard = 8, ChildKeyboard = 16, UnknownChild = 32,
        CatalogKeyboard = 64, Matrix = 128, Controller = 256, Dual = 512, Mouse = 1024, Dynamic = 2048,
    }

    internal static bool UsesMouseDockLinker(string devicePath) => PhysicalMatch(devicePath, "dock");
    internal static bool UsesPinnedStandardTransaction(string devicePath) => PhysicalMatch(devicePath, "pinned");

    private static bool PhysicalMatch(string devicePath, string condition) =>
        DeviceIdParser.TryParse(devicePath, out var vendor, out var product) && Routing.Matches(new(vendor, product), condition);

    private static TimeSpan BatchDelay(ushort? productId) =>
        Retry.BatchDelay(productId is { } id && RazerHidLightingProtocol.RequiresRowPacing(id));

    // Keep physical, addressed and canonical IDs distinct: an alias is not a second receiver child.
    private static HidTransactionRules.Decision Route(string devicePath, ushort? logicalProductId,
        byte requested, byte commandClass, byte commandId)
    {
        DeviceIdParser.TryParse(devicePath, out var vendor, out var physical);
        var addressed = logicalProductId ?? physical;
        var product = RazerProductAliases.Canonical(addressed);
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(vendor, product);
        var family = RazerDeviceRegistry.BuiltIn.Find(vendor, product)?.ProtocolFamily;
        var facts = default(CatalogFact);
        if (addressed != physical) facts |= CatalogFact.Child;
        if (product != RazerProductAliases.Canonical(physical)) facts |= CatalogFact.Distinct;
        if (RazerDualDongleCatalog.CanHost(physical)) facts |= CatalogFact.Host;
        if (RazerDualDongleCatalog.CategoryOf(physical) == DeviceCategory.Keyboard) facts |= CatalogFact.HostKeyboard;
        var category = RazerDualDongleCatalog.CategoryOf(addressed);
        if (category == DeviceCategory.Keyboard) facts |= CatalogFact.ChildKeyboard;
        if (category == DeviceCategory.Unknown) facts |= CatalogFact.UnknownChild;
        if (RazerHidDeviceCatalog.BuiltIn.Find(vendor, addressed)?.Category == DeviceCategory.Keyboard) facts |= CatalogFact.CatalogKeyboard;
        if (StudioKeyboardCatalog.TryGet(product, out _)) facts |= CatalogFact.Matrix;
        if (RazerGamepadService.IsSupported(product)) facts |= CatalogFact.Controller;
        if (RazerKeyboardProtocol.UsesDualLinkTransaction(physical)) facts |= CatalogFact.Dual;
        if (definition?.Category == DeviceCategory.Mouse) facts |= CatalogFact.Mouse;
        if (definition?.UsesDynamicTransactions == true) facts |= CatalogFact.Dynamic;
        return Routing.Select(new(vendor, physical, product, family, (ulong)facts, commandClass, commandId, requested));
    }

    internal static byte PrepareTransactionId(
        string devicePath, byte requested, byte commandClass, byte commandId, ref int sequence,
        ushort? logicalProductId = null, bool freshDockHandle = false) =>
        Route(devicePath, logicalProductId, requested, commandClass, commandId).Apply(requested, ref sequence, freshDockHandle);

    private static HidTransactionRules.Decision Route(string devicePath, ushort? logicalProductId, byte[] request) =>
        Route(devicePath, logicalProductId, request[Frame.TransactionOffset], request[CommandClassOffset], request[CommandIdOffset]);

    internal static void PrepareStandardTransaction(
        string devicePath, byte[] request, ushort? logicalProductId = null, bool freshDockHandle = false) =>
        ApplyShared(devicePath, logicalProductId, request, Route(devicePath, logicalProductId, request), freshDockHandle);

    private static void ApplyShared(string devicePath, ushort? logicalProductId, byte[] request,
        HidTransactionRules.Decision route, bool fresh)
    {
        // Distinct children keep a sequence across handle opens without consuming the parent's counter.
        var key = route.Separate ? $"{devicePath}#{logicalProductId:X4}" : devicePath;
        var sequence = _transactionSequences.GetOrAdd(key, static _ => [-1]);
        request[Frame.TransactionOffset] = route.Apply(request[Frame.TransactionOffset], ref sequence[0], fresh && !route.Separate);
    }
}
