using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    /// <summary>
    /// Forgives cached probe failures after a device change or resume, so a replugged
    /// endpoint is retried immediately instead of waiting out the negative cache.
    /// </summary>
    public void InvalidateUnresolvedEndpointCache()
    {
        _unresolvedEndpointCache.Clear();
        foreach (var entry in _editions)
            if (entry.Value.Edition is null) _editions.TryRemove(entry);
    }

    /// <summary>
    /// Clears the negative probe cache only when a device was actually left
    /// unresolved. A normal first input after an idle period must not turn into
    /// a full HID rescan when every endpoint is already usable.
    /// </summary>
    public bool InvalidateUnresolvedEndpointCacheIfNeeded()
    {
        if (_unresolvedEndpointCache.IsEmpty) return false;
        InvalidateUnresolvedEndpointCache();
        return true;
    }

    public async Task<IReadOnlyList<RazerHidDeviceConnection>> DiscoverAsync(
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
            RazerHidDeviceDefinition.VendorId,
            cancellationToken,
            LogObservedInterface).ConfigureAwait(false);
        return await DiscoverAsync(interfaces, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<IReadOnlyList<RazerHidDeviceConnection>> DiscoverAsync(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces,
        CancellationToken cancellationToken = default)
    {
        var results = new List<RazerHidDeviceConnection>();
        var presentParentKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var descriptor in interfaces)
            RazerPeripheralFirmwareMaintenance.RegisterEndpoint(descriptor.ProductId, descriptor.DevicePath,
                string.IsNullOrWhiteSpace(descriptor.PhysicalDeviceKey)
                    ? WindowsHidDiscovery.GetPhysicalDeviceKey(descriptor.DevicePath) : descriptor.PhysicalDeviceKey);
        foreach (var group in interfaces
            // A locally admitted Blade manifest owns the laptop controls and matrix path;
            // discovering it twice would show one physical device as two cards.
            // The Viper manifest stays on this path: it has no separate device page.
            .Where(item => RazerDeviceRegistry.BuiltIn.Find(item.VendorId, item.ProductId) is not { } manifest ||
                !DeviceProtocolFamilies.IsBlade(manifest.ProtocolFamily))
            // Raptor 27 monitors keep their Chroma lighting and optional ScarlettNative
            // panel tuning on the Chroma page instead of a duplicate generic HID page.
            .Where(item => !RazerRaptorScarlettService.IsSupported(item.ProductId))
            // Discovery normally carries a container id. Keep the path-derived key for the
            // empty case so two same-model devices are not merged before instance ids exist.
            .GroupBy(item => (
                item.ProductId,
                PhysicalDeviceKey: string.IsNullOrWhiteSpace(item.PhysicalDeviceKey)
                    ? WindowsHidDiscovery.GetPhysicalDeviceKey(item.DevicePath)
                    : item.PhysicalDeviceKey))
            .OrderBy(group => group.Key.ProductId)
            .ThenBy(group => group.Key.PhysicalDeviceKey, StringComparer.OrdinalIgnoreCase))
        {
            var candidates = group.ToArray();
            presentParentKeys.Add(group.Key.PhysicalDeviceKey);
            var controlCollections = candidates
                .Where(candidate => candidate.FeatureReportByteLength == RazerFeatureReport.Length)
                .ToArray();
            var catalogued = _catalog.Find(RazerHidDeviceDefinition.VendorId, group.Key.ProductId);
            var linkedHost = RazerDualDongleCatalog.TryGetHost(group.Key.ProductId, out var host) &&
                host.Buddies.Count > 0 ? host : null;
            var legacyMouse = RazerLegacyMouseMappingCatalog.Find(group.Key.ProductId);
            if (catalogued is null && RazerProtocol25FeatureProtocol.UsesNoaEqualizer(group.Key.ProductId))
            {
                WriteDiagnostic(group.Key.ProductId,
                    "skipping generic HID probe: product is handled by the Noa audio channel");
                continue;
            }
            if (catalogued is null && RazerKeyboardService.IsSupported(group.Key.ProductId))
            {
                WriteDiagnostic(group.Key.ProductId,
                    "skipping generic HID probe: product is handled by the protocol-25 keyboard page");
                if (linkedHost is not null)
                {
                    var parentDefinition = CreateProbeDefinition(group.Key.ProductId,
                        RazerDualDongleCatalog.DisplayName(group.Key.ProductId), linkedHost.Category);
                    using var linkedMaintenance = RazerPeripheralFirmwareMaintenance.TryEnterOperation(
                        group.Key.ProductId, group.Key.PhysicalDeviceKey);
                    if (linkedMaintenance is null)
                        AddRememberedLinkedConnections(results, parentDefinition, group.Key.PhysicalDeviceKey);
                    else
                        await AddLinkedConnectionsAsync(results, parentDefinition, null,
                            controlCollections.Where(candidate => candidate.Access == DeviceAccessState.Available).ToArray(),
                            group.Key.PhysicalDeviceKey, cancellationToken).ConfigureAwait(false);
                }
                continue;
            }
            if (catalogued is null && controlCollections.Length == 0 && legacyMouse is null && linkedHost is null) continue;
            var definition = catalogued ??
                CreateProbeDefinition(
                    group.Key.ProductId,
                    legacyMouse?.Name ?? (linkedHost is not null
                        ? RazerDualDongleCatalog.DisplayName(group.Key.ProductId)
                        : candidates.FirstOrDefault(candidate => !string.IsNullOrWhiteSpace(candidate.ProductName))?.ProductName),
                    legacyMouse is not null ? DeviceCategory.Mouse : linkedHost?.Category ?? InferCategory(candidates));
            var frameDevicePaths = SelectGlitterFrameDevicePaths(definition.ProductId, candidates);
            var restartPending = RazerDriverRestartState.IsPending(definition.ProductId) ||
                candidates.Any(candidate => candidate.RequiresRestart);
            using var maintenance = RazerPeripheralFirmwareMaintenance.TryEnterOperation(
                definition.ProductId, group.Key.PhysicalDeviceKey);
            if (maintenance is null)
            {
                // Keep OS presence changes visible without probing or replaying settings during an update.
                var path = controlCollections.FirstOrDefault(candidate => candidate.Access == DeviceAccessState.Available)?.DevicePath;
                results.Add(CreateConnection(definition, path, group.Key.PhysicalDeviceKey,
                    path is null ? RazerHidEndpointState.BusyOrUnavailable : RazerHidEndpointState.Resolved, null,
                    frameDevicePaths: frameDevicePaths));
                AddRememberedLinkedConnections(results, definition, group.Key.PhysicalDeviceKey);
                continue;
            }
            WriteDiagnostic(definition.ProductId,
                $"scan found {candidates.Length} HID collection(s), {controlCollections.Length} with 91-byte feature reports");
            if (RazerGlitterLightingProtocol.IsGlitterDevice(definition.ProductId))
            {
                WriteDiagnostic(definition.ProductId, frameDevicePaths.Count > 0
                    ? $"glitter frame interface candidates={string.Join(",", frameDevicePaths.Select(RazerFeatureTransport.DescribeDevicePath))}"
                    : "glitter frame interface unavailable: no available mi_01 HID collection");
            }
            if (controlCollections.Length == 0)
            {
                if (await ProbeLegacyMouseMappingConnectionAsync(definition, candidates, interfaces,
                    group.Key.PhysicalDeviceKey, restartPending, cancellationToken).ConfigureAwait(false) is { } legacyConnection)
                {
                    results.Add(legacyConnection);
                    continue;
                }
                WriteDiagnostic(definition.ProductId,
                    $"no 91-byte HID control collection: {DescribeRejected(candidates)}");
                results.Add(CreateConnection(definition, null, group.Key.PhysicalDeviceKey,
                    UnresolvedEndpointState(candidates, restartPending),
                    $"No 91-byte HID control collection ({DescribeRejected(candidates)})."));
                AddRememberedLinkedConnections(results, definition, group.Key.PhysicalDeviceKey);
                continue;
            }

            var available = controlCollections.Where(candidate => candidate.Access == DeviceAccessState.Available).ToArray();
            if (available.Length == 0)
            {
                if (await ProbeLegacyMouseMappingConnectionAsync(definition, candidates, interfaces,
                    group.Key.PhysicalDeviceKey, restartPending, cancellationToken).ConfigureAwait(false) is { } legacyConnection)
                {
                    results.Add(legacyConnection);
                    continue;
                }
                WriteDiagnostic(definition.ProductId,
                    $"no usable 91-byte HID control collection: {DescribeRejected(controlCollections)}");
                results.Add(CreateConnection(definition, null, group.Key.PhysicalDeviceKey,
                    restartPending ? RazerHidEndpointState.RestartRequired : RazerHidEndpointState.BusyOrUnavailable,
                    // Name the rejected collections: a wired receiver collection can hide why.
                    $"No usable 91-byte HID control collection ({DescribeRejected(controlCollections)})."));
                AddRememberedLinkedConnections(results, definition, group.Key.PhysicalDeviceKey);
                continue;
            }

            var ordered = OrderEndpointCandidates(
                definition.ProductId,
                available,
                _endpointCache.TryGetValue(group.Key.PhysicalDeviceKey, out var cachedPath) ? cachedPath : null);

            if (_unresolvedEndpointCache.TryGetValue(group.Key.PhysicalDeviceKey, out var cachedUnresolved) &&
                cachedUnresolved.ExpiresAt > DateTimeOffset.UtcNow)
            {
                if (await ProbeLegacyMouseMappingConnectionAsync(definition, candidates, interfaces,
                    group.Key.PhysicalDeviceKey, restartPending, cancellationToken).ConfigureAwait(false) is { } legacyConnection)
                {
                    results.Add(legacyConnection);
                    continue;
                }
                WriteDiagnostic(definition.ProductId,
                    $"control channel still unresolved for {UnresolvedEndpointTtl.TotalSeconds:0}s after a slow probe: {cachedUnresolved.Error}");
                results.Add(CreateConnection(definition, null, group.Key.PhysicalDeviceKey,
                    restartPending ? RazerHidEndpointState.RestartRequired : RazerHidEndpointState.RecognizedButUnresolved, cachedUnresolved.Error));
                await AddLinkedConnectionsAsync(results, definition, null, ordered,
                    group.Key.PhysicalDeviceKey, cancellationToken).ConfigureAwait(false);
                continue;
            }

            var probeStarted = Stopwatch.StartNew();
            var resolution = await ResolveEndpointPathAsync(
                definition, ordered.Select(candidate => candidate.DevicePath), cancellationToken).ConfigureAwait(false);
            if (resolution.Path is null && !resolution.Pending)
            {
                // A just-enumerated wireless endpoint can still be settling. One delayed
                // retry lets a transiently busy collection resolve without inventing a
                // wake command or waiting for the next 10 s poll.
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken).ConfigureAwait(false);
                resolution = await ResolveEndpointPathAsync(
                    definition, ordered.Select(candidate => candidate.DevicePath), cancellationToken).ConfigureAwait(false);
            }
            var resolvedPath = resolution.Path;
            var lastError = resolution.Error;
            if (resolution.Pending)
            {
                // A local transfer blocked the probe. Don't cache a dead endpoint or allow writes without a reply.
                WriteDiagnostic(definition.ProductId, $"control channel busy: {lastError}");
                results.Add(CreateConnection(definition, null, group.Key.PhysicalDeviceKey,
                    restartPending ? RazerHidEndpointState.RestartRequired : RazerHidEndpointState.BusyOrUnavailable, lastError));
                continue;
            }
            if (resolvedPath is null)
            {
                if (await ProbeLegacyMouseMappingConnectionAsync(definition, candidates, interfaces,
                    group.Key.PhysicalDeviceKey, restartPending, cancellationToken).ConfigureAwait(false) is { } legacyConnection)
                {
                    results.Add(legacyConnection);
                    continue;
                }
                if (catalogued is null && linkedHost is null) continue;
                _endpointCache.TryRemove(group.Key.PhysicalDeviceKey, out _);
                foreach (var candidate in available)
                {
                    InvalidateMiddlewareProbeCache(candidate.DevicePath);
                }

                if (probeStarted.Elapsed >= SlowUnresolvedProbe)
                {
                    _unresolvedEndpointCache[group.Key.PhysicalDeviceKey] =
                        (DateTimeOffset.UtcNow + UnresolvedEndpointTtl, lastError);
                }
                WriteDiagnostic(definition.ProductId, $"control channel unresolved: {lastError ?? "no side-effect-free GET answered"}");
                results.Add(CreateConnection(definition, null, group.Key.PhysicalDeviceKey,
                    restartPending ? RazerHidEndpointState.RestartRequired : RazerHidEndpointState.RecognizedButUnresolved, lastError));
                await AddLinkedConnectionsAsync(results, definition, null, ordered,
                    group.Key.PhysicalDeviceKey, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                _unresolvedEndpointCache.TryRemove(group.Key.PhysicalDeviceKey, out _);
                _endpointCache[group.Key.PhysicalDeviceKey] = resolvedPath;
                var resolvedDefinition = await ResolveLeviathanDefinitionAsync(
                    definition, resolvedPath, cancellationToken).ConfigureAwait(false);
                var probedCapabilities = await ProbeMiddlewareCapabilitiesAsync(
                    resolvedDefinition, resolvedPath, cancellationToken).ConfigureAwait(false);
                var optionalCapabilities = await ProbeOptionalStateCapabilitiesAsync(
                    resolvedDefinition, resolvedPath, cancellationToken).ConfigureAwait(false);
                if (catalogued is null && linkedHost is null &&
                    !probedCapabilities.Contains(RazerHidBackendCapability.MappingRead))
                {
                    continue;
                }
                var unsupportedOptional = OptionalStateCapabilities
                    .Except(optionalCapabilities)
                    .ToFrozenSet();
                var extraCapabilities = probedCapabilities.ToHashSet();
                if (optionalCapabilities.Contains(RazerHidBackendCapability.ProximitySensorRead) &&
                    optionalCapabilities.Contains(RazerHidBackendCapability.ProximitySensorWrite))
                {
                    extraCapabilities.Add(RazerHidBackendCapability.ProximitySensorRead);
                    extraCapabilities.Add(RazerHidBackendCapability.ProximitySensorWrite);
                }
                if (optionalCapabilities.Contains(RazerHidBackendCapability.SensorRotationRead) &&
                    optionalCapabilities.Contains(RazerHidBackendCapability.SensorRotationWrite))
                {
                    extraCapabilities.Add(RazerHidBackendCapability.SensorRotationRead);
                    extraCapabilities.Add(RazerHidBackendCapability.SensorRotationWrite);
                }
                if (optionalCapabilities.Contains(RazerHidBackendCapability.DynamicSensitivityRead))
                {
                    extraCapabilities.Add(RazerHidBackendCapability.DynamicSensitivityRead);
                    extraCapabilities.Add(RazerHidBackendCapability.DynamicSensitivityWrite);
                }
                var connection = CreateConnection(resolvedDefinition, resolvedPath, group.Key.PhysicalDeviceKey,
                    RazerHidEndpointState.Resolved, null,
                    extraCapabilities.Count > 0 ? extraCapabilities.ToFrozenSet() : null,
                    unsupportedOptional,
                    frameDevicePaths: frameDevicePaths);
                results.Add(connection);

                await AddLinkedConnectionsAsync(results, resolvedDefinition, resolvedPath, ordered,
                    group.Key.PhysicalDeviceKey, cancellationToken).ConfigureAwait(false);
            }
        }
        ForgetLinkedChildrenNotPresent(presentParentKeys);
        RemoveDuplicateLinkedConnections(results);
        await ResolveEditionsAsync(results, cancellationToken).ConfigureAwait(false);
        return results;
    }

    internal static IReadOnlyList<string> SelectGlitterFrameDevicePaths(
        ushort productId,
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> candidates)
    {
        if (!RazerGlitterLightingProtocol.IsGlitterDevice(productId))
        {
            return [];
        }
        var interfaceOne = candidates
            .Where(candidate =>
                candidate.Access == DeviceAccessState.Available &&
                HasHidInterfaceNumber(candidate.DevicePath, 1))
            .ToArray();
        if (interfaceOne.Length == 0)
        {
            return [];
        }
        // Windows often reports feature length 0 for the interface-1 collections;
        // prefer an exact match when present, otherwise try the available collections.
        var exact = interfaceOne
            .Where(candidate => candidate.FeatureReportByteLength ==
                RazerGlitterLightingProtocol.ReportLength(productId))
            .Select(candidate => candidate.DevicePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (exact.Length > 0)
        {
            return exact;
        }
        return interfaceOne
            .Where(candidate => candidate.FeatureReportByteLength == 0)
            .Select(candidate => candidate.DevicePath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static bool HasHidInterfaceNumber(string path, int expected)
    {
        var marker = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        if (marker < 0 || marker + 6 > path.Length)
        {
            return false;
        }
        var text = path.AsSpan(marker + 4, 2);
        return int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number) &&
            number == expected &&
            (marker + 6 == path.Length || path[marker + 6] is '&' or '#');
    }


    private static DeviceCategory InferCategory(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> candidates)
    {
        var name = candidates
            .Select(candidate => candidate.ProductName)
            .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? string.Empty;
        if (name.Contains("keyboard", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("keypad", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("tartarus", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("orbweaver", StringComparison.OrdinalIgnoreCase))
        {
            return DeviceCategory.Keyboard;
        }

        if (candidates.Any(candidate => candidate.UsagePage == 0x01 && candidate.Usage == 0x06))
        {
            return DeviceCategory.Keyboard;
        }

        return DeviceCategory.Mouse;
    }

    internal static RazerHidDeviceDefinition CreateProbeDefinition(
        ushort productId,
        string? displayName,
        DeviceCategory category)
    {
        var resolvedCategory = category is DeviceCategory.Mouse or DeviceCategory.Keyboard or DeviceCategory.Accessory
            ? category
            : DeviceCategory.Mouse;
        return new RazerHidDeviceDefinition(
            productId,
            string.IsNullOrWhiteSpace(displayName)
                ? FormattableString.Invariant($"Razer 1532:{productId:X4}")
                : displayName.Trim(),
            resolvedCategory,
            new HashSet<string>(StringComparer.Ordinal),
            maximumDpi: null,
            pollingRates: Array.Empty<int>(),
            matrixDimensions: null,
            deviceWait: TimeSpan.FromMilliseconds(100),
            transactions: new Dictionary<string, byte>(StringComparer.Ordinal),
            builderArgumentPrefixes:
                new Dictionary<string, IReadOnlyList<ReadOnlyMemory<byte>>>(StringComparer.Ordinal),
            defaultStorage: RazerHidStorage.Temporary,
            defaultLedZone: RazerHidLedZone.All,
            commandSequences:
                new Dictionary<string, IReadOnlyList<RazerHidCommandStep>>(StringComparer.Ordinal));
    }
}
