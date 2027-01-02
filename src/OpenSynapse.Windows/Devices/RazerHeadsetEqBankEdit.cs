namespace OpenSynapse.Windows.Devices;

public sealed record RazerHeadsetEqSnapshot(byte SelectedPreset, byte EditedPreset, byte[] EditedBands)
{
    internal byte[][]? SlotOrders { get; init; }
}

internal static class RazerHeadsetEqBankEdit
{
    internal static async Task<RazerHeadsetEqSnapshot> ApplyAsync(
        byte preset, byte[] bands,
        Func<CancellationToken, Task<byte>> readPreset,
        Func<byte, CancellationToken, Task> selectPreset,
        Func<CancellationToken, Task<byte[]>> readBands,
        Func<byte[], CancellationToken, Task> writeBands,
        CancellationToken cancellationToken)
    {
        var previousPreset = await readPreset(cancellationToken).ConfigureAwait(false);
        byte[]? previousBands = null;
        try
        {
            await selectPreset(preset, cancellationToken).ConfigureAwait(false);
            previousBands = (await readBands(cancellationToken).ConfigureAwait(false)).ToArray();
            await writeBands(bands, cancellationToken).ConfigureAwait(false);
            return new(previousPreset, preset, previousBands);
        }
        catch (Exception original)
        {
            var failures = new List<Exception>();
            if (previousBands is not null)
            {
                try
                {
                    // Restore the edited bank before returning to the original selection.
                    await selectPreset(preset, CancellationToken.None).ConfigureAwait(false);
                    await writeBands(previousBands, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception error) { failures.Add(error); }
            }
            try { await selectPreset(previousPreset, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) { failures.Add(error); }
            if (failures.Count > 0)
                throw new InvalidOperationException(
                    $"EQ edit failed: {original.Message}. Restore failed: {string.Join("; ", failures.Select(error => error.Message))}", original);
            throw;
        }
    }
}
