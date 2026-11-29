using System.Collections.Concurrent;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly ConcurrentDictionary<string, string> _chromaOutputErrors =
        new(StringComparer.OrdinalIgnoreCase);

    internal Func<string, CancellationToken, Task>? ChromaOutputRetry { get; set; }

    internal int? GetChromaFrameRateLimit(RazerHidDeviceConnection connection) =>
        _getMachineSettings().RazerHidChromaFrameRateLimits.TryGetValue(connection.InstanceId, out var limit)
            ? limit : null;

    internal void UpdateChromaOutputError(string instanceId, string? error)
    {
        if (error is null) _chromaOutputErrors.TryRemove(instanceId, out _);
        else _chromaOutputErrors[instanceId] = error;

        void Refresh()
        {
            var current = _chromaOutputErrors.GetValueOrDefault(instanceId);
            foreach (var row in Devices)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(row.Connection.InstanceId, instanceId))
                    row.Detail?.SetChromaOutputError(current);
            }
            if (StringComparer.OrdinalIgnoreCase.Equals(SelectedDevice?.InstanceId, instanceId))
                SelectedDevice?.SetChromaOutputError(current);
        }

        if (_dispatcherQueue is { HasThreadAccess: false } dispatcher) dispatcher.TryEnqueue(Refresh);
        else Refresh();
    }
}
