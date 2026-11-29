using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerGipHeadsetService
{
    private async Task<Dictionary<RazerGipSetting, int>> ReadControlsAsync(
        List<string> errors, Version? firmware, CancellationToken token)
    {
        var values = new Dictionary<RazerGipSetting, int>();
        foreach (var control in RazerGipHeadsetProtocol.Controls(_productId, firmware))
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(1));
                var payload = await ReadControlPayloadAsync(control, deadline.Token).ConfigureAwait(false);
                values[control.Setting] = RazerGipHeadsetProtocol.ReadControl(control, payload);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                errors.Add($"{control.Setting}: read timed out.");
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"{control.Setting}: {exception.Message}");
            }
        }
        return values;
    }

    public async Task SetControlAsync(RazerGipSetting setting, int value, CancellationToken token = default)
    {
        var control = RazerGipHeadsetProtocol.Controls(_productId).SingleOrDefault(item => item.Setting == setting)
            ?? throw new NotSupportedException($"GIP {_productId:X4} does not support {setting}.");
        if (value < 0 || value > control.Maximum) throw new ArgumentOutOfRangeException(nameof(value));
        await _eqGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var readback = await ReadControlPayloadAsync(control, token).ConfigureAwait(false);
            var previous = RazerGipHeadsetProtocol.WriteControl(control,
                RazerGipHeadsetProtocol.ReadControl(control, readback), readback);
            var requested = RazerGipHeadsetProtocol.WriteControl(control, value, previous);
            if (requested.SequenceEqual(previous)) return;
            try
            {
                await WriteAsync(control.WriteCommand, requested, token).ConfigureAwait(false);
                await VerifyControlAsync(control, value, token).ConfigureAwait(false);
            }
            catch (Exception failure)
            {
                try
                {
                    using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
                    await WriteAsync(control.WriteCommand, previous, recovery.Token).ConfigureAwait(false);
                    await VerifyControlAsync(control, RazerGipHeadsetProtocol.ReadControl(control, previous),
                        recovery.Token).ConfigureAwait(false);
                }
                catch (Exception rollback)
                {
                    throw new IOException($"{setting} failed and its original state could not be restored.",
                        new AggregateException(failure, rollback));
                }
                throw;
            }
        }
        finally { _eqGate.Release(); }
    }

    private Task<byte[]> ReadControlPayloadAsync(RazerGipControl control, CancellationToken token) =>
        ExchangeAsync(control.ReadCommand,
            RazerGipHeadsetProtocol.CreateWrite(_productId, control.ReadCommand, control.ReadPayload), token);

    private async Task VerifyControlAsync(RazerGipControl control, int expected, CancellationToken token)
    {
        var actual = RazerGipHeadsetProtocol.ReadControl(control,
            await ReadControlPayloadAsync(control, token).ConfigureAwait(false));
        if (actual != expected)
            throw new IOException($"GIP {control.Setting} readback mismatch: requested {expected}, received {actual}.");
    }
}
