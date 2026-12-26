using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    private const byte ButtonReportingTransactionId = 0x1F;

    /// <summary>
    /// True only while OpenSynapse changed Normal mode to Driver mode itself.
    /// Other owners of Driver mode are observed but never restored by us.
    /// </summary>
    public bool ButtonReportingOwned { get; private set; }

    /// <summary>
    /// 0F43 button reporting is Razer's standard generic device mode 00:04.
    /// Driver mode (03) redirects the fan and lighting buttons to report 05
    /// instead of letting firmware act on them; Normal mode (00) restores the
    /// firmware's own actions. Enter only while the Alpha six-gear option is
    /// on, and restore the mode that was read before the takeover.
    /// </summary>
    public async Task<bool> SetButtonReportingEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (!enabled)
        {
            if (!ButtonReportingOwned) return true;
            try
            {
                await WriteButtonReportingModeAsync(RazerHidStandardProtocol.NormalDeviceMode, cancellationToken).ConfigureAwait(false);
                ButtonReportingOwned = false;
                _diagnostic?.Invoke("cooling pad button reporting restored to firmware Normal mode");
                return true;
            }
            catch (Exception exception) when (IsExpected(exception) || exception is NotSupportedException)
            {
                _diagnostic?.Invoke($"cooling pad restore button reporting failed: {exception.Message}");
                return false;
            }
        }

        if (ButtonReportingOwned) return true;
        try
        {
            var original = await ReadButtonReportingModeAsync(cancellationToken).ConfigureAwait(false);
            if (original == RazerHidStandardProtocol.DriverDeviceMode)
            {
                _diagnostic?.Invoke("cooling pad button reporting already in Driver mode; leaving it untouched");
                return true;
            }
            if (original != RazerHidStandardProtocol.NormalDeviceMode)
            {
                _diagnostic?.Invoke($"cooling pad button reporting mode 0x{original:X2} is not restorable; leaving it untouched");
                return false;
            }

            await WriteButtonReportingModeAsync(RazerHidStandardProtocol.DriverDeviceMode, cancellationToken).ConfigureAwait(false);
            var actual = await ReadButtonReportingModeAsync(cancellationToken).ConfigureAwait(false);
            if (actual != RazerHidStandardProtocol.DriverDeviceMode)
                throw new InvalidOperationException(
                    $"Cooling pad button reporting mode readback was 0x{actual:X2}, expected Driver mode.");
            ButtonReportingOwned = true;
            _diagnostic?.Invoke("cooling pad native button report enabled (00:04 [03,00], Driver mode)");
            return true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is NotSupportedException)
        {
            _diagnostic?.Invoke($"cooling pad enable button reporting unavailable: {exception.Message}");
            return false;
        }
    }

    private Task WriteButtonReportingModeAsync(byte mode, CancellationToken cancellationToken)
    {
        var request = RazerHidStandardProtocol.SetDeviceMode(
            ButtonReportingTransactionId, mode, protocol25: false).Report;
        return QueryAsync(request, $"set button reporting mode 0x{mode:X2}", cancellationToken);
    }

    private async Task<byte> ReadButtonReportingModeAsync(CancellationToken cancellationToken)
    {
        var request = RazerHidStandardProtocol.GetDeviceMode(
            ButtonReportingTransactionId, protocol25: false).Report;
        var response = await QueryAsync(request, "read button reporting mode", cancellationToken).ConfigureAwait(false);
        return RazerHidStandardProtocol.ParseDeviceMode(response);
    }

    public Task RestoreButtonReportingAsync(CancellationToken cancellationToken) =>
        SetButtonReportingEnabledAsync(false, cancellationToken);
}
