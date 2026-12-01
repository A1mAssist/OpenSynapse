using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerSurfaceCalibrationClient
{
    private byte? _originalDeviceMode;
    private bool _samplingMode;

    private Task WithCalibrationModeAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken,
        bool preparing = false, bool finishing = false) =>
        _transaction(async token =>
        {
            var restore = finishing || !_samplingMode;
            if (finishing) await RestoreDeviceModeCoreAsync(token).ConfigureAwait(false);
            try
            {
                if (preparing) await EnterCalibrationModeAsync(token).ConfigureAwait(false);
                await action(token).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                if (restore) await RestoreDeviceModeAfterAsync(failure).ConfigureAwait(false);
                throw;
            }
            if (preparing) _samplingMode = true;
            else if (restore) await RestoreDeviceModeAfterAsync().ConfigureAwait(false);
        }, cancellationToken);

    private async Task EnterCalibrationModeAsync(CancellationToken token)
    {
        // Synapse's setupDevice supplies driver mode; 0078's working calibration
        // logs had this prerequisite supplied by a private-key macro.
        if (Profile.Calibration?.ProductId != 0x0078) return;
        var original = await ReadDeviceModeAsync(token).ConfigureAwait(false);
        if (original == RazerHidStandardProtocol.DriverDeviceMode) return;
        if (original != RazerHidStandardProtocol.NormalDeviceMode)
            throw new InvalidOperationException("The mouse is not in a mode that can safely enter surface calibration.");

        // Persist before writing, so the existing startup recovery can undo a forced exit.
        _modeStore?.Save(0x0078, original);
        _originalDeviceMode = original;
        await SetDeviceModeAsync(RazerHidStandardProtocol.DriverDeviceMode, token).ConfigureAwait(false);
    }

    private async Task RestoreDeviceModeCoreAsync(CancellationToken token)
    {
        _samplingMode = false;
        if (_originalDeviceMode is not { } original) return;
        var current = await ReadDeviceModeAsync(token).ConfigureAwait(false);
        if (current is not (RazerHidStandardProtocol.NormalDeviceMode or RazerHidStandardProtocol.DriverDeviceMode))
            throw new InvalidOperationException("The mouse changed to an unknown mode during calibration; recovery is pending.");
        if (current != original)
            await SetDeviceModeAsync(original, token).ConfigureAwait(false);
        _modeStore?.Remove(0x0078);
        _originalDeviceMode = null;
    }

    private async Task RestoreDeviceModeAfterAsync(Exception? failure = null)
    {
        using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try { await RestoreDeviceModeCoreAsync(cleanup.Token).ConfigureAwait(false); }
        catch (Exception cleanupError) when (failure is not null)
        {
            throw new AggregateException("Calibration failed and the original mouse mode could not be restored.", failure, cleanupError);
        }
    }

    private async Task<byte> ReadDeviceModeAsync(CancellationToken token)
    {
        var request = RazerHidStandardProtocol.GetDeviceMode(TransactionId, protocol25: false).Report;
        var response = await _execute(request, token).ConfigureAwait(false);
        if (!RazerFeatureReport.MatchesCommand(request, response) || response[1] != 0x02)
            throw new InvalidDataException("The mouse device mode could not be read before calibration.");
        return RazerHidStandardProtocol.ParseDeviceMode(response);
    }

    private async Task SetDeviceModeAsync(byte mode, CancellationToken token)
    {
        await WriteAsync(RazerHidStandardProtocol.SetDeviceMode(TransactionId, mode, protocol25: false).Report, token)
            .ConfigureAwait(false);
        if (await ReadDeviceModeAsync(token).ConfigureAwait(false) != mode)
            throw new InvalidDataException("The mouse did not enter the requested calibration device mode.");
    }
}
