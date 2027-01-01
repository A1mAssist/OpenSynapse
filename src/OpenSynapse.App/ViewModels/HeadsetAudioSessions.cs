using OpenSynapse.Windows.Devices;
using OpenSynapse.App.Runtime;

namespace OpenSynapse.App.ViewModels;

// Discovery, power polling and shutdown share this owner's refresh gate. Lighting
// can read the published snapshot from another thread while an old session drains.
internal sealed class HeadsetAudioSessions
{
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Dictionary<string, (RazerHeadsetAudioConnection Connection, bool? Connected)> _receivers =
        new(StringComparer.OrdinalIgnoreCase);
    private sealed class Snapshot(HeadsetAudioSession[] sessions)
    {
        internal readonly HeadsetAudioSession[] Sessions = sessions;
        internal readonly RazerHeadsetAudioConnection[] Connections = sessions.Select(s => s.Connection).ToArray();
    }
    private volatile Snapshot _active = new([]);

    internal IReadOnlyList<HeadsetAudioSession> Active => _active.Sessions;
    internal IEnumerable<(RazerHeadsetAudioConnection Connection, bool? Connected)> Receivers => _receivers.Values.ToArray();
    internal IReadOnlyList<RazerHeadsetAudioConnection> Connections => _active.Connections;

    internal HeadsetAudioSession? Find(RazerHeadsetAudioConnection connection) =>
        Active.FirstOrDefault(s => s.Connection == connection);

    internal bool Add(RazerHeadsetAudioConnection connection, HeadsetAudioRuntime runtime)
    {
        if (_lifetime.IsCancellationRequested) return false;
        _active = new([.. Active, new HeadsetAudioSession(connection, runtime)]);
        return true;
    }

    internal async Task RunAsync(Func<CancellationToken, Task> refresh, CancellationToken token, bool wait)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
        try
        {
            if (wait) await _refreshGate.WaitAsync(linked.Token);
            else if (!await _refreshGate.WaitAsync(0, linked.Token)) return;
            try
            {
                linked.Token.ThrowIfCancellationRequested();
                await refresh(linked.Token);
            }
            finally { _refreshGate.Release(); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested && !token.IsCancellationRequested) { }
    }

    internal IEnumerable<RazerHeadsetAudioConnection> MissingFrom(IReadOnlyList<RazerHeadsetAudioConnection> connections)
    {
        var paths = connections.Select(c => c.DevicePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in _receivers.Keys.Where(path => !paths.Contains(path)).ToArray()) _receivers.Remove(path);
        return Connections.Where(c => !paths.Contains(c.DevicePath));
    }

    internal bool? RecordPower(RazerHeadsetAudioConnection connection, bool? connected)
    {
        var path = connection.DevicePath;
        if (!connection.HasControlInterface || !connection.SupportsWirelessPowerSignal)
        {
            _receivers.Remove(path);
            return null;
        }
        // An unreadable receiver is not evidence of a wake or a power-off.
        if (connected is null && _receivers.TryGetValue(path, out var previous) && previous.Connection == connection)
            return previous.Connected;
        _receivers[path] = (connection, connected);
        return connected;
    }

    internal Task RemoveAsync(string path)
    {
        var session = Active.FirstOrDefault(s => StringComparer.OrdinalIgnoreCase.Equals(s.Connection.DevicePath, path));
        if (session is null) return Task.CompletedTask;
        _active = new(Active.Where(item => item != session).ToArray());
        return session.StopAsync();
    }

    internal async Task StopAsync()
    {
        _lifetime.Cancel();
        foreach (var session in Active) session.CancelOperations();
        await _refreshGate.WaitAsync();
        try
        {
            var sessions = Active;
            _active = new([]);
            _receivers.Clear();
            await Task.WhenAll(sessions.Select(session => session.StopAsync()));
        }
        finally { _refreshGate.Release(); }
    }
}
