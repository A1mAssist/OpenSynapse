using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private const string LinkedStatusProbe = "linked.deviceStatus";

    // A host that rejects 0xBF stays rejected until its HID path changes; rescanning
    // all 42 hosts every 10 s must not cost one timeout each.
    private readonly ConcurrentDictionary<string, bool> _linkedStatusUnsupported =
        new(StringComparer.OrdinalIgnoreCase);

    // A dock that comes back with only its input collections (no 91-byte control
    // collection) still has a paired mouse. Remember the last pairings so the mouse
    // row stays visible with a rescan prompt instead of disappearing from the page.
    private readonly ConcurrentDictionary<string, FrozenSet<ushort>> _linkedChildProducts =
        new(StringComparer.OrdinalIgnoreCase);

    // A completed empty list clears pairings. No usable reply must keep the previous snapshot.
    internal async Task<IReadOnlyList<RazerWirelessDeviceConnectionStatus>?> ReadLinkedStatusesAsync(
        RazerHidDeviceDefinition parentDefinition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        if (!IsLinkedDeviceParent(parentDefinition.ProductId))
        {
            return null;
        }

        var cacheKey = $"{devicePath}|{parentDefinition.ProductId:X4}";
        if (_linkedStatusUnsupported.ContainsKey(cacheKey))
        {
            return null;
        }

        // 00A4's linker answers the dock transaction. Every other host starts on the
        // middleware bank and the transport rewrites linker commands to its own bank.
        var transactionId = parentDefinition.ProductId == RazerPairingProtocol.Dock
            ? RazerPairingProtocol.DockTransaction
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
                    var response = await _transport.QueryPreparedForProductAsync(
                        devicePath, parentDefinition.ProductId, request, parentDefinition.DeviceWait, cancellationToken).ConfigureAwait(false);
                    var statuses = RazerPairingProtocol.ParseMultipleDeviceWirelessConnectionStatusV2(
                        response, request);
                    if (response[1] != RazerFeatureTransport.Replies.Success) return null;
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
            return null;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or
            InvalidOperationException or InvalidDataException or TimeoutException or
            UnauthorizedAccessException)
        {
            WriteDiagnostic(parentDefinition.ProductId,
                $"linked-device query failed: {exception.GetType().Name}: {exception.Message}");
            return null;
        }
    }

    internal async Task<IReadOnlyList<ushort>> ReadLinkedProductIdsAsync(
        RazerHidDeviceDefinition parentDefinition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        var statuses = await ReadLinkedStatusesAsync(
            parentDefinition, devicePath, cancellationToken).ConfigureAwait(false);
        if (statuses is null) return [];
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

        foreach (var parent in connections.Where(connection =>
                     (connection.IsReady || connection.EndpointState == RazerHidEndpointState.RecognizedButUnresolved) &&
                     IsLinkedDeviceParent(connection.Definition.ProductId)))
        {
            var linked = disconnected.Where(child => StringComparer.OrdinalIgnoreCase.Equals(
                child.InstanceId, $"{parent.InstanceId}#linked-{child.Definition.ProductId:X4}")).ToArray();
            if (linked.Length == 0) continue;

            // The linker can answer even when the receiver's own device failed its probe.
            // Reuse only the path that supplied this instance's child, and only for the status GET.
            var path = parent.IsReady ? parent.DevicePath : linked.Select(child => child.DevicePath).FirstOrDefault(
                candidate => DeviceIdParser.TryParse(candidate, out var vendor, out var product) &&
                    vendor == RazerHidDeviceDefinition.VendorId && product == parent.Definition.ProductId);
            if (path is null) continue;
            var children = linked.Select(child => child.Definition.ProductId).ToHashSet();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            try
            {
                var statuses = await ReadLinkedStatusesAsync(
                    parent.Definition, path, timeout.Token).ConfigureAwait(false);
                if (statuses is null) continue;
                if (statuses.Any(status => status.Status == RazerPairingProtocol.WirelessLinkConnected &&
                        children.Contains(status.ProductId)))
                    return true;

                if (!parent.IsReady || parent.Definition.ProductId != RazerPairingProtocol.Dock) continue;
                foreach (var status in statuses.Where(status => status.Status == 0 && children.Contains(status.ProductId)))
                {
                    var definition = _catalog.Find(RazerHidDeviceDefinition.VendorId, status.ProductId);
                    if (definition?.Category != DeviceCategory.Mouse ||
                        !definition.Transactions.ContainsKey(LinkedBatteryProbe)) continue;
                    try
                    {
                        var responseStatus = await ProbeLinkedDeviceAsync(definition, path,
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
        productId == RazerPairingProtocol.Dock;

    internal static bool IsLinkedDeviceParent(ushort productId) =>
        RazerDualDongleCatalog.CanHost(productId);

    internal Task<RazerHidDeviceConnection?> TryCreateHyperPollingConnectionAsync(
        ushort productId,
        string parentPath,
        string parentDeviceKey,
        CancellationToken cancellationToken) =>
        TryCreateLinkedConnectionAsync(
            new(RazerPairingProtocol.WirelessLinkConnected, productId),
            RazerPairingProtocol.RateBridge, [parentPath], parentDeviceKey, cancellationToken,
            allowDockLinker: true);

    internal async Task<RazerHidDeviceConnection?> TryCreateLinkedConnectionAsync(
        RazerWirelessDeviceConnectionStatus status,
        ushort parentProductId,
        IReadOnlyList<string> devicePaths,
        string parentDeviceKey,
        CancellationToken cancellationToken,
        bool allowDockLinker = false)
    {
        var productId = status.ProductId;
        var definition = FindLinkedDefinition(productId);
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
            parentProductId == RazerPairingProtocol.Dock && definition.Category == DeviceCategory.Mouse &&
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

        // The native bundle selects productId/container/interface separately. Linkers
        // expose each paired child over the parent's collection with a logical PID;
        // prefer an independently enumerated child endpoint when one is available.
        string? linkedPath = null;
        var viaDockLinker = false;
        string? lastError = null;
        foreach (var devicePath in devicePaths.OrderBy(path =>
                     DeviceIdParser.TryParse(path, out _, out var endpointId) && endpointId == productId ? 0 : 1))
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

        linkedDefinition = RazerMousePollingPolicy.ForConnection(
            linkedDefinition, parentProductId, linkedPath);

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

    private RazerHidDeviceDefinition FindLinkedDefinition(ushort productId)
    {
        if (_catalog.Find(RazerHidDeviceDefinition.VendorId, productId) is { } definition)
            return definition;

        var probe = CreateProbeDefinition(productId, RazerDualDongleCatalog.DisplayName(productId),
            RazerDualDongleCatalog.CategoryOf(productId));
        // Borrow only the firmware transaction. No controls or capabilities are inherited.
        if (RazerPairingProtocol.FirmwareProbes.TryGetValue(productId, out var sibling) &&
            _catalog.Find(RazerHidDeviceDefinition.VendorId, sibling) is { } wired &&
            wired.Transactions.TryGetValue(LinkedFirmwareProbe, out var transaction))
            return probe.WithCapabilitiesAndTransactions(probe.SourceCapabilities,
                new Dictionary<string, byte>(StringComparer.Ordinal) { [LinkedFirmwareProbe] = transaction });

        return probe;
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
        IReadOnlyList<RazerWirelessDeviceConnectionStatus>? statuses = null;
        foreach (var path in statusPaths)
        {
            var reply = await ReadLinkedStatusesAsync(
                dockDefinition, path, cancellationToken).ConfigureAwait(false);
            if (reply is null) continue;
            statuses = reply;
            if (statuses.Count == 0)
                continue;
            resolvedPath = path;
            break;
        }
        if (statuses is null)
        {
            AddRememberedLinkedConnections(results, dockDefinition, parentDeviceKey);
            return;
        }
        var linkedStatuses = statuses
            .Where(status => status.ProductId != ushort.MaxValue)
            .Where(status => status.ProductId != dockDefinition.ProductId)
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
            var linked = await TryCreateLinkedConnectionAsync(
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
            var definition = FindLinkedDefinition(productId);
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

    private static string LinkedBatteryProbe => RazerFeatureReport.Operations.Battery.Name;
    private static string LinkedFirmwareProbe => RazerHidStandardProtocol.FirmwareBuilder;
}
