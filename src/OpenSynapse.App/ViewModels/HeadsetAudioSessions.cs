using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

// Discovery and power polling share the workspace refresh gate. Lighting and shutdown
// can read the published snapshot from another thread while an old session drains.
internal sealed class HeadsetAudioSessions
{
    private readonly Dictionary<string, (RazerHeadsetAudioConnection Connection, bool? Connected)> _receivers =
        new(StringComparer.OrdinalIgnoreCase);
    private sealed class Snapshot(HeadsetAudioSession[] sessions)
    {
        internal readonly HeadsetAudioSession[] Sessions = sessions;
        internal readonly RazerHeadsetAudioConnection[] Connections = sessions.Select(s => s.ViewModel.Connection).ToArray();
    }
    private volatile Snapshot _active = new([]);

    internal IReadOnlyList<HeadsetAudioSession> Active => _active.Sessions;
    internal IEnumerable<(RazerHeadsetAudioConnection Connection, bool? Connected)> Receivers => _receivers.Values.ToArray();
    internal IReadOnlyList<RazerHeadsetAudioConnection> Connections => _active.Connections;

    internal HeadsetAudioSession? Find(RazerHeadsetAudioConnection connection) =>
        Active.FirstOrDefault(s => s.ViewModel.Connection == connection);

    internal void Add(RazerHeadsetAudioViewModel viewModel) => _active = new([.. Active, new HeadsetAudioSession(viewModel)]);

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
        var session = Active.FirstOrDefault(s => StringComparer.OrdinalIgnoreCase.Equals(s.ViewModel.Connection.DevicePath, path));
        if (session is null) return Task.CompletedTask;
        _active = new(Active.Where(item => item != session).ToArray());
        return session.StopAsync();
    }

    internal Task StopAsync()
    {
        var sessions = Active;
        _active = new([]);
        _receivers.Clear();
        return Task.WhenAll(sessions.Select(session => session.StopAsync()));
    }
}
