using System.Collections.Concurrent;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

// The connection, not the selected Chroma page, owns a fan loop or a button controller.
internal sealed class ChromaAccessorySessions<T>(
    Func<RazerChromaDeviceConnection, CancellationToken, Task<T?>> create,
    Func<T, CancellationToken, Task> initialize,
    Action<string> diagnostic) : IAsyncDisposable where T : class, IAsyncDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<string, (RazerChromaDeviceConnection Connection, T Session)> _sessions =
        new(StringComparer.OrdinalIgnoreCase);
    private RazerChromaDeviceConnection[]? _present;

    internal bool IsEmpty => _sessions.IsEmpty;
    internal IEnumerable<T> Values => _sessions.Values.Select(item => item.Session);

    internal T? FindForInput(int productId, string? instanceId)
    {
        T? fallback = null;
        var matches = 0;
        foreach (var (connection, session) in _sessions.Values)
        {
            if (connection.ProductId != productId) continue;
            if (!string.IsNullOrWhiteSpace(instanceId) &&
                StringComparer.OrdinalIgnoreCase.Equals(instanceId, connection.InstanceId)) return session;
            matches++;
            if (string.IsNullOrWhiteSpace(instanceId) || string.IsNullOrWhiteSpace(connection.InstanceId)) fallback = session;
        }
        return matches == 1 ? fallback : null;
    }

    private static bool SameEndpoint(RazerChromaDeviceConnection a, RazerChromaDeviceConnection b) =>
        a.ProductId == b.ProductId && a.Channel == b.Channel &&
        StringComparer.OrdinalIgnoreCase.Equals(a.DevicePath, b.DevicePath) &&
        StringComparer.OrdinalIgnoreCase.Equals(a.InstanceId, b.InstanceId);

    internal async Task SyncAsync(RazerChromaDeviceConnection[] present, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            if (_stop.IsCancellationRequested) return;
            token.ThrowIfCancellationRequested();
            _present = present;
            foreach (var (path, item) in _sessions)
            {
                if (!present.Any(c => SameEndpoint(c, item.Connection)) && _sessions.TryRemove(path, out var stale))
                    await stale.Session.DisposeAsync();
            }
            foreach (var connection in present) await GetOrCreateAsync(connection, token);
        }
        finally { _gate.Release(); }
    }

    internal async Task<T?> GetAsync(RazerChromaDeviceConnection connection, CancellationToken token)
    {
        await _gate.WaitAsync(token);
        try
        {
            // A selection queued before a rescan must not recreate the removed endpoint.
            if (_present is not null && !_present.Any(c => SameEndpoint(c, connection))) return null;
            return await GetOrCreateAsync(connection, token);
        }
        finally { _gate.Release(); }
    }

    private async Task<T?> GetOrCreateAsync(RazerChromaDeviceConnection connection, CancellationToken token)
    {
        if (_stop.IsCancellationRequested) return null;
        token.ThrowIfCancellationRequested();
        if (_sessions.TryGetValue(connection.DevicePath, out var existing))
            return SameEndpoint(existing.Connection, connection) ? existing.Session : null;

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _stop.Token);
        T? candidate = null;
        try
        {
            try
            {
                candidate = await create(connection, linked.Token);
                if (candidate is null) return null;
                linked.Token.ThrowIfCancellationRequested();
                await initialize(candidate, linked.Token);
            }
            catch (Exception error) when (RuntimeErrors.IsExpected(error) || error is InvalidDataException or
                TimeoutException or System.Runtime.InteropServices.COMException)
            {
                // A failed initial profile may be retried on the same usable controller.
                diagnostic(error.Message);
                if (candidate is null) return null;
            }
            linked.Token.ThrowIfCancellationRequested();
            _sessions[connection.DevicePath] = (connection, candidate);
            var published = candidate;
            candidate = null;
            return published;
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested && !token.IsCancellationRequested)
        {
            return null;
        }
        finally
        {
            if (candidate is not null) await candidate.DisposeAsync();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        await _gate.WaitAsync();
        try
        {
            var sessions = _sessions.Values;
            _sessions.Clear();
            _present = [];
            await Task.WhenAll(sessions.Select(item => item.Session.DisposeAsync().AsTask()));
        }
        finally { _gate.Release(); }
    }
}
