using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    internal static bool UsesMouseDockLinker(string devicePath) =>
        DeviceIdParser.TryParse(devicePath, out var vendorId, out var productId) &&
        vendorId == RazerHidDeviceDefinition.VendorId && productId == RazerDockPowerProtocol.ProductId;

    internal static bool UsesPinnedStandardTransaction(string devicePath) =>
        DeviceIdParser.TryParse(devicePath, out var vendorId, out var productId) &&
        vendorId == RazerHidDeviceDefinition.VendorId && Routing.Pinned.Contains(productId);

    // Keep non-lighting commands on their existing device-specific transaction rules.
    private static bool UsesRzDevice25KeyboardCounter(ushort productId, byte commandClass) =>
        commandClass == Lighting.ExtendedClass
            ? RazerHidLightingProtocol.UsesRzDevice25Matrix(productId)
            : StudioKeyboardCatalog.TryGet(productId, out _);

    internal static byte PrepareTransactionId(
        string devicePath, byte requested, byte commandClass, byte commandId, ref int sequence,
        ushort? logicalProductId = null, bool freshDockHandle = false)
    {
        var parsed = DeviceIdParser.TryParse(devicePath, out var vendorId, out var pathProductId);
        var razer = parsed && vendorId == RazerHidDeviceDefinition.VendorId;
        var pairing = Routing.IsPairing(commandClass, commandId);
        var dock = razer && pathProductId == RazerDockPowerProtocol.ProductId;
        // A mouse behind the power dock always uses the low bank, even during pairing.
        if (dock && logicalProductId is { } childProductId && childProductId != pathProductId)
            return NextDockTransactionId(ref sequence);
        if (dock) return NextLinkerId(ref sequence, freshDockHandle, pairing);

        var isHost = razer && RazerDualDongleCatalog.CanHost(pathProductId);
        var transactionProductId = RazerProductAliases.Canonical(logicalProductId ?? pathProductId);
        var rollingKeyboard = razer && UsesRzDevice25KeyboardCounter(transactionProductId, commandClass);

        // rzDevice25Controller rolls 0..30 for every command; 0x1F is not in its sequence.
        if (razer && RazerGamepadService.IsSupported(transactionProductId))
            return NextDockTransactionId(ref sequence);

        if (isHost && logicalProductId is { } linkedChildId &&
            transactionProductId != RazerProductAliases.Canonical(pathProductId))
        {
            // rzDevice25DualLinkKeyboard rolls 0x80 | n; the paired mouse uses 0..30.
            var category = RazerDualDongleCatalog.CategoryOf(linkedChildId);
            if (category == DeviceCategory.Unknown)
            {
                category = rollingKeyboard ? DeviceCategory.Keyboard
                    : RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, linkedChildId)?.Category ?? DeviceCategory.Unknown;
            }

            return category == DeviceCategory.Keyboard
                ? (byte)(Routing.DualPrefix | NextDockTransactionId(ref sequence))
                : NextDockTransactionId(ref sequence);
        }

        if (razer && Routing.Linkers.Contains(pathProductId))
            return NextLinkerId(ref sequence, freshDockHandle, pairing);

        if (parsed && (RazerKeyboardProtocol.UsesDualLinkTransaction(pathProductId) || Routing.RollingKeyboards.Contains(pathProductId)))
        {
            // DualLinkKeyboard clears the high bank only for Scan/Pair.
            var next = rollingKeyboard || Routing.RollingKeyboards.Contains(pathProductId)
                ? NextDockTransactionId(ref sequence) : NextTransactionId(ref sequence);
            return pairing ? next : (byte)(Routing.DualPrefix | next);
        }
        if (isHost && RazerDualDongleCatalog.CategoryOf(pathProductId) == DeviceCategory.Keyboard &&
            Routing.IsLinker(commandClass, commandId))
        {
            // Keyboard hosts outside UsesDualLinkTransaction still steer their linker
            // commands through the DualLinkKeyboard bank.
            return (byte)(Routing.DualPrefix | NextTransactionId(ref sequence));
        }
        if (razer && Routing.DualLinkMice.Contains(transactionProductId))
        {
            // DualLinkMouse keeps ordinary commands low and adds 80 only for Scan/Pair.
            var next = NextDockTransactionId(ref sequence);
            return pairing ? (byte)(Routing.DualPrefix | next) : next;
        }
        if (isHost && Routing.IsLinker(commandClass, commandId))
        {
            // Missing actual classes keep their existing host routing until verified.
            return NextLinkerId(ref sequence, freshDockHandle, pairing: false);
        }
        // 026D main selects LedMatrixBladeWattage -> LedMatrixBlade -> LedMatrix
        // -> rzDevice25; the inherited counter also wraps before 31.
        if (razer && Routing.RollingPanels.Contains(transactionProductId))
            return NextDockTransactionId(ref sequence);
        // rzDevice25 wraps before 31; 0x1F is not part of its rolling sequence.
        if (rollingKeyboard)
            return NextDockTransactionId(ref sequence);
        // Blade laptops inherit the same rzDevice25 counter. The 02C7 firmware latches
        // its 0D:88 current-fan-speed reply with txn 0x1F and then answers every later
        // thermal query with that stale frame once the counter lands on it; wrap before 31.
        if (razer &&
            RazerDeviceRegistry.BuiltIn.Find(vendorId, transactionProductId) is { } manifest &&
            DeviceProtocolFamilies.IsBlade(manifest.ProtocolFamily))
            return NextDockTransactionId(ref sequence);
        // These products' actual middleware classes rotate every request, including
        // DPI builders whose catalog transaction is the OpenRazer FF wildcard.
        if (razer && Routing.RollingMice.Contains(transactionProductId))
            return NextDockTransactionId(ref sequence);
        if (requested == Frame.WildcardTransaction)
        {
            // Preserve the wildcard for unverified classes and pinned compatibility
            // families; a catalog FF alone does not establish a rolling contract.
            var definition = parsed ? RazerHidDeviceCatalog.BuiltIn.Find(vendorId, transactionProductId) : null;
            return definition?.UsesDynamicTransactions == true
                ? definition.Category == DeviceCategory.Mouse
                    ? NextDockTransactionId(ref sequence)
                    : NextTransactionId(ref sequence)
                : requested;
        }
        if (razer && Routing.Wireless.TryGetValue((pathProductId, commandClass, commandId), out var known))
        {
            // OpenRazer overrides the catalog's generic battery transaction for these
            // wireless families: razerkbd_driver.c:739-745 sends 025C charge reads with
            // 0x9F, while razermouse_driver.c:1615-1665 sends the 0088 receiver's charge
            // read with 0x1F. The catalog's 1F/3F values are its generic family defaults.
            return known;
        }
        if (razer && Routing.Pinned.Contains(pathProductId) && Routing.PinnedBanks.Contains(requested))
        {
            // OpenRazer pins these for the wireless BlackWidow V3 Pro / Basilisk Ultimate
            // families; 0x9F/0x3F need high bits. shortcut: 0086/0088 catalog 00 -> 1F per
            // OpenRazer; revisit if a real capture shows 00.
            return requested == 0 ? Routing.ZeroBank : requested;
        }
        return parsed && RazerHidDeviceCatalog.BuiltIn.Find(vendorId, transactionProductId)?.Category == DeviceCategory.Mouse
            ? NextDockTransactionId(ref sequence)
            : NextTransactionId(ref sequence);
    }

    // Linker counters restart on a new handle. A child or a persistent session owns its own sequence.
    private static byte NextLinkerId(ref int sequence, bool fresh, bool pairing)
    {
        if (fresh) sequence = -1;
        var next = NextDockTransactionId(ref sequence);
        return pairing ? next : (byte)(Routing.DockPrefix | next);
    }

    private static byte NextDockTransactionId(ref int sequence) =>
        (byte)(unchecked((uint)Interlocked.Increment(ref sequence)) % Routing.Count);

    internal static void PrepareStandardTransaction(
        string devicePath, byte[] request, ushort? logicalProductId = null, bool freshDockHandle = false)
    {
        // A linked child keeps its own rolling counter. Sharing the host's key would
        // restart the child on every HID handle and consume the host's linker sequence.
        var sequenceKey = devicePath;
        var isLinkedChild = false;
        if (logicalProductId is { } childProductId &&
            DeviceIdParser.TryParse(devicePath, out _, out var parentProductId) &&
            RazerProductAliases.Canonical(childProductId) != RazerProductAliases.Canonical(parentProductId) &&
            RazerDualDongleCatalog.CanHost(parentProductId))
        {
            isLinkedChild = true;
            sequenceKey = $"{devicePath}#{childProductId:X4}";
        }

        var sequence = _transactionSequences.GetOrAdd(sequenceKey, static _ => [-1]);
        request[Frame.TransactionOffset] = PrepareTransactionId(
            devicePath, request[Frame.TransactionOffset], request[CommandClassOffset], request[CommandIdOffset], ref sequence[0], logicalProductId,
            isLinkedChild ? false : freshDockHandle);
    }
}
