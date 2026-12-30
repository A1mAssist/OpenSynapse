using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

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

    // Keep physical, addressed and canonical IDs distinct: an alias is not a second receiver child.
    private static HidTransactionRules.Input CatalogInput(string devicePath, ushort? logicalProductId)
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
        return new(vendor, physical, product, family, (ulong)facts);
    }

    internal static byte PrepareTransactionId(
        string devicePath, byte requested, byte commandClass, byte commandId, ref int sequence,
        ushort? logicalProductId = null, bool freshDockHandle = false) =>
        Routing.Select(CatalogInput(devicePath, logicalProductId) with { Requested = requested, Class = commandClass, Id = commandId })
            .Apply(requested, ref sequence, freshDockHandle);

    internal static void PrepareStandardTransaction(
        string devicePath, byte[] request, ushort? logicalProductId = null, bool freshDockHandle = false)
    {
        int unused = -1;
        Pipeline.Bind(devicePath, logicalProductId).Prepare(request, ref unused, freshDockHandle);
    }

    internal static void PrepareSessionTransaction(
        string devicePath, ushort? logicalProductId, byte[] request, ref int sequence) =>
        Pipeline.Bind(devicePath, logicalProductId, persistent: true).Prepare(request, ref sequence);
}
