using System.Collections.Concurrent;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Core.Lighting;

public sealed record MouseLightingPowerTarget(
    string Id, string OutputId, MouseLightingPowerProfile Policy,
    Func<CancellationToken, Task<byte>> ReadBrightness,
    Func<byte, CancellationToken, Task> WriteBrightness);

/// <summary>Temporarily mutes brightness without replacing the device effect or its saved settings.</summary>
public sealed class MouseLightingPowerRuntime
{
    private sealed class Snapshot(byte brightness)
    {
        internal byte Brightness { get; } = brightness;
        internal bool Applied { get; set; }
    }

    private readonly Dictionary<string, Snapshot> _snapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _suspendedOutputs = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);

    public bool IsSuspended(string outputId) => _suspendedOutputs.ContainsKey(outputId);

    public async Task<bool> UpdateAsync(IReadOnlyList<MouseLightingPowerTarget> targets,
        bool displayAvailable, TimeSpan idle, Action<string, Exception>? onError = null,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var resumed = false;
        try
        {
            var present = targets.Select(target => target.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, snapshot) in _snapshots)
                if (!present.Contains(id)) snapshot.Applied = false;
            foreach (var target in targets)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var off = target.Policy.ShouldTurnOff(displayAvailable, idle);
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(2));
                    var token = timeout.Token;
                    if (off)
                    {
                        _suspendedOutputs[target.OutputId] = 0;
                        if (!_snapshots.TryGetValue(target.Id, out var snapshot))
                        {
                            // Never turn off a channel whose previous brightness cannot be recovered.
                            snapshot = new Snapshot(await target.ReadBrightness(token).ConfigureAwait(false));
                            _snapshots[target.Id] = snapshot;
                        }
                        if (!snapshot.Applied)
                        {
                            await target.WriteBrightness(0, token).ConfigureAwait(false);
                            snapshot.Applied = true;
                        }
                    }
                    else if (_snapshots.TryGetValue(target.Id, out var snapshot))
                    {
                        await target.WriteBrightness(snapshot.Brightness, token).ConfigureAwait(false);
                        _snapshots.Remove(target.Id);
                        resumed = true;
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is IOException or InvalidOperationException or
                    NotSupportedException or OperationCanceledException or UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception)
                {
                    onError?.Invoke(target.Id, error);
                }
            }
            // Keep output blocked until every channel on that output is restored.
            var blocked = targets.Where(target =>
                    target.Policy.ShouldTurnOff(displayAvailable, idle) || _snapshots.ContainsKey(target.Id))
                .Select(target => target.OutputId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var id in _suspendedOutputs.Keys)
                if (!blocked.Contains(id)) _suspendedOutputs.TryRemove(id, out _);
            return resumed;
        }
        finally { _gate.Release(); }
    }
}
