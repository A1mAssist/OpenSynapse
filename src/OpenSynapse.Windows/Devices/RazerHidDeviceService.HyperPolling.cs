using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    public async Task<byte> GetHyperPollingIndicatorAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        // The get/set pair shares the receiver transaction declared by the catalog.
        var response = await ExecuteAsync(connection, RazerHidMouseProtocol.CreateMisc(connection.Definition,
            "set_hyperpolling_wireless_dongle_indicator_led_mode", [], RazerHidMouseProtocol.Misc["get_indicator_led_configuration"]), cancellationToken).ConfigureAwait(false);
        var mode = RazerHidStandardProtocol.Arguments(response, 1)[0];
        return mode is >= 1 and <= 3 ? mode
            : throw new RazerReportMismatchException($"Invalid HyperPolling indicator mode: {mode}.");
    }

    public Task SetHyperPollingIndicatorAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        if (mode is < 1 or > 3)
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }
        return RunExclusiveAsync(connection, async token =>
        {
            await ExecuteWithoutResultAsync(connection, RazerHidMouseProtocol.CreateMisc(connection.Definition,
                "set_hyperpolling_wireless_dongle_indicator_led_mode", [mode], RazerHidMouseProtocol.Misc["set_indicator_led_configuration"]), token).ConfigureAwait(false);
            var actual = await GetHyperPollingIndicatorAsync(connection, token).ConfigureAwait(false);
            WriteDiagnostic(connection.Definition.ProductId,
                $"HyperPolling indicator: requested={mode}, readback={actual}.");
            if (actual != mode)
                throw new RazerReportMismatchException($"HyperPolling indicator readback mismatch: requested={mode}, actual={actual}.");
        }, cancellationToken);
    }

    public async Task PairHyperPollingAsync(
        RazerHidDeviceConnection connection,
        ushort mouseProductId,
        CancellationToken cancellationToken = default)
    {
        var (step1, step2) = HyperPollingPair(connection.Definition, mouseProductId);
        await ExecuteWithoutResultAsync(connection, step1, cancellationToken).ConfigureAwait(false);
        await ExecuteWithoutResultAsync(connection, step2, cancellationToken).ConfigureAwait(false);
    }

    public Task UnpairHyperPollingAsync(
        RazerHidDeviceConnection connection,
        ushort mouseProductId,
        CancellationToken cancellationToken = default) =>
        ExecuteWithoutResultAsync(connection, HyperPollingUnpair(connection.Definition, mouseProductId), cancellationToken);

    internal static (RazerHidRequest, RazerHidRequest) HyperPollingPair(RazerHidDeviceDefinition device, ushort productId)
    {
        var scan = RazerFeatureReport.Operations.CatalogName("set_hyperpolling_wireless_dongle_pair_step1");
        var pair = RazerFeatureReport.Operations.CatalogName("set_hyperpolling_wireless_dongle_pair_step2");
        // The HyperPolling path only admits the original 00xx mouse IDs.
        return (new(scan, RazerPairingProtocol.CreateSetDeviceScanRequest(device.GetRequiredTransaction(scan), RazerPairingProtocol.ScanStart)),
            new(pair, RazerPairingProtocol.CreateSetDevicePairingModeRequest(device.GetRequiredTransaction(pair),
                RazerPairingProtocol.PairModeDefault, checked((byte)productId))));
    }

    internal static RazerHidRequest HyperPollingUnpair(RazerHidDeviceDefinition device, ushort productId)
    {
        var unpair = RazerFeatureReport.Operations.CatalogName("set_hyperpolling_wireless_dongle_unpair");
        return new(unpair, RazerPairingProtocol.CreateSetDeviceUnpairRequest(device.GetRequiredTransaction(unpair), checked((byte)productId)));
    }
}
