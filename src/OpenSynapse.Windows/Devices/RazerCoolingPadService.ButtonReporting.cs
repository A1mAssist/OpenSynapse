using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerCoolingPadService
{
    private const byte ButtonReportingTransactionId = 0x1F;

    // A HID write can take effect even if its reply is lost. Keep the obligation
    // to restore separate from permission to handle reports.
    internal bool ButtonRestorePending { get; private set; }

    internal async Task<bool> EnableButtonReportingAsync(CancellationToken caller)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(caller);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        var cancellationToken = timeout.Token;
        var attempted = false;
        try
        {
            var original = await ReadButtonReportingModeAsync(cancellationToken).ConfigureAwait(false);
            if (original == RazerHidStandardProtocol.DriverDeviceMode)
            {
                if (ButtonRestorePending) return true;
                _diagnostic?.Invoke("cooling pad button reporting already in Driver mode; leaving it untouched");
                return false;
            }
            ButtonRestorePending = false;
            if (original != RazerHidStandardProtocol.NormalDeviceMode)
            {
                _diagnostic?.Invoke($"cooling pad button reporting mode 0x{original:X2} is not restorable; leaving it untouched");
                return false;
            }

            cancellationToken.ThrowIfCancellationRequested();
            attempted = true;
            ButtonRestorePending = true;
            await SetAndVerifyButtonModeAsync(RazerHidStandardProtocol.DriverDeviceMode, cancellationToken).ConfigureAwait(false);
            _diagnostic?.Invoke("cooling pad native button report enabled (00:04 [03,00], Driver mode)");
            return true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            _diagnostic?.Invoke($"cooling pad enable button reporting unavailable: {exception.Message}");
            await RestoreButtonReportingAsync(rollback: attempted).ConfigureAwait(false);
            caller.ThrowIfCancellationRequested();
            return false;
        }
    }

    private async Task SetAndVerifyButtonModeAsync(byte mode, CancellationToken cancellationToken)
    {
        var request = RazerHidStandardProtocol.SetDeviceMode(
            ButtonReportingTransactionId, mode, protocol25: false).Report;
        await QueryAsync(request, $"set button reporting mode 0x{mode:X2}", cancellationToken).ConfigureAwait(false);
        var actual = await ReadButtonReportingModeAsync(cancellationToken).ConfigureAwait(false);
        if (actual != mode)
            throw new InvalidOperationException($"Cooling pad button mode readback 0x{actual:X2}, expected 0x{mode:X2}.");
    }

    private async Task<byte> ReadButtonReportingModeAsync(CancellationToken cancellationToken)
    {
        var request = RazerHidStandardProtocol.GetDeviceMode(
            ButtonReportingTransactionId, protocol25: false).Report;
        var response = await QueryAsync(request, "read button reporting mode", cancellationToken).ConfigureAwait(false);
        return RazerHidStandardProtocol.ParseDeviceMode(response);
    }

    internal void TransferButtonRestoreTo(RazerCoolingPadService replacement)
    {
        if (ReferenceEquals(this, replacement) || !ButtonRestorePending) return;
        if (string.IsNullOrEmpty(PhysicalDeviceKey) ||
            !StringComparer.OrdinalIgnoreCase.Equals(PhysicalDeviceKey, replacement.PhysicalDeviceKey))
            throw new InvalidOperationException("Cannot transfer button ownership between cooling pads.");
        replacement.ButtonRestorePending = true;
        ButtonRestorePending = false;
    }

    internal async Task<bool> RestoreButtonReportingAsync(bool rollback = false)
    {
        if (!ButtonRestorePending) return true;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            // A failed 00:84 just after arming must not prevent the compensating
            // write. For a later release, first check nobody changed the mode.
            if (!rollback)
            {
                var mode = await ReadButtonReportingModeAsync(timeout.Token).ConfigureAwait(false);
                if (mode != RazerHidStandardProtocol.DriverDeviceMode)
                {
                    _diagnostic?.Invoke($"cooling pad no longer in Driver mode (0x{mode:X2}); leaving it untouched");
                    ButtonRestorePending = false;
                    return true;
                }
            }
            await SetAndVerifyButtonModeAsync(RazerHidStandardProtocol.NormalDeviceMode, timeout.Token).ConfigureAwait(false);
            ButtonRestorePending = false;
            _diagnostic?.Invoke("cooling pad button reporting restored to firmware Normal mode");
            return true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            _diagnostic?.Invoke($"cooling pad restore button reporting failed: {exception.Message}");
            return false;
        }
    }
}
