namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    // The slot guard can run on a worker thread. Keep the whole layer's I/O inside
    // it, including single-key retries, and construct the editor rows back on the UI thread.
    private async Task<Dictionary<byte, (RazerMappingAssignment? Assignment, Exception? Error)>> ReadLayerAssignmentsAsync(
        byte[] ids, byte mode, byte? slot, CancellationToken cancellationToken)
    {
        var result = new Dictionary<byte, (RazerMappingAssignment?, Exception?)>(ids.Length);
        async Task ReadLayerAsync(CancellationToken token)
        {
            IReadOnlyDictionary<byte, RazerMappingAssignment>? preloaded = null;
            if (ids.Length > 1)
            {
                try
                {
                    // Multi-key firmware reads eight keys per request. Fall back for any missing keys.
                    preloaded = await _transport.GetAssignmentsAsync(
                        ids.Where(id => !IsFixedSideKey(_productId, id)).ToArray(), mode, token).ConfigureAwait(true);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _log?.Invoke($"mapping batch read failed: {exception.Message}");
                }
            }
            var actuations = await ReadOptionalActuationsAsync(ids, token).ConfigureAwait(true);
            foreach (var id in ids.Where(id => id != 0))
            {
                if (IsFixedSideKey(_productId, id))
                {
                    result[id] = default;
                    continue;
                }
                var (assignment, error) = preloaded?.TryGetValue(id, out var batched) == true
                    ? (batched, null)
                    : await ReadAssignmentWithRetryAsync(id, mode, token).ConfigureAwait(true);
                if (assignment is { Actuation: null } && actuations.TryGetValue(id, out var band))
                    assignment = assignment with { Actuation = band };
                result[id] = (assignment, error);
            }
        }

        if (slot is { } confirmed)
            await _transport.RunInMappingProfileAsync(confirmed, ReadLayerAsync, cancellationToken).ConfigureAwait(true);
        else
            await ReadLayerAsync(cancellationToken).ConfigureAwait(true);
        return result;
    }

    private async Task<(RazerMappingAssignment?, Exception?)> ReadAssignmentWithRetryAsync(
        byte id, byte mode, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return (await _transport.GetAssignmentAsync(id, mode, token).ConfigureAwait(true), null); }
            catch (Exception exception) when (IsExpected(exception))
            {
                if (!IsRetryableMappingRead(exception) || attempt == 2) return (null, exception);
                await Task.Delay(TimeSpan.FromMilliseconds(40 * (attempt + 1)), token).ConfigureAwait(true);
            }
        }
    }
}
