using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHeadsetAudioService
{
    private async Task<RazerHeadsetAudioState> ReadKrakenBaseStateAsync(
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        Version? firmware = null;
        RazerHapticsControlState? haptics = null;
        try
        {
            firmware = RazerKrakenBaseProtocol.ParseFirmware(
                await QueryKrakenBaseAsync(
                        RazerKrakenBaseProtocol.CreateFirmwareRequest(), cancellationToken)
                    .ConfigureAwait(false), _productId);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"krakenbase firmware read failed: {exception.Message}");
            errors.Add($"firmware: {exception.Message}");
        }

        string? serial = null;
        try
        {
            serial = RazerKrakenBaseProtocol.ParseSerialNumber(
                await QueryKrakenBaseAsync(
                        RazerKrakenBaseProtocol.CreateSerialNumberRequest(_productId), cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"krakenbase serial number read failed: {exception.Message}");
            errors.Add($"serial number: {exception.Message}");
        }

        if (SupportsKrakenBaseHaptics(_productId))
        {
            try
            {
                haptics = RazerKrakenBaseProtocol.ParseHapticsControl(
                    await QueryKrakenBaseHapticsAsync(
                            RazerKrakenBaseProtocol.CreateHapticsControlRequest(),
                            RazerKrakenBaseProtocol.GetHapticsCommand,
                            cancellationToken)
                        .ConfigureAwait(false));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"krakenbase haptics read failed: {exception.Message}");
                errors.Add($"haptics: {exception.Message}");
            }
        }

        return new RazerHeadsetAudioState(
            firmware,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            errors)
        {
            SerialNumber = serial,
            Haptics = haptics,
        };
    }

    internal static bool SupportsKrakenBaseHaptics(ushort productId) => productId == 0x0533;

    private async Task SetKrakenBaseHapticsAsync(
        bool enabled,
        ushort strength,
        CancellationToken cancellationToken)
    {
        if (!SupportsKrakenBaseHaptics(_productId))
        {
            throw new NotSupportedException("This KrakenBase model has no haptics control.");
        }

        var intensity = (byte)Math.Clamp(
            strength,
            RazerKrakenBaseProtocol.HapticsMinimumIntensity,
            RazerKrakenBaseProtocol.HapticsMaximumIntensity);
        await QueryKrakenBaseHapticsAsync(
                RazerKrakenBaseProtocol.CreateSetHapticsControlRequest(enabled, intensity),
                RazerKrakenBaseProtocol.SetHapticsCommand,
                cancellationToken)
            .ConfigureAwait(false);

        var state = RazerKrakenBaseProtocol.ParseHapticsControl(
            await QueryKrakenBaseHapticsAsync(
                    RazerKrakenBaseProtocol.CreateHapticsControlRequest(),
                    RazerKrakenBaseProtocol.GetHapticsCommand,
                    cancellationToken)
                .ConfigureAwait(false));
        if (state != new RazerHapticsControlState(enabled, intensity))
        {
            throw new InvalidOperationException(
                $"KrakenBase haptics readback {state.Enabled}/{state.Strength} did not match the write.");
        }
    }

    private async Task<byte[]> QueryKrakenBaseHapticsAsync(
        byte[] request,
        byte expectedCommand,
        CancellationToken cancellationToken)
    {
        // The bundle retries the whole transaction and polls for the 0x61/command
        // response; a single HID read can otherwise consume an unrelated event.
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await QueryKrakenBaseAsync(request, cancellationToken)
                .ConfigureAwait(false);
            if (response.Length >= 2 &&
                response[0] == RazerKrakenBaseProtocol.HapticsResponsePrefix &&
                response[1] == expectedCommand)
            {
                return response;
            }
        }

        throw new InvalidDataException(
            $"KrakenBase did not answer the haptics command 0x{expectedCommand:X2}.");
    }

    private Task<byte[]> QueryKrakenBaseAsync(
        byte[] request,
        CancellationToken cancellationToken) =>
        _hidReports.QueryAsync(
            _devicePath,
            RazerKrakenBaseProtocol.PadOutputReport(request, _outputReportLength),
            _deviceWait,
            cancellationToken);

}
