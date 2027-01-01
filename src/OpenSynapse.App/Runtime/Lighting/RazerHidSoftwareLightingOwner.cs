using OpenSynapse.Windows.Devices;
using static OpenSynapse.Windows.Devices.RazerHidDeviceConnectionSiblings;

namespace OpenSynapse.App.ViewModels;

/// <summary>Owns endpoint lighting sessions independently of device-card editors.</summary>
internal sealed class RazerHidSoftwareLightingOwner : IAsyncDisposable
{
    private readonly Dictionary<RazerHidDeviceConnection, OpenSynapse.App.Runtime.RazerHidLightingSession> _sessions = new();
    private readonly Func<RazerHidDeviceConnection, OpenSynapse.App.Runtime.RazerHidLightingSession> _create;
    private readonly Func<RazerHidDeviceConnection, OpenSynapse.App.Runtime.RazerHidLightingSession, bool, CancellationToken, Task<bool>> _restore;
    private readonly Action<string>? _diagnostic;

    internal RazerHidSoftwareLightingOwner(
        Func<RazerHidDeviceConnection, OpenSynapse.App.Runtime.RazerHidLightingSession> create,
        Func<RazerHidDeviceConnection, OpenSynapse.App.Runtime.RazerHidLightingSession, bool, CancellationToken, Task<bool>> restore,
        Action<string>? diagnostic = null)
    {
        _create = create;
        _restore = restore;
        _diagnostic = diagnostic;
    }

    internal OpenSynapse.App.Runtime.RazerHidLightingSession GetOrCreate(RazerHidDeviceConnection connection)
    {
        var retained = _sessions.Values.FirstOrDefault(session => !session.Connection.IsDisconnected &&
            ConnectionMatches(session.Connection, connection));
        if (retained is not null) return retained;
        var created = _create(connection);
        _sessions.Add(connection, created);
        return created;
    }

    internal bool HasRunning(string instanceId) => _sessions.Values.Any(session =>
        !session.Connection.IsDisconnected && StringComparer.OrdinalIgnoreCase.Equals(session.Connection.InstanceId, instanceId) && session.IsRunning);
    internal bool HasAnyRunning => _sessions.Values.Any(session => session.IsRunning);
    internal void RearmSoftwareLighting()
    {
        foreach (var session in _sessions.Values) session.Rearm();
    }

    internal async Task<IReadOnlySet<string>> RestoreAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? instanceIds = null,
        bool requireRestore = false)
    {
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var pending = connections.Where(connection => connection.IsReady && !connection.IsDisconnected &&
            (instanceIds is null || instanceIds.Contains(connection.InstanceId))).ToArray();
        Exception? failure = null;
        foreach (var connection in pending)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var session = GetOrCreate(connection);
            if (session.IsRunning) continue;
            try
            {
                if (!await _restore(connection, session, requireRestore, cancellationToken).ConfigureAwait(true))
                    failed.Add(connection.InstanceId);
            }
            catch (Exception error) { failure ??= error; }
        }
        await PruneAsync(connections, cancellationToken, instanceIds).ConfigureAwait(false);
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        return failed;
    }

    internal async Task PruneAsync(IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken, IReadOnlySet<string>? instanceIds = null)
    {
        foreach (var (connection, session) in _sessions.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (instanceIds is not null && !instanceIds.Contains(connection.InstanceId)) continue;
            if (!connection.IsDisconnected && connections.Any(current => current.IsReady && ConnectionMatches(connection, current))) continue;
            _sessions.Remove(connection);
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    internal async Task StopAllAsync(CancellationToken cancellationToken, bool restore = true,
        IReadOnlySet<string>? instanceIds = null)
    {
        Exception? failure = null;
        foreach (var session in _sessions.Values.ToArray())
        {
            if (instanceIds is not null && !instanceIds.Contains(session.Connection.InstanceId)) continue;
            try { await session.StopAsync(cancellationToken, restore).ConfigureAwait(true); }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                failure ??= error;
                _diagnostic?.Invoke($"{session.Connection.InstanceId}: stop failed: {error.Message}");
            }
        }
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public async ValueTask DisposeAsync()
    {
        var sessions = _sessions.Values.ToArray();
        _sessions.Clear();
        List<Exception> failures = [];
        foreach (var session in sessions)
            try { await session.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { failures.Add(error); }
        if (failures.Count != 0) throw new AggregateException(failures);
    }
}
