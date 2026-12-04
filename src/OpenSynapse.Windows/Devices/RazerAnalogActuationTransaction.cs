using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Devices;

internal static class RazerAnalogActuationTransaction
{
    internal static async Task ApplyAsync(RazerAnalogActuation previous, RazerAnalogActuation desired,
        Func<RazerAnalogActuation, CancellationToken, Task> write,
        Func<CancellationToken, Task<RazerAnalogActuation>> read,
        CancellationToken cancellationToken)
    {
        if (previous == desired) return;
        try
        {
            await write(desired, cancellationToken).ConfigureAwait(false);
            if (await read(cancellationToken).ConfigureAwait(false) != desired)
                throw new InvalidDataException("The keyboard kept a different actuation point.");
        }
        catch (Exception applyError)
        {
            // The write may have succeeded even when its acknowledgement or readback failed.
            using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                await write(previous, restore.Token).ConfigureAwait(false);
                if (await read(restore.Token).ConfigureAwait(false) != previous)
                    throw new InvalidDataException("The previous actuation point could not be confirmed.");
            }
            catch (Exception restoreError)
            {
                throw new IOException("Actuation apply and restoration both failed.",
                    new AggregateException(applyError, restoreError));
            }
            throw;
        }
    }
}
