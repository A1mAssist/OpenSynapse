using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private async Task<int> GetKeyboardPollingRateAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken)
    {
        var polling = RazerKeyboardPollingCapabilities.ForProduct(connection.Definition.ProductId);
        if (!polling.IsSupported)
            throw new NotSupportedException("This keyboard connection has no declared polling control.");
        var profileId = await ReadActiveProfileIdAsync(connection, cancellationToken).ConfigureAwait(false) ?? 0;
        return await ReadKeyboardPollingRateAsync(connection, polling, profileId, cancellationToken).ConfigureAwait(false);
    }

    private async Task<int?> SetKeyboardPollingRateAsync(
        RazerHidDeviceConnection connection, int hertz, CancellationToken cancellationToken)
    {
        var polling = RazerKeyboardPollingCapabilities.ForProduct(connection.Definition.ProductId);
        polling.ValidateRate(hertz);
        var profileId = await ReadActiveProfileIdAsync(connection, cancellationToken).ConfigureAwait(false) ?? 0;
        var previous = await ReadKeyboardPollingRateAsync(
            connection, polling, profileId, cancellationToken).ConfigureAwait(false);
        if (previous == hertz) return previous;
        try
        {
            await WriteKeyboardPollingRateAsync(connection, polling, profileId, hertz, cancellationToken).ConfigureAwait(false);
            var actual = await ReadKeyboardPollingRateAsync(
                connection, polling, profileId, cancellationToken).ConfigureAwait(false);
            if (actual != hertz)
                throw new InvalidOperationException($"Keyboard polling readback was {actual} Hz, expected {hertz} Hz.");
            return actual;
        }
        catch (Exception failure)
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await WriteKeyboardPollingRateAsync(connection, polling, profileId, previous, cleanup.Token).ConfigureAwait(false);
                var restored = await ReadKeyboardPollingRateAsync(
                    connection, polling, profileId, cleanup.Token).ConfigureAwait(false);
                if (restored != previous)
                    throw new InvalidOperationException("The keyboard did not restore its previous polling rate.");
            }
            catch (Exception recovery)
            {
                throw new InvalidOperationException("The keyboard polling write failed and could not be restored.",
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }

    private async Task<int> ReadKeyboardPollingRateAsync(
        RazerHidDeviceConnection connection, RazerKeyboardPollingCapabilities polling,
        byte profileId, CancellationToken cancellationToken)
    {
        var response = await ExecuteAsync(connection, new RazerHidRequest(
            polling.ReadBuilder, polling.CreateReadRequest(
                connection.Definition.GetRequiredTransaction(polling.ReadBuilder), profileId)),
            cancellationToken).ConfigureAwait(false);
        return polling.ReadResponse(response);
    }

    private Task WriteKeyboardPollingRateAsync(
        RazerHidDeviceConnection connection, RazerKeyboardPollingCapabilities polling,
        byte profileId, int hertz, CancellationToken cancellationToken) =>
        ExecuteWithoutResultAsync(connection, new RazerHidRequest(
            polling.WriteBuilder, polling.CreateWriteRequest(
                connection.Definition.GetRequiredTransaction(polling.WriteBuilder), profileId, hertz)),
            cancellationToken);
}
