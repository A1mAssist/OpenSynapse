using System.Collections.Concurrent;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// Only 0266 has this depth-report dialect. Other keyboards keep their firmware mappings.
internal sealed class RazerAnalogHostSessions(RazerHidDeviceService service, IMacroInputSink? fallback)
{
    private sealed record AnalogHost(RazerHidDeviceConnection Device, KeyboardProfileSettings Profile, string Settings,
        RazerDynamicKeystrokeInput Input, RazerAnalogHostRuntime Runtime, BladeRecoveryClient Recovery);

    private readonly ConcurrentDictionary<string, AnalogHost> _sessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile bool _stopped;
    internal Func<MacroInput, bool, bool, bool>? OnInput { get; set; }
    internal Func<RazerHidDeviceConnection, KeyboardProfileSettings?>? ResolveProfile { get; set; }

    internal static bool IsEnabled(KeyboardProfileSettings? profile) =>
        profile?.ButtonMappings?.Any(row => row.AnalogHost.GetValueOrDefault() != default) == true;

    internal KeyboardProfileSettings? Active(RazerHidDeviceConnection device) =>
        device.Definition.ProductId == RazerAnalogHostOptions.ProductId &&
        _sessions.TryGetValue(device.InstanceId, out var current) && current.Device.IsSameEndpoint(device)
            ? current.Profile : null;

    internal Task SwitchSlotAsync(RazerHidDeviceConnection device, byte slot, CancellationToken token) =>
        service.RunExclusiveAsync(device, async ct =>
        {
            var previous = Active(device);
            if (previous is not null) await ApplyAsync(device, null, ct);
            try { await service.SelectOnboardSlotAsync(device, slot, ct); }
            catch
            {
                if (previous is not null) await ApplyAsync(device, previous, CancellationToken.None, restoring: true);
                throw;
            }
            await ApplyAsync(device, ResolveProfile?.Invoke(device), ct, restoring: true);
        }, token);

    internal async Task SyncAsync(IReadOnlyList<RazerHidDeviceConnection> devices, CancellationToken token)
    {
        await StopMissingAsync(devices).ConfigureAwait(true);
        foreach (var device in devices.Where(d => d.IsReady && d.Definition.ProductId == RazerAnalogHostOptions.ProductId))
        {
            try { await ApplyAsync(device, ResolveProfile?.Invoke(device), token, restoring: true); }
            catch (Exception error) when (error is not OperationCanceledException || !token.IsCancellationRequested)
            {
                service.WriteDiagnostic(device.Definition.ProductId, $"Analog input unavailable: {error.Message}");
            }
        }
    }

    internal Task ApplyAsync(RazerHidDeviceConnection device, KeyboardProfileSettings? profile,
        CancellationToken token, bool restoring = false)
    {
        if (device.Definition.ProductId != RazerAnalogHostOptions.ProductId) return Task.CompletedTask;
        return service.RunExclusiveAsync(device, ct => ApplyLockedAsync(device, profile, ct, restoring), token);
    }

    private async Task ApplyLockedAsync(RazerHidDeviceConnection device, KeyboardProfileSettings? profile,
        CancellationToken token, bool restoring)
    {
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            _sessions.TryGetValue(device.InstanceId, out var current);
            var enabled = IsEnabled(profile);
            if (!enabled || service.HostMappingsPaused || _stopped)
            {
                if (current is not null) await StopAsync(current).ConfigureAwait(false);
                if (enabled && !restoring) throw new InvalidOperationException("Keyboard input is paused.");
                return;
            }
            var slot = profile!.MappingOnboardProfileId;
            var mappings = profile.ButtonMappings!;
            var settings = JsonSerializer.Serialize(mappings);
            if (current is not null && current.Profile.MappingOnboardProfileId == slot &&
                current.Settings == settings && current.Device.IsSameEndpoint(device) &&
                !current.Input.Completion.IsCompleted && !current.Recovery.Completion.IsCompleted &&
                !current.Runtime.Completion.IsCompleted) return;
            if (current is not null) await StopAsync(current).ConfigureAwait(false);
            if (RazerHidDeviceService.SupportsKeyboardMappingSlots(device) &&
                (slot is not (> 0 and <= byte.MaxValue) ||
                 await service.GetActiveOnboardProfileIdAsync(device, token).ConfigureAwait(false) != slot))
            {
                if (restoring) return;
                throw new InvalidOperationException("Select the keyboard profile that owns these analog keys.");
            }

            var snapshot = new KeyboardProfileSettings
            {
                MappingOnboardProfileId = slot,
                ButtonMappings = mappings.Select(row => row.Clone()).ToList(),
            };
            var recoveryPath = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.RecoveryHost.exe");
            if (!File.Exists(recoveryPath))
                throw new RazerKeypadMappingUnavailableException(RazerKeypadMappingUnavailableReason.RecoveryMissing,
                    "RecoveryHost is required to restore keyboard input if the app exits unexpectedly.");
            void Log(string message) => service.WriteDiagnostic(device.Definition.ProductId, message);
            BladeRecoveryClient? recovery = null;
            var runtime = new RazerAnalogHostRuntime(device.InstanceId, snapshot.ButtonMappings,
                fallback ?? new WindowsMacroInputSink(),
                held => recovery!.UpdateSyntheticKeys(held.Select(RazerKeypadMappingSession.ToRecoveryKey).ToArray()),
                OnInput);
            RazerDynamicKeystrokeInput? input = null;
            try
            {
                input = await RazerDynamicKeystrokeInput.OpenAnalogV1Async(device, Log, token).ConfigureAwait(false);
                var marker = "analog-" + string.Concat(device.InstanceId.Select(ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_')) + ".json";
                recovery = await BladeRecoveryClient.StartAsync(recoveryPath, AppDataPaths.Combine(marker),
                    device.DevicePath!, string.Empty, [], TimeSpan.FromSeconds(5), token, beforeArming: async ct =>
                    {
                        if (await service.ReadMappingDeviceModeAsync(device, ct).ConfigureAwait(false) != RazerHidStandardProtocol.NormalDeviceMode)
                            throw new InvalidOperationException("The keyboard is already in use by another driver-mode session.");
                    }).ConfigureAwait(false);
                if (recovery.Completion.IsCompleted || service.HostMappingsPaused || _stopped ||
                    !await service.SetMappingDeviceModeAsync(device, RazerHidStandardProtocol.DriverDeviceMode, token).ConfigureAwait(false))
                    throw new IOException("Could not enable keyboard depth input.");
                input.Start(RazerAnalogDepthReport.AnalogV1ReportId, runtime.ProcessAsync, runtime.ReleaseAsync, Log);
                var host = new AnalogHost(device, snapshot, settings, input, runtime, recovery);
                _sessions[device.InstanceId] = host;
                _ = WatchAsync(host);
            }
            catch
            {
                if (recovery != null)
                    await StopAsync(new(device, snapshot, settings, input!, runtime, recovery)).ConfigureAwait(false);
                else
                {
                    if (input != null) await input.DisposeAsync().ConfigureAwait(false);
                    await runtime.DisposeAsync().ConfigureAwait(false);
                }
                throw;
            }
        }
        finally { _gate.Release(); }
    }

    private async Task WatchAsync(AnalogHost host)
    {
        var stopped = await Task.WhenAny(host.Input.Completion, host.Recovery.Completion, host.Runtime.Completion)
            .ConfigureAwait(false);
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_sessions.TryGetValue(host.Device.InstanceId, out var active) && ReferenceEquals(active, host))
            {
                service.WriteDiagnostic(host.Device.Definition.ProductId,
                    $"Analog input stopped unexpectedly; restoring normal mode. {stopped.Exception?.GetBaseException().Message}");
                await StopAsync(host).ConfigureAwait(false);
            }
        }
        catch (Exception error) { service.WriteDiagnostic(host.Device.Definition.ProductId, $"Analog recovery failed: {error.Message}"); }
        finally { _gate.Release(); }
    }

    private async Task StopAsync(AnalogHost host)
    {
        _sessions.TryRemove(host.Device.InstanceId, out _);
        await using var recovery = host.Recovery;
        try
        {
            try { await host.Input.DisposeAsync().ConfigureAwait(false); }
            catch (Exception error) { service.WriteDiagnostic(host.Device.Definition.ProductId, $"Analog input stopped: {error.Message}"); }
            await host.Runtime.DisposeAsync().ConfigureAwait(false);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            if (!await service.TryRestoreNormalModeAsync(host.Device, true, timeout.Token).ConfigureAwait(false))
                throw new IOException("Could not restore normal keyboard mode.");
        }
        catch (Exception error)
        {
            service.WriteDiagnostic(host.Device.Definition.ProductId, $"Handing analog recovery to RecoveryHost: {error.Message}");
            await recovery.RecoverAndShutdownAsync().ConfigureAwait(false);
            return;
        }
        await recovery.CompleteNormalShutdownAsync().ConfigureAwait(false);
    }

    internal Task<bool> PauseAsync() => StopMissingAsync([]);

    internal async Task ShutdownAsync()
    {
        _stopped = true;
        await PauseAsync().ConfigureAwait(false);
        ResolveProfile = null;
        OnInput = null;
    }

    private async Task<bool> StopMissingAsync(IReadOnlyList<RazerHidDeviceConnection> devices)
    {
        var success = true;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var host in _sessions.Values)
            {
                if (devices.Any(item => item.IsReady && item.IsSameEndpoint(host.Device))) continue;
                try { await StopAsync(host).ConfigureAwait(false); }
                catch (Exception error)
                {
                    success = false;
                    service.WriteDiagnostic(host.Device.Definition.ProductId, $"Analog suspend failed: {error.Message}");
                }
            }
        }
        finally { _gate.Release(); }
        return success;
    }
}
