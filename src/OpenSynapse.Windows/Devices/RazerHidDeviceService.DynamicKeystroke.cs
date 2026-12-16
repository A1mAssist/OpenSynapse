using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _dynamicKeystrokeGates =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, RazerDynamicKeystrokeSession> _dynamicKeystrokeSessions =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _dynamicKeystrokeLifecycleGate = new(1, 1);

    public bool SupportsDynamicKeystroke(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Keyboard &&
        connection.Definition.ProductId == RazerDynamicKeystrokeConfiguration.SupportedProductId;

    public async Task ApplyDynamicKeystrokeAsync(
        RazerHidDeviceConnection connection,
        RazerDynamicKeystrokeConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(configuration);
        RequireReady(connection);
        if (!SupportsDynamicKeystroke(connection))
        {
            throw new NotSupportedException(
                "Dynamic keystroke playback is enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        if (HostMappingsPaused)
        {
            throw new InvalidOperationException("Device I/O is paused for system idle.");
        }
        var normalized = configuration.NormalizeAndValidate(connection.Definition.ProductId);
        var gate = _dynamicKeystrokeGates.GetOrAdd(
            connection.InstanceId, static _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyDynamicKeystrokeCoreAsync(connection, normalized, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task ApplyDynamicKeystrokeCoreAsync(
        RazerHidDeviceConnection connection,
        RazerDynamicKeystrokeConfiguration configuration,
        CancellationToken cancellationToken)
    {
        await _dynamicKeystrokeLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (HostMappingsPaused)
            {
                throw new InvalidOperationException("Device I/O is paused for system idle.");
            }
            await ApplyDynamicKeystrokeLockedAsync(connection, configuration, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _dynamicKeystrokeLifecycleGate.Release();
        }
    }

    private async Task ApplyDynamicKeystrokeLockedAsync(
        RazerHidDeviceConnection connection,
        RazerDynamicKeystrokeConfiguration configuration,
        CancellationToken cancellationToken)
    {
        _dynamicKeystrokeSessions.TryGetValue(connection.InstanceId, out var existing);
        if (existing is not null && existing.Completion.IsCompleted)
        {
            if (_dynamicKeystrokeSessions.TryRemove(
                KeyValuePair.Create(connection.InstanceId, existing)))
            {
                try { await existing.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"dynamic keystroke session cleanup failed: {exception.Message}");
                }
            }
            existing = null;
        }

        var interruptProfileId = await ResolveActiveProfileIdAsync(
            connection, cancellationToken).ConfigureAwait(false);
        var previousInterrupts = await GetDynamicKeystrokeInterruptsAsync(
            connection, interruptProfileId, cancellationToken).ConfigureAwait(false);
        // Host playback is the only thing that consumes the interrupt rules, so a
        // configuration without active bindings must turn the hardware rules off
        // instead of leaving a stale "enabled" behind when the feature is switched off.
        var hostPlaybackActive = configuration.HasActiveBindings;
        var requestedInterrupts = new RazerDynamicKeystrokeInterruptsRequest(
            hostPlaybackActive && configuration.InterruptsEnabled,
            (RazerDynamicKeystrokeInterruptMode)(byte)configuration.InterruptMode,
            configuration.InterruptMode == DynamicKeystrokeInterruptMode.Dedicated
                ? configuration.InterruptKeyIds
                : []);
        var previousSessionConfiguration = existing?.Configuration;
        RazerDynamicKeystrokeSession? startedSession = null;
        try
        {
            if (!SameInterrupts(previousInterrupts, requestedInterrupts))
            {
                await SetDynamicKeystrokeInterruptsAsync(
                    connection,
                    interruptProfileId,
                    requestedInterrupts.Enabled,
                    requestedInterrupts.Mode,
                    requestedInterrupts.KeyIds,
                    cancellationToken).ConfigureAwait(false);
                var readback = await GetDynamicKeystrokeInterruptsAsync(
                    connection, interruptProfileId, cancellationToken).ConfigureAwait(false);
                if (!SameInterrupts(readback, requestedInterrupts))
                {
                    throw new InvalidDataException(
                        "Dynamic keystroke interrupt settings did not match the requested state.");
                }
            }

            if (!hostPlaybackActive)
            {
                if (existing is not null)
                {
                    _dynamicKeystrokeSessions.TryRemove(
                        KeyValuePair.Create(connection.InstanceId, existing));
                    await existing.DisposeAsync().ConfigureAwait(false);
                    existing = null;
                }
                return;
            }

            if (existing is not null)
            {
                if (string.Equals(
                    existing.Configuration.Serialize(),
                    configuration.Serialize(),
                    StringComparison.Ordinal))
                {
                    return;
                }
                await existing.ReplaceConfigurationAsync(configuration, cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            var session = await RazerDynamicKeystrokeSession.StartAsync(
                connection, configuration,
                message => WriteDiagnostic(connection.Definition.ProductId, message),
                cancellationToken).ConfigureAwait(false);
            if (HostMappingsPaused)
            {
                await session.DisposeAsync().ConfigureAwait(false);
                throw new InvalidOperationException("Device I/O is paused for system idle.");
            }
            _dynamicKeystrokeSessions[connection.InstanceId] = session;
            startedSession = session;
        }
        catch
        {
            // Avoid leaving a partially-applied hardware interrupt or host
            // session behind when a later step fails.
            try
            {
                if (!SameInterrupts(previousInterrupts, requestedInterrupts))
                {
                    await SetDynamicKeystrokeInterruptsAsync(
                        connection, interruptProfileId, previousInterrupts.Enabled,
                        previousInterrupts.Mode, previousInterrupts.KeyIds,
                        CancellationToken.None).ConfigureAwait(false);
                }
                if (startedSession is not null)
                {
                    _dynamicKeystrokeSessions.TryRemove(
                        KeyValuePair.Create(connection.InstanceId, startedSession));
                    await startedSession.DisposeAsync().ConfigureAwait(false);
                }
                else if (existing is not null && previousSessionConfiguration is not null)
                {
                    await existing.ReplaceConfigurationAsync(
                        previousSessionConfiguration, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception rollback)
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"dynamic keystroke rollback failed: {rollback.Message}");
            }
            throw;
        }
    }

    internal async Task<bool> PauseDynamicKeystrokeAsync(CancellationToken cancellationToken = default)
    {
        var succeeded = true;
        await _dynamicKeystrokeLifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var pair in _dynamicKeystrokeSessions.ToArray())
            {
                if (!_dynamicKeystrokeSessions.TryRemove(pair.Key, out var session)) continue;
                try { await session.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    succeeded = false;
                    WriteDiagnostic(pair.Value.Configuration.ProductId,
                        $"dynamic keystroke suspend cleanup: {exception.Message}");
                }
            }
        }
        finally
        {
            _dynamicKeystrokeLifecycleGate.Release();
        }
        return succeeded;
    }

    public async Task StopDynamicKeystrokeAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        if (!SupportsDynamicKeystroke(connection)) return;
        if (_dynamicKeystrokeSessions.TryRemove(connection.InstanceId, out var session))
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static bool SameInterrupts(
        RazerDynamicKeystrokeInterruptSettings current,
        RazerDynamicKeystrokeInterruptsRequest requested) =>
        current.Enabled == requested.Enabled &&
        current.Mode == requested.Mode &&
        (requested.Mode == RazerDynamicKeystrokeInterruptMode.Any ||
            current.KeyIds.SequenceEqual(requested.KeyIds));

    private sealed record RazerDynamicKeystrokeInterruptsRequest(
        bool Enabled,
        RazerDynamicKeystrokeInterruptMode Mode,
        IReadOnlyList<byte> KeyIds);
}
