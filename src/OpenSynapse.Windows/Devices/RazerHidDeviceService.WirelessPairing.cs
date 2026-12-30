using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // Scan (0x46) and pairing mode (0x41) take 0x00; the transport rewrites the
    // DualLink keyboard and 00A4 dock branches itself.
    private static byte PairingTransactionId => RazerPairingProtocol.PairingTransactionId;

    public async Task<RazerWirelessConnectionState> GetActiveWirelessConnectionStateAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerPairingProtocol.CreateGetActiveWirelessConnectionStateRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_device_get_active_wireless_connection_state", request),
            cancellationToken).ConfigureAwait(false);
        return RazerPairingProtocol.ParseActiveWirelessConnectionState(response, request);
    }

    public async Task<IReadOnlyList<RazerWirelessDeviceConnectionStatus>>
        GetMultipleDeviceWirelessConnectionStatusV2Async(
            RazerHidDeviceConnection connection,
            CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request =
            RazerPairingProtocol.CreateGetMultipleDeviceWirelessConnectionStatusV2Request(MiddlewareTransactionId);
        // The list belongs to the physical receiver even when a child asks for it.
        // Keep ordinary child commands on their own bank and target this GET at the linker.
        var productId = DeviceIdParser.TryParse(connection.DevicePath, out var vendorId, out var endpointId) &&
            vendorId == RazerHidDeviceDefinition.VendorId && IsLinkedDeviceParent(endpointId)
                ? endpointId : connection.Definition.ProductId;
        var response = await _executor.ExecuteAsync(connection,
            new RazerHidRequest(WirelessLinkProbe, request),
            cancellationToken, logicalProductId: productId).ConfigureAwait(false);
        return RazerPairingProtocol.ParseMultipleDeviceWirelessConnectionStatusV2(response, request);
    }

    public Task SetDevicePairingModeAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        ushort productId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_device_set_pairing_mode",
                RazerPairingProtocol.CreateSetDevicePairingModeRequest(PairingTransactionId, mode, productId)),
            cancellationToken);
    }

    public Task SetDeviceScanAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        // A dock already scanning answers busy; PairWirelessCandidateAsync treats that
        // as success, so this command must not spend the write retry budget first.
        return ExecuteOnceWithoutResultAsync(connection,
            new RazerHidRequest("razer_device_set_device_scan",
                RazerPairingProtocol.CreateSetDeviceScanRequest(PairingTransactionId, mode)),
            cancellationToken);
    }

    public async Task PairWirelessCandidateAsync(
        RazerHidDeviceConnection connection,
        ushort candidateProductId,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await SetDeviceScanAsync(connection, RazerPairingProtocol.ScanStart, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (RazerDeviceTimeoutException exception) when (
            connection.Definition.ProductId == RazerPairingProtocol.Dock && exception.IsRetryableBusy)
        {
            // A Dock left scanning by an earlier attempt answers Busy; pairing can still proceed.
            WriteDiagnostic(connection.Definition.ProductId,
                "wireless pairing scan is already in progress; sending pairing mode");
        }
        await Task.Delay(300, cancellationToken).ConfigureAwait(false);
        await SetDevicePairingModeAsync(connection, RazerPairingProtocol.PairModeDefault,
            candidateProductId, cancellationToken).ConfigureAwait(false);
        ForgetPairedEditions(connection);
    }

    public async Task UnpairWirelessDeviceAsync(
        RazerHidDeviceConnection connection,
        ushort productId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        await ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_device_unpair",
                RazerPairingProtocol.CreateSetDeviceUnpairRequest(MiddlewareTransactionId, productId)),
            cancellationToken).ConfigureAwait(false);
        ForgetPairedEditions(connection);
    }

    private void ForgetPairedEditions(RazerHidDeviceConnection receiver)
    {
        _editions.TryRemove(receiver.InstanceId, out _);
        foreach (var entry in _editions)
            if (entry.Key.StartsWith(receiver.InstanceId + "#linked-", StringComparison.OrdinalIgnoreCase))
                _editions.TryRemove(entry);
    }

    public Task SetActiveWirelessConnectionStateAsync(
        RazerHidDeviceConnection connection,
        byte connectionType,
        byte state,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_device_set_active_wireless_connection_state",
                RazerPairingProtocol.CreateSetActiveWirelessConnectionStateRequest(
                    MiddlewareTransactionId, connectionType, state)),
            cancellationToken);
    }

    internal async Task ProbeWirelessPairingAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        ISet<RazerHidBackendCapability> result,
        CancellationToken cancellationToken)
    {
        if (definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard))
        {
            return;
        }

        var request = RazerPairingProtocol.CreateGetActiveWirelessConnectionStateRequest(MiddlewareTransactionId);
        // Wired devices commonly reject or time out on this GET; ProbeMiddlewareAsync records that as unsupported.
        if (await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "wireless.activeState", request, response =>
                {
                    _ = RazerPairingProtocol.ParseActiveWirelessConnectionState(response, request);
                    return true;
                }, cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.WirelessConnectionStateRead);
            result.Add(RazerHidBackendCapability.WirelessPairingWrite);
        }
    }
}
