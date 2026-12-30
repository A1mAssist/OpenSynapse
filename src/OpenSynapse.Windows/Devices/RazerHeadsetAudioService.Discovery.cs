using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHeadsetAudioService
{
    internal static IReadOnlyList<RazerHeadsetAudioConnection> SelectConnections(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces,
        IReadOnlyList<WindowsUsbDevice> usbDevices,
        Action<string>? diagnostic = null)
    {
        var result = new List<RazerHeadsetAudioConnection>();
        foreach (var group in interfaces
                     .Where(item => IsSupported(item.ProductId) &&
                         RazerHeadsetChannelCatalog.Resolve(item.ProductId) != RazerHeadsetChannel.DedicatedBlackShark)
                     .GroupBy(item => (item.ProductId, PhysicalDeviceKey: AudioPhysicalKey(item)))
                     .OrderBy(group => group.Key.ProductId))
        {
            var channel = RazerHeadsetChannelCatalog.Resolve(group.Key.ProductId);
            var chosen = group
                .OrderByDescending(item => MatchesChannel(channel, item))
                .ThenByDescending(FeatureInterfaceEvidenceRank)
                .ThenByDescending(item => item.Access == DeviceAccessState.Available)
                .ThenByDescending(item => item.UsagePage == 0xFF14)
                .First();
            var hasControl = MatchesChannel(channel, chosen) && !RequiresNoaFirmwareProbe(chosen);
            if (hasControl && RequiredFeatureReportId(chosen.ProductId) is not null &&
                FeatureInterfaceEvidenceRank(chosen) < 2 &&
                group.Where(item => MatchesChannel(channel, item))
                    .Select(item => item.DevicePath).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any())
            {
                // FindAllAsync resolves ambiguous collections with a bounded firmware read.
                hasControl = false;
            }
            if (!hasControl && RequiredFeatureReportId(chosen.ProductId) is { } requiredId)
            {
                diagnostic?.Invoke($"headset-audio unresolved pid={chosen.ProductId:X4}: " +
                    $"could not confirm a matching feature collection for report-id {requiredId}; " +
                    string.Join("; ", group.Select(item =>
                        $"path={RazerFeatureTransport.DescribeDevicePath(item.DevicePath)} " +
                        $"feature={item.FeatureReportByteLength} " +
                        $"ids={(item.FeatureReportIds is { } ids ? string.Join(",", ids.Order()) : "unknown")} " +
                        $"access={item.Access}")));
            }
            diagnostic?.Invoke(
                $"headset-audio selected {(hasControl ? "" : "unresolved ")}{channel} " +
                $"pid={chosen.ProductId:X4} product='{chosen.ProductName}' " +
                $"path={RazerFeatureTransport.DescribeDevicePath(chosen.DevicePath)} " +
                $"usage=0x{chosen.UsagePage:X4}:0x{chosen.Usage:X4} " +
                $"in={chosen.InputReportByteLength} out={chosen.OutputReportByteLength} " +
                $"feature={chosen.FeatureReportByteLength} " +
                $"featureIds={(chosen.FeatureReportIds is { } ids ? string.Join(",", ids.Order()) : "unknown")} " +
                $"access={chosen.Access}");
            result.Add(new RazerHeadsetAudioConnection(
                chosen.DevicePath, chosen.ProductId, Products[chosen.ProductId],
                chosen.FeatureReportByteLength, chosen.ContainerId ?? ToContainerId(group.Key.PhysicalDeviceKey),
                ToTransport(channel), HasControlInterface: hasControl,
                OutputReportByteLength: chosen.OutputReportByteLength,
                PhysicalDeviceKey: group.Key.PhysicalDeviceKey,
                UsbParentDeviceId: chosen.UsbParentDeviceId));
        }

        // A missing control collection must stay visible even when another headset works.
        foreach (var device in usbDevices.OrderBy(item => item.ProductId))
        {
            if (CreateUsbFallback(device) is not { } fallback) continue;
            if (result.Any(item => IsSamePhysicalDevice(item, fallback))) continue;
            diagnostic?.Invoke(
                $"headset-audio selected usb-only pid={device.ProductId:X4} path={device.InstanceId}");
            result.Add(fallback);
        }
        return result.OrderByDescending(item => item.HasControlInterface)
            .ThenBy(item => item.ProductId).ToArray();
    }

    private static string AudioPhysicalKey(WindowsHidDiscovery.HidInterfaceDescriptor item) =>
        (string.IsNullOrWhiteSpace(item.PhysicalDeviceKey)
            ? WindowsHidDiscovery.GetPhysicalDeviceKey(item.DevicePath) : item.PhysicalDeviceKey).ToUpperInvariant();

    private static byte? RequiredFeatureReportId(ushort productId) =>
        RazerHeadsetChannelCatalog.Resolve(productId) is
            RazerHeadsetChannel.Protocol25Feature65 or RazerHeadsetChannel.Protocol25Feature64
            ? RazerProtocol25FeatureProtocol.ReportIdFor(productId)
            : RazerAudioFeatureProtocol.HasProductCapabilities(productId)
                ? RazerAudioFeatureProtocol.IsNommoV2(productId) ? (byte)7 : (byte)16
                : null;

    private static int FeatureInterfaceEvidenceRank(WindowsHidDiscovery.HidInterfaceDescriptor item) =>
        RequiredFeatureReportId(item.ProductId) is not { } reportId ? 0 :
        item.FeatureReportIds?.Contains(reportId) == true ? 2 :
        item.FeatureReportIds is null ? 1 : 0;

    // 0532 can expose a 91-byte collection while Noa still exchanges 65-byte report 8.
    // The maximum collection length alone never proves that this report works.
    private static bool RequiresNoaFirmwareProbe(WindowsHidDiscovery.HidInterfaceDescriptor item) =>
        RazerProtocol25FeatureProtocol.UsesNoaEqualizer(item.ProductId) &&
        RazerHeadsetChannelCatalog.Resolve(item.ProductId) == RazerHeadsetChannel.Protocol25Feature65 &&
        item.FeatureReportByteLength == 91;

    internal async Task<bool> ProbeAudioFirmwareAsync(CancellationToken cancellationToken)
    {
        if (_protocol25Transport is null)
            return await ProbeFeatureAudioFirmwareAsync(cancellationToken).ConfigureAwait(false);

        var request = RazerProtocol25FeatureProtocol.CreateRequest(_productId,
            RazerHeadsetAudioProtocol.GetFirmware(NextProtocol25TransactionId()));
        var response = await _protocol25Transport.QueryAsync(request, cancellationToken)
            .ConfigureAwait(false);
        if (!RazerProtocol25FeatureProtocol.Matches(request, response) ||
            response.Length != RazerProtocol25FeatureProtocol.ReportLengthFor(_productId) ||
            response[0] != RazerProtocol25FeatureProtocol.ReportIdFor(_productId) ||
            RazerProtocol25FeatureProtocol.Disposition(response) != FeatureReplyDisposition.Success ||
            !RazerProtocol25FeatureProtocol.TryReadPayload(response, out var payload) ||
            payload.Length < RazerProtocol25FeatureProtocol.Command("firmware").Size)
            return false;
        _ = RazerHeadsetAudioProtocol.ReadFirmware(response);
        return true;
    }

    internal static async Task<IReadOnlyList<RazerHeadsetAudioConnection>> SelectConnectionsAsync(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces,
        IReadOnlyList<WindowsUsbDevice> usbDevices,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default,
        Func<WindowsHidDiscovery.HidInterfaceDescriptor, CancellationToken, Task<bool>>? firmwareProbe = null,
        TimeSpan? candidateTimeout = null,
        TimeSpan? deviceTimeout = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = SelectConnections(interfaces, usbDevices, diagnostic).ToArray();
        firmwareProbe ??= (item, token) => new RazerHeadsetAudioService(
            new RazerFeatureTransport(), item.DevicePath, TimeSpan.FromMilliseconds(20), diagnostic,
            transportKind: ToTransport(RazerHeadsetChannelCatalog.Resolve(item.ProductId)),
            productId: item.ProductId).ProbeAudioFirmwareAsync(token);
        for (var index = 0; index < result.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var connection = result[index];
            if (connection.HasControlInterface || RequiredFeatureReportId(connection.ProductId) is null) continue;
            var channel = RazerHeadsetChannelCatalog.Resolve(connection.ProductId);
            var candidates = interfaces.Where(item => item.ProductId == connection.ProductId &&
                    AudioPhysicalKey(item) == connection.PhysicalDeviceKey &&
                    MatchesChannel(channel, item))
                .DistinctBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(FeatureInterfaceEvidenceRank)
                .ThenByDescending(item => item.Access == DeviceAccessState.Available).ToArray();
            if (candidates.Length == 0 ||
                (candidates.Length == 1 && !RequiresNoaFirmwareProbe(candidates[0]))) continue;

            using var deviceBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deviceBudget.CancelAfter(deviceTimeout ?? TimeSpan.FromSeconds(3));
            foreach (var candidate in candidates.Where(item => item.Access == DeviceAccessState.Available))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (deviceBudget.IsCancellationRequested) break;
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(deviceBudget.Token);
                attempt.CancelAfter(candidateTimeout ?? TimeSpan.FromMilliseconds(750));
                try
                {
                    diagnostic?.Invoke($"headset-audio firmware probe pid={candidate.ProductId:X4} " +
                        $"path={RazerFeatureTransport.DescribeDevicePath(candidate.DevicePath)} " +
                        $"collectionLength={candidate.FeatureReportByteLength} " +
                        $"reportId={RequiredFeatureReportId(candidate.ProductId)}");
                    if (!await firmwareProbe(candidate, attempt.Token).WaitAsync(attempt.Token).ConfigureAwait(false))
                    {
                        diagnostic?.Invoke($"headset-audio firmware probe rejected reply pid={candidate.ProductId:X4} " +
                            $"path={RazerFeatureTransport.DescribeDevicePath(candidate.DevicePath)}");
                        continue;
                    }
                    attempt.Token.ThrowIfCancellationRequested();
                    result[index] = connection with
                    {
                        DevicePath = candidate.DevicePath,
                        FeatureReportByteLength = candidate.FeatureReportByteLength,
                        OutputReportByteLength = candidate.OutputReportByteLength,
                        ContainerId = candidate.ContainerId ?? connection.ContainerId,
                        UsbParentDeviceId = candidate.UsbParentDeviceId ?? connection.UsbParentDeviceId,
                        HasControlInterface = true,
                    };
                    diagnostic?.Invoke($"headset-audio firmware confirmed pid={candidate.ProductId:X4} " +
                        $"path={RazerFeatureTransport.DescribeDevicePath(candidate.DevicePath)}");
                    break;
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    diagnostic?.Invoke($"headset-audio firmware probe deadline pid={candidate.ProductId:X4}");
                }
                catch (Exception exception) when (IsExpected(exception) || exception is TimeoutException)
                {
                    diagnostic?.Invoke($"headset-audio firmware probe failed pid={candidate.ProductId:X4}: {exception.Message}");
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return result.OrderByDescending(item => item.HasControlInterface).ThenBy(item => item.ProductId).ToArray();
    }

    internal static IReadOnlyList<RazerHeadsetAudioConnection> MergeSerialConnections(
        IReadOnlyList<RazerHeadsetAudioConnection> connections,
        IReadOnlyList<RazerNxpSerialDevice> serialDevices,
        Action<string>? diagnostic = null)
    {
        var result = connections.ToList();
        foreach (var serial in serialDevices)
        {
            var connection = new RazerHeadsetAudioConnection(serial.DevicePath, serial.ProductId,
                Products[serial.ProductId], 0, serial.ContainerId, RazerHeadsetAudioTransport.NxpSerial,
                PhysicalDeviceKey: WindowsHidDiscovery.GetPhysicalDeviceKey(serial.DevicePath,
                    Guid.TryParse(serial.ContainerId, out var container) ? container : null, serial.UsbParentDeviceId),
                UsbParentDeviceId: serial.UsbParentDeviceId);
            if (result.Any(item => item.HasControlInterface && IsSamePhysicalDevice(item, connection))) continue;
            result.RemoveAll(item => !item.HasControlInterface && IsSamePhysicalDevice(item, connection));
            result.Add(connection);
            diagnostic?.Invoke($"headset-audio selected NxpSerial pid={serial.ProductId:X4} path={serial.DevicePath}");
        }
        return result.OrderByDescending(item => item.HasControlInterface)
            .ThenBy(item => item.ProductId).ToArray();
    }

    internal static IReadOnlyList<RazerHeadsetAudioConnection> MergeGipConnections(
        IReadOnlyList<RazerHeadsetAudioConnection> connections,
        IReadOnlyList<WindowsGipHeadsetEndpoint> controllers,
        Action<string>? diagnostic = null)
    {
        var result = connections.ToList();
        var connected = controllers.Where(item => RazerGipHeadsetProtocol.IsSupported(item.ProductId) && item.IsConnected).ToArray();
        var productIds = connections.Where(item => item.Transport == RazerHeadsetAudioTransport.Gip60)
            .Select(item => item.ProductId).Concat(connected.Select(item => item.ProductId)).Distinct();
        foreach (var productId in productIds)
        {
            var group = connections.Where(item => item.Transport == RazerHeadsetAudioTransport.Gip60 &&
                item.ProductId == productId).ToArray();
            var native = connected.Where(item => item.ProductId == productId).ToArray();
            // The public provider API has no PnP identity; never pair two same-model units by enumeration order.
            if (group.Length > 1 || native.Length != 1)
            {
                if (group.Any(item => !item.HasControlInterface) || native.Length > 1)
                    diagnostic?.Invoke($"headset-audio native GIP unresolved pid={productId:X4}: " +
                        $"deviceNodes={group.Length} controllers={native.Length}");
                continue;
            }
            // shortcut: singleton GIP-only devices use model identity until the provider offers a stable unit ID.
            var connection = group.FirstOrDefault() ?? new RazerHeadsetAudioConnection(
                $"gip:1532:{productId:X4}", productId, Products[productId], 0,
                Transport: RazerHeadsetAudioTransport.Gip60, PhysicalDeviceKey: $"gip:1532:{productId:X4}");
            var index = result.IndexOf(connection);
            var resolved = connection with { NativeGipEndpoint = native[0], HasControlInterface = true };
            if (index < 0) result.Add(resolved);
            else result[index] = resolved;
            diagnostic?.Invoke($"headset-audio selected Windows Gaming Input GIP pid={productId:X4} path={connection.DevicePath}");
        }
        // A GIP receiver can enumerate over USB before its native Xbox controller
        // channel is ready. Keep that USB node internal for identity matching, but
        // never publish it as a headset missing a control interface.
        return result
            .Where(item => item.HasControlInterface ||
                item.Transport != RazerHeadsetAudioTransport.Gip60)
            .OrderByDescending(item => item.HasControlInterface)
            .ThenBy(item => item.ProductId)
            .ToArray();
    }

    private static bool IsSamePhysicalDevice(RazerHeadsetAudioConnection left, RazerHeadsetAudioConnection right)
    {
        if (left.ProductId != right.ProductId) return false;
        if (ValidContainer(left.ContainerId) is { } leftId && ValidContainer(right.ContainerId) is { } rightId)
            return leftId == rightId;
        if (!string.IsNullOrWhiteSpace(left.UsbParentDeviceId) && !string.IsNullOrWhiteSpace(right.UsbParentDeviceId))
            return StringComparer.OrdinalIgnoreCase.Equals(left.UsbParentDeviceId, right.UsbParentDeviceId);
        if (!string.IsNullOrWhiteSpace(left.PhysicalDeviceKey) && !string.IsNullOrWhiteSpace(right.PhysicalDeviceKey) &&
            StringComparer.OrdinalIgnoreCase.Equals(left.PhysicalDeviceKey, right.PhysicalDeviceKey)) return true;
        return StringComparer.OrdinalIgnoreCase.Equals(left.DevicePath, right.DevicePath);

        static Guid? ValidContainer(string? value) => Guid.TryParse(value, out var id) && id != Guid.Empty &&
            id != new Guid("00000000-0000-0000-FFFF-FFFFFFFFFFFF") ? id : null;
    }
}
