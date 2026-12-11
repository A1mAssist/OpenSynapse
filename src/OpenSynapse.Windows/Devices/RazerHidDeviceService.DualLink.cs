using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // 00A4's own bundle proves LINKER/00:BF. The 0088 identity has no equivalent
    // local target-selection evidence; a sibling's linker is not its admission.
    private const ushort MouseDockProProductId = 0x00A4;
    // 00B3 is a single-device HyperPolling bridge. The paired mouse owns the polling
    // setting; the dongle only forwards it. Reading the link status first yields the
    // mouse's product id, whose definition carries the high-rate pair.
    private const ushort HyperPollingDongleProductId = 0x00B3;
    private static readonly int[] HyperPollingDongleRates = [125, 500, 1_000, 2_000, 4_000, 8_000];

    // A host that rejects 0xBF stays rejected until its HID path changes; rescanning
    // all 42 hosts every 10 s must not cost one timeout each.
    private readonly ConcurrentDictionary<string, bool> _linkedStatusUnsupported =
        new(StringComparer.OrdinalIgnoreCase);

    // A dock that comes back with only its input collections (no 91-byte control
    // collection) still has a paired mouse. Remember the last pairings so the mouse
    // row stays visible with a rescan prompt instead of disappearing from the page.
    private readonly ConcurrentDictionary<string, FrozenSet<ushort>> _linkedChildProducts =
        new(StringComparer.OrdinalIgnoreCase);

    internal async Task<IReadOnlyList<RazerWirelessDeviceConnectionStatus>> ReadLinkedStatusesAsync(
        RazerHidDeviceDefinition parentDefinition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        if (!IsLinkedDeviceParent(parentDefinition.ProductId))
        {
            return [];
        }

        var cacheKey = $"{devicePath}|{parentDefinition.ProductId:X4}";
        if (_linkedStatusUnsupported.ContainsKey(cacheKey))
        {
            return [];
        }

        // 00A4's linker answers the dock transaction. Every other host starts on the
        // middleware bank and the transport rewrites linker commands to its own bank.
        var transactionId = parentDefinition.ProductId == MouseDockProProductId
            ? (byte)0xE0
            : MiddlewareTransactionId;
        var request = RazerPairingProtocol.CreateGetMultipleDeviceWirelessConnectionStatusV2Request(
            transactionId);
        try
        {
            // The linker reports busy until its wireless bank is ready. The official
            // middleware retries this read for hundreds of milliseconds; the shared
            // transport's 5 x 10 ms budget is tuned for ordinary commands.
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    var response = await _transport.QueryPreparedAsync(
                        devicePath, request, parentDefinition.DeviceWait, cancellationToken).ConfigureAwait(false);
                    var statuses = RazerPairingProtocol.ParseMultipleDeviceWirelessConnectionStatusV2(
                        response, request);
                    WriteDiagnostic(parentDefinition.ProductId,
                        $"linked-device status list: count={statuses.Count} entries=" +
                        $"[{string.Join(", ", statuses.Select(status => $"{status.Status}:{status.ProductId:X4}"))}]");
                    return statuses;
                }
                catch (RazerDeviceTimeoutException exception) when (
                    exception.IsRetryableBusy && attempt < 4)
                {
                    WriteDiagnostic(parentDefinition.ProductId,
                        $"linked-device query busy; retrying ({attempt}/4)");
                    await Task.Delay(100, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (NotSupportedException exception)
        {
            _linkedStatusUnsupported.TryAdd(cacheKey, true);
            WriteDiagnostic(parentDefinition.ProductId,
                $"linked-device query unsupported: {exception.Message}");
            return [];
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or
            InvalidOperationException or InvalidDataException or TimeoutException or
            UnauthorizedAccessException)
        {
            WriteDiagnostic(parentDefinition.ProductId,
                $"linked-device query failed: {exception.GetType().Name}: {exception.Message}");
            return [];
        }
    }

    internal async Task<IReadOnlyList<ushort>> ReadLinkedProductIdsAsync(
        RazerHidDeviceDefinition parentDefinition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        var statuses = await ReadLinkedStatusesAsync(
            parentDefinition, devicePath, cancellationToken).ConfigureAwait(false);
        // The bundle treats FFFF as empty; these ids alone do not identify
        // the target of a subsequent command on the parent's collection.
        return statuses
            .Where(status => status.ProductId != ushort.MaxValue)
            .Where(status => status.ProductId != parentDefinition.ProductId)
            .Select(status => status.ProductId)
            .Distinct()
            .ToArray();
    }

    public async Task<bool> HasReconnectedLinkedDeviceAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken = default)
    {
        var disconnected = connections.Where(connection =>
            connection.EndpointState is RazerHidEndpointState.PairedButDisconnected or
                RazerHidEndpointState.RecognizedButUnresolved).ToArray();
        if (disconnected.Length == 0) return false;

        foreach (var parent in connections.Where(connection => connection.IsReady &&
                     connection.DevicePath is not null && IsLinkedDeviceParent(connection.Definition.ProductId)))
        {
            var children = disconnected.Where(child => StringComparer.OrdinalIgnoreCase.Equals(
                    child.InstanceId, $"{parent.InstanceId}#linked-{child.Definition.ProductId:X4}"))
                .Select(child => child.Definition.ProductId).ToHashSet();
            if (children.Count == 0) continue;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var statuses = await ReadLinkedStatusesAsync(
                    parent.Definition, parent.DevicePath!, timeout.Token).ConfigureAwait(false);
                if (statuses.Any(status => status.Status == RazerPairingProtocol.WirelessLinkConnected &&
                        children.Contains(status.ProductId)))
                    return true;

                if (parent.Definition.ProductId != MouseDockProProductId) continue;
                foreach (var status in statuses.Where(status => status.Status == 0 && children.Contains(status.ProductId)))
                {
                    var definition = _catalog.Find(RazerHidDeviceDefinition.VendorId, status.ProductId);
                    if (definition?.Category != DeviceCategory.Mouse ||
                        !definition.Transactions.ContainsKey(LinkedBatteryProbe)) continue;
                    try
                    {
                        var responseStatus = await ProbeLinkedDeviceAsync(definition, parent.DevicePath!,
                            RazerHidMouseProtocol.GetBattery(definition), timeout.Token).ConfigureAwait(false);
                        if (responseStatus != 0x02) continue;
                        WriteDiagnostic(status.ProductId,
                            "linked child answered battery while dock reports disconnected; rediscovering");
                        return true;
                    }
                    catch (Exception exception) when (exception is Win32Exception or IOException or
                        InvalidOperationException or NotSupportedException or InvalidDataException or TimeoutException or
                        UnauthorizedAccessException)
                    {
                        // A paired mouse that is actually asleep still does not answer.
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                WriteDiagnostic(parent.Definition.ProductId, "linked-device recovery check timed out; will retry");
            }
        }
        return false;
    }

    internal static bool IsDualLinkParent(ushort productId) =>
        productId == MouseDockProProductId;

    internal static bool IsLinkedDeviceParent(ushort productId) =>
        RazerDualDongleCatalog.CanHost(productId);

    internal async Task<RazerHidDeviceConnection?> TryCreateHyperPollingConnectionAsync(
        ushort productId,
        string parentPath,
        string parentDeviceKey,
        CancellationToken cancellationToken)
    {
        var definition = _catalog.Find(RazerHidDeviceDefinition.VendorId, productId);
        if (definition is null || definition.Category != DeviceCategory.Mouse)
        {
            WriteDiagnostic(productId, "hyperpolling child is not a known mouse; skipped");
            return null;
        }
        if (!definition.Transactions.ContainsKey("razer_chroma_misc_get_battery_level"))
        {
            WriteDiagnostic(productId, "hyperpolling child has no battery command; skipped");
            return null;
        }

        try
        {
            var probe = RazerHidMouseProtocol.GetBattery(definition);
            var response = await _transport.QueryPreparedAsync(
                parentPath, probe.Report, definition.DeviceWait, cancellationToken).ConfigureAwait(false);
            if (!RazerFeatureReport.IsSuccessfulResponse(probe.Report, response, 2))
                throw new InvalidDataException("HyperPolling child battery response did not match the request.");
            _ = RazerHidMouseProtocol.ParseBatteryPercent(response);
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or
            InvalidOperationException or NotSupportedException or InvalidDataException or TimeoutException or
            UnauthorizedAccessException)
        {
            WriteDiagnostic(productId,
                $"hyperpolling child battery probe failed path={RazerFeatureTransport.DescribeDevicePath(parentPath)}: {exception.GetType().Name}: {exception.Message}");
            return null;
        }

        WriteDiagnostic(productId,
            $"hyperpolling child resolved path={RazerFeatureTransport.DescribeDevicePath(parentPath)}");
        // Synapse exposes the HyperPolling ladder on the paired mouse, not on the
        // dongle. A stock wireless identity lists only 125/500/1000 even though the
        // mouse answers the high-rate pair through this dongle.
        var linkedDefinition = definition;
        if (definition.PollingRates.Count > 0 &&
            definition.PollingRates[^1] <= 1_000 &&
            definition.Transactions.ContainsKey("razer_chroma_misc_set_polling_rate2"))
        {
            linkedDefinition = definition.WithPollingRates(HyperPollingDongleRates);
            WriteDiagnostic(productId,
                $"hyperpolling child polling ladder={string.Join(",", linkedDefinition.PollingRates)}");
        }
        // Mapping is discovered at runtime, including on a mouse behind this bridge.
        var extraCapabilities = new HashSet<RazerHidBackendCapability>();
        await ProbeOnboardProfileAsync(
            linkedDefinition, parentPath, extraCapabilities, cancellationToken).ConfigureAwait(false);
        if (await ProbeMappingAsync(
                linkedDefinition, parentPath, extraCapabilities, cancellationToken).ConfigureAwait(false))
        {
            extraCapabilities.UnionWith(MappingCapabilities.Where(
                capability => capability != RazerHidBackendCapability.MappingWrite ||
                    !RazerHidDeviceCatalog.IsMiddlewareMouseReadOnly(productId)));
        }
        var dynamicSensitivityProbeSucceeded = await ProbeDynamicSensitivityAsync(
                linkedDefinition, parentPath, cancellationToken)
            .ConfigureAwait(false);
        if (RazerCapabilityExposure.ShouldExpose(
                linkedDefinition.ProductId,
                RazerHidBackendCapability.DynamicSensitivityRead,
                dynamicSensitivityProbeSucceeded))
        {
            extraCapabilities.Add(RazerHidBackendCapability.DynamicSensitivityRead);
            extraCapabilities.Add(RazerHidBackendCapability.DynamicSensitivityWrite);
        }
        return CreateConnection(
            linkedDefinition,
            parentPath,
            $"{parentDeviceKey}#linked-{productId:X4}",
            RazerHidEndpointState.Resolved,
            null,
            extraCapabilities,
            await ProbeIndicatorLedAsync(linkedDefinition, parentPath, cancellationToken).ConfigureAwait(false) == false
                ? IndicatorLedCapabilities : null);
    }

    internal async Task<RazerHidDeviceConnection?> TryCreateLinkedConnectionAsync(
        RazerWirelessDeviceConnectionStatus status,
        ushort parentProductId,
        IReadOnlyList<string> devicePaths,
        string parentDeviceKey,
        CancellationToken cancellationToken,
        bool allowDockLinker = false)
    {
        var productId = status.ProductId;
        var definition = _catalog.Find(RazerHidDeviceDefinition.VendorId, productId)
            ?? CreateProbeDefinition(
                productId,
                RazerDualDongleCatalog.DisplayName(productId),
                RazerDualDongleCatalog.CategoryOf(productId));
        if (definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard))
        {
            WriteDiagnostic(productId, "linked child is not a known mouse or keyboard; skipped");
            return null;
        }

        var linkedDefinition = definition.WithDisplayName(LinkedDisplayName(definition.DisplayName));
        var connected = status.Status == RazerPairingProtocol.WirelessLinkConnected;
        // A dock's status can lag behind its paired mouse; only a live child battery
        // reply can override status 0. Other receivers keep their status semantics.
        var probeDisconnectedDockMouse = status.Status == 0 && allowDockLinker &&
            parentProductId == MouseDockProProductId && definition.Category == DeviceCategory.Mouse &&
            definition.Transactions.ContainsKey(LinkedBatteryProbe);
        if (!connected && !probeDisconnectedDockMouse)
        {
            return CreateConnection(
                linkedDefinition,
                devicePaths.FirstOrDefault(),
                $"{parentDeviceKey}#linked-{productId:X4}",
                RazerHidEndpointState.PairedButDisconnected,
                null);
        }

        var probes = BuildLinkedProbes(definition);
        if (probeDisconnectedDockMouse)
            probes = probes.Where(probe => probe.BuilderName == LinkedBatteryProbe).ToArray();
        if (probes.Count == 0)
        {
            return CreateConnection(
                linkedDefinition,
                devicePaths.FirstOrDefault(),
                $"{parentDeviceKey}#linked-{productId:X4}",
                RazerHidEndpointState.RecognizedButUnresolved,
                "The paired device has no battery or firmware command.");
        }

        // The native bundle selects productId/container/interface separately. 00A4
        // exposes the paired mouse over the dock's own linker collection, so probe
        // that path when Windows does not enumerate a separate child HID.
        string? linkedPath = null;
        var viaDockLinker = false;
        string? lastError = null;
        foreach (var devicePath in devicePaths)
        {
            if (!DeviceIdParser.TryParse(devicePath, out var vendorId, out var endpointProductId) ||
                vendorId != RazerHidDeviceDefinition.VendorId)
                continue;
            var isDockLinker = allowDockLinker && endpointProductId == parentProductId;
            if (endpointProductId != productId && !isDockLinker)
                continue;
            foreach (var probe in probes)
            {
                try
                {
                    var responseStatus = await ProbeLinkedDeviceAsync(
                        definition, devicePath, probe, cancellationToken).ConfigureAwait(false);
                    if (probeDisconnectedDockMouse && responseStatus != 0x02) continue;
                    linkedPath = devicePath;
                    viaDockLinker = isDockLinker;
                    break;
                }
                catch (Exception exception) when (exception is Win32Exception or IOException or
                    InvalidOperationException or NotSupportedException or InvalidDataException or TimeoutException or
                    UnauthorizedAccessException)
                {
                    lastError = $"{exception.GetType().Name}: {exception.Message}";
                    WriteDiagnostic(productId,
                        $"linked child probe failed path={RazerFeatureTransport.DescribeDevicePath(devicePath)}: {lastError}");
                }
            }
            if (linkedPath is not null)
                break;
        }
        if (linkedPath is null)
        {
            return CreateConnection(
                linkedDefinition,
                devicePaths.FirstOrDefault(),
                $"{parentDeviceKey}#linked-{productId:X4}",
                connected ? RazerHidEndpointState.RecognizedButUnresolved : RazerHidEndpointState.PairedButDisconnected,
                connected ? lastError ?? "The paired device did not answer a probe." : null);
        }
        WriteDiagnostic(productId,
            $"linked child resolved pid={productId:X4} path={RazerFeatureTransport.DescribeDevicePath(linkedPath)} viaDockLinker={viaDockLinker}");
        if (!connected)
            WriteDiagnostic(productId, "linked child answered battery while dock reports disconnected; using live endpoint");

        var extraCapabilities = viaDockLinker
            ? (await ProbeMiddlewareCapabilitiesAsync(
                linkedDefinition, linkedPath, cancellationToken).ConfigureAwait(false)).ToHashSet()
            : new HashSet<RazerHidBackendCapability>();
        var dynamicSensitivityProbeSucceeded = await ProbeDynamicSensitivityAsync(
                linkedDefinition, linkedPath, cancellationToken)
            .ConfigureAwait(false);
        if (RazerCapabilityExposure.ShouldExpose(
                linkedDefinition.ProductId,
                RazerHidBackendCapability.DynamicSensitivityRead,
                dynamicSensitivityProbeSucceeded))
        {
            extraCapabilities.Add(RazerHidBackendCapability.DynamicSensitivityRead);
            extraCapabilities.Add(RazerHidBackendCapability.DynamicSensitivityWrite);
        }
        // The child definition's command set is sent over the same dock container
        // with the child transaction bank; publish the declared controls.
        return CreateConnection(
            linkedDefinition,
            linkedPath,
            $"{parentDeviceKey}#linked-{productId:X4}",
            RazerHidEndpointState.Resolved,
            null,
            extraCapabilities,
            await ProbeIndicatorLedAsync(linkedDefinition, linkedPath, cancellationToken).ConfigureAwait(false) == false
                ? IndicatorLedCapabilities : null);
    }

    private async Task<byte> ProbeLinkedDeviceAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        RazerHidRequest probe,
        CancellationToken cancellationToken)
    {
        var response = await _transport.QueryPreparedForProductAsync(
            devicePath, definition.ProductId, probe.Report, definition.DeviceWait, cancellationToken).ConfigureAwait(false);
        if (!RazerFeatureReport.IsSuccessfulResponse(probe.Report, response, 2))
            throw new InvalidDataException("Linked child response did not match the request.");
        if (probe.BuilderName == LinkedBatteryProbe)
            _ = RazerHidMouseProtocol.ParseBatteryPercent(response);
        return response[1];
    }

    private static IReadOnlyList<RazerHidRequest> BuildLinkedProbes(RazerHidDeviceDefinition definition)
    {
        var hasBattery = definition.Transactions.ContainsKey(LinkedBatteryProbe);
        var hasFirmware = definition.Transactions.ContainsKey(LinkedFirmwareProbe);
        var probes = new List<RazerHidRequest>(2);
        if (definition.Category == DeviceCategory.Keyboard)
        {
            if (hasFirmware)
                probes.Add(RazerHidStandardProtocol.GetFirmware(definition));
            if (hasBattery)
                probes.Add(RazerHidMouseProtocol.GetBattery(definition));
        }
        else
        {
            if (hasBattery)
                probes.Add(RazerHidMouseProtocol.GetBattery(definition));
            if (hasFirmware)
                probes.Add(RazerHidStandardProtocol.GetFirmware(definition));
        }

        return probes;
    }

    internal async Task AddLinkedConnectionsAsync(
        List<RazerHidDeviceConnection> results,
        RazerHidDeviceDefinition dockDefinition,
        string? resolvedPath,
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> candidates,
        string parentDeviceKey,
        CancellationToken cancellationToken)
    {
        if (!IsLinkedDeviceParent(dockDefinition.ProductId))
            return;

        // The receiver's linker can answer while its own mouse is offline; the
        // keyboard must not depend on that mouse's firmware/battery probe succeeding.
        var statusPaths = resolvedPath is null
            ? candidates.Select(candidate => candidate.DevicePath).Distinct(StringComparer.OrdinalIgnoreCase)
            : new[] { resolvedPath };
        IReadOnlyList<RazerWirelessDeviceConnectionStatus> statuses = [];
        foreach (var path in statusPaths)
        {
            statuses = await ReadLinkedStatusesAsync(
                dockDefinition, path, cancellationToken).ConfigureAwait(false);
            if (statuses.Count == 0)
                continue;
            resolvedPath = path;
            break;
        }
        if (statuses.Count == 0)
        {
            AddRememberedLinkedConnections(results, dockDefinition, parentDeviceKey);
            return;
        }
        var linkedStatuses = statuses
            .Where(status => status.ProductId != ushort.MaxValue)
            .Where(status => status.ProductId != dockDefinition.ProductId)
            // The single-device 00B3 bridge only publishes a child while its paired
            // mouse is connected. The dock keeps the previous all-status behavior.
            .Where(status => dockDefinition.ProductId != HyperPollingDongleProductId ||
                status.Status == RazerPairingProtocol.WirelessLinkConnected)
            .GroupBy(status => status.ProductId)
            .Select(group => group.OrderByDescending(status => status.Status).First())
            .ToArray();
        _linkedChildProducts[parentDeviceKey] = linkedStatuses
            .Select(status => status.ProductId)
            .ToFrozenSet();
        if (linkedStatuses.Length == 0)
        {
            return;
        }

        var linkedPaths = new[] { resolvedPath! }
            .Concat(candidates.Select(candidate => candidate.DevicePath))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        foreach (var status in linkedStatuses)
        {
            var definition = _catalog.Find(RazerHidDeviceDefinition.VendorId, status.ProductId);
            var linked = dockDefinition.ProductId == HyperPollingDongleProductId &&
                definition?.Category == DeviceCategory.Mouse
                ? await TryCreateHyperPollingConnectionAsync(
                    status.ProductId, resolvedPath!, parentDeviceKey, cancellationToken).ConfigureAwait(false)
                : await TryCreateLinkedConnectionAsync(
                    status, dockDefinition.ProductId, linkedPaths, parentDeviceKey,
                    cancellationToken, allowDockLinker: true).ConfigureAwait(false);
            if (linked is not null)
            {
                results.Add(linked);
            }
        }
    }

    /// <summary>
    /// Keeps a previously paired mouse on the page while its dock exposes no control
    /// collection. The row is not usable, but it says why and survives a rescan.
    /// </summary>
    internal void AddRememberedLinkedConnections(
        List<RazerHidDeviceConnection> results,
        RazerHidDeviceDefinition dockDefinition,
        string parentDeviceKey)
    {
        if (!_linkedChildProducts.TryGetValue(parentDeviceKey, out var productIds))
        {
            return;
        }

        foreach (var productId in productIds.Where(id => id != dockDefinition.ProductId))
        {
            var definition = _catalog.Find(RazerHidDeviceDefinition.VendorId, productId)
                ?? CreateProbeDefinition(
                    productId,
                    RazerDualDongleCatalog.DisplayName(productId),
                    RazerDualDongleCatalog.CategoryOf(productId));
            if (definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard))
            {
                continue;
            }

            results.Add(CreateConnection(
                definition.WithDisplayName(LinkedDisplayName(definition.DisplayName)),
                null,
                $"{parentDeviceKey}#linked-{productId:X4}",
                RazerHidEndpointState.RecognizedButUnresolved,
                "The dock's control interface is missing; reconnect the dock and rescan.",
                placeholder: true));
        }
    }

    internal void ForgetLinkedChildrenNotPresent(IReadOnlySet<string> presentParentKeys)
    {
        foreach (var key in _linkedChildProducts.Keys)
        {
            if (!presentParentKeys.Contains(key))
            {
                _linkedChildProducts.TryRemove(key, out _);
            }
        }
    }

    internal static void RemoveDuplicateLinkedConnections(List<RazerHidDeviceConnection> connections)
    {
        var directlyResolved = connections
            .Where(connection => connection.IsReady &&
                !connection.InstanceId.Contains("#linked-", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        connections.RemoveAll(connection =>
        {
            var marker = connection.InstanceId.LastIndexOf("#linked-", StringComparison.OrdinalIgnoreCase);
            return marker >= 0 && directlyResolved.Any(direct =>
                direct.Definition.ProductId == connection.Definition.ProductId &&
                string.Equals(direct.InstanceId, connection.InstanceId[..marker], StringComparison.OrdinalIgnoreCase));
        });
    }

    private static string LinkedDisplayName(string displayName) =>
        displayName
            .Replace(" (Wired)", string.Empty, StringComparison.Ordinal)
            .Replace(" (Wireless)", string.Empty, StringComparison.Ordinal);

    private const string LinkedBatteryProbe = "razer_chroma_misc_get_battery_level";
    private const string LinkedFirmwareProbe = "razer_chroma_standard_get_firmware_version";
}
