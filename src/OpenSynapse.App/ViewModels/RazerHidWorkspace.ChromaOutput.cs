using System.Collections.Concurrent;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly ConcurrentDictionary<string, string> _chromaOutputErrors =
        new(StringComparer.OrdinalIgnoreCase);

    internal Func<string, CancellationToken, Task>? ChromaOutputRetry { get; set; }

    internal async Task<bool> UseStudioBaselineAsync(RazerHidDeviceConnection connection)
    {
        // Frame-only keyboard endpoints have their own card and no generic HID zones.
        if (connection.LightingZones.Count == 0) return false;
        var useBaseline = false;
        await RunOnDispatcherAsync(() =>
        {
            useBaseline = _displayLightingAvailable && IsLightingEnabled(connection) && !IsSoftwareLightingRunning(connection) &&
                !RazerPeripheralFirmwareMaintenance.IsMaintained(connection.Definition.ProductId, connection.InstanceId) &&
                connection.LightingZones.Keys.All(zone =>
                {
                    var profile = ResolveLightingProfile(connection, zone);
                    return string.IsNullOrWhiteSpace(profile?.Effect) && !IsLightingProfileDisabled(profile) &&
                        ParseBrightness(profile) != 0 && !RazerMouseDockLightingController.IsAutomatedProfile(profile);
                });
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        return useBaseline;
    }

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
