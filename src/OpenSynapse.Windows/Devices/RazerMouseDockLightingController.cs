using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal enum RazerMouseDockLightingMode
{
    Independent,
    Battery,
    FollowMouse,
}

internal enum RazerMouseDockApplyOutcome
{
    Independent,
    Applied,
    WaitingForMouse,
    UnsupportedEffect,
}

/// <summary>
/// Runs the two software features of Mouse Dock Chroma (007E): a battery gauge
/// driven by the mouse's existing polling, and a follower of the last mouse effect
/// actually written. It never runs a periodic writer; reads and lighting changes
/// only publish new desired states.
/// </summary>
internal sealed class RazerMouseDockLightingController : IAsyncDisposable
{
    private const ushort DockProductId = 0x007E;
    private const ushort ViperUltimateWired = 0x007A;
    private const ushort ViperUltimateWireless = 0x007B;
    private const string ModeParameter = "mouseDockMode";

    private sealed record MouseLighting(RazerHidDeviceConnection Connection, RazerHidLightingSettings Settings);
    private sealed record BatteryReading(RazerHidDeviceConnection Connection, int Percent, bool? Charging);

    private sealed class DockState
    {
        internal required RazerHidDeviceConnection Connection { get; init; }
        internal required RazerMouseDockLightingMode Mode { get; init; }
        internal required bool LightingEnabled { get; init; }
        internal bool Suspended { get; set; }
        internal RazerHidLightingSettings? LastApplied { get; set; }
    }

    private readonly RazerHidDeviceService _service;
    private readonly Func<IReadOnlyList<RazerHidDeviceConnection>> _connections;
    private readonly Action<string>? _diagnostic;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly Dictionary<string, DockState> _docks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, MouseLighting> _mouseLighting = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, BatteryReading> _batteries = new(StringComparer.OrdinalIgnoreCase);
    private readonly CancellationTokenSource _lifetime = new();
    private readonly AsyncLocal<bool> _controllerWrite = new();
    private readonly object _scheduleGate = new();
    private Task _pendingReconcile = Task.CompletedTask;
    private int _disposed;

    internal RazerMouseDockLightingController(
        RazerHidDeviceService service,
        Func<IReadOnlyList<RazerHidDeviceConnection>> connections,
        Action<string>? diagnostic = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _connections = connections ?? throw new ArgumentNullException(nameof(connections));
        _diagnostic = diagnostic;
        _service.LightingEffectApplied += OnLightingEffectApplied;
    }

    internal static bool IsDock(RazerHidDeviceConnection connection) =>
        connection.Definition.ProductId == DockProductId &&
        connection.Definition.Category == DeviceCategory.Accessory;

    internal static bool IsSourceMouse(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Mouse &&
        connection.Definition.ProductId is ViperUltimateWired or ViperUltimateWireless;

    private static bool CanAutomate(RazerHidDeviceConnection connection)
    {
        if (!IsDock(connection) || !connection.IsReady)
            return false;
        return connection.LightingZones.TryGetValue(connection.Definition.DefaultLedZone, out var zone) &&
            zone.LightingEffects.Contains(RazerHidLightingEffect.Static) &&
            zone.LightingEffects.Contains(RazerHidLightingEffect.Off) &&
            connection.Capabilities.Contains(RazerHidBackendCapability.LightingEffectWrite);
    }

    internal static RazerMouseDockLightingMode GetMode(LightingProfile? profile)
    {
        if (profile?.Parameters is null || !profile.Parameters.TryGetValue(ModeParameter, out var raw) ||
            !Enum.TryParse<RazerMouseDockLightingMode>(raw, ignoreCase: true, out var mode) ||
            !Enum.IsDefined(mode))
            return RazerMouseDockLightingMode.Independent;
        return mode;
    }

    internal static bool IsAutomatedProfile(LightingProfile? profile) =>
        GetMode(profile) != RazerMouseDockLightingMode.Independent;

    /// <summary>
    /// Three glanceable bands. Colour carries the remaining charge; breathing
    /// adds the charging state without taking a colour away from the gauge.
    /// </summary>
    internal static RazerHidLightingSettings CreateBatterySettings(int percent, bool? charging)
    {
        var level = Math.Clamp(percent, 0, 100);
        var color = level <= 20
            ? new RazerHidColor(0xF1, 0x3F, 0x3F)
            : level <= 50
                ? new RazerHidColor(0xF5, 0xA6, 0x23)
                : new RazerHidColor(0x31, 0xC8, 0x70);
        return new RazerHidLightingSettings(
            charging == true ? RazerHidLightingEffect.BreathingSingle : RazerHidLightingEffect.Static,
            Primary: color);
    }

    private static RazerHidLightingSettings Mirror(
        RazerHidDeviceConnection dock,
        RazerHidLightingSettings source)
    {
        var zone = dock.Definition.DefaultLedZone;
        var supported = dock.LightingZones.GetValueOrDefault(zone)?.LightingEffects;
        if (source.Effect is RazerHidLightingEffect.Off or RazerHidLightingEffect.Custom ||
            IsSoftwareOnly(source.Effect) || supported is null)
            return new RazerHidLightingSettings(RazerHidLightingEffect.Off, Zone: zone);
        var effect = supported.Contains(source.Effect)
            ? source.Effect
            : ((source.Effect is RazerHidLightingEffect.BreathingRandom or
                RazerHidLightingEffect.BreathingDual or RazerHidLightingEffect.BreathingTriple) &&
                supported.Contains(RazerHidLightingEffect.BreathingSingle))
                ? RazerHidLightingEffect.BreathingSingle
                : supported.Contains(RazerHidLightingEffect.Static)
                    ? RazerHidLightingEffect.Static
                    : RazerHidLightingEffect.Off;
        // Keep dock brightness under the dock's own slider.
        return new RazerHidLightingSettings(
            effect,
            source.Speed,
            source.Direction,
            source.Primary,
            source.Secondary,
            Zone: zone,
            Tertiary: source.Tertiary);
    }

    private static bool IsSoftwareOnly(RazerHidLightingEffect effect) =>
        RazerHidLightingEffects.IsSoftware(effect);

    internal async Task<RazerMouseDockApplyOutcome> ApplyDockProfileAsync(
        RazerHidDeviceConnection connection,
        LightingProfile profile,
        bool lightingEnabled,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(profile);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var mode = GetMode(profile);
        if (mode == RazerMouseDockLightingMode.Independent)
        {
            await ReleaseDockAsync(connection, cancellationToken).ConfigureAwait(false);
            return RazerMouseDockApplyOutcome.Independent;
        }
        if (!CanAutomate(connection))
            throw new NotSupportedException("This dock does not expose the lighting controls required for its battery or mouse-sync modes.");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = new DockState
            {
                Connection = connection,
                Mode = mode,
                LightingEnabled = lightingEnabled,
                Suspended = false,
            };
            lock (_stateGate)
                _docks[connection.InstanceId] = state;
            if (!lightingEnabled || LightingHardwareControlPolicy.IsDisabled)
                return mode == RazerMouseDockLightingMode.Battery
                    ? RazerMouseDockApplyOutcome.WaitingForMouse
                    : RazerMouseDockApplyOutcome.Applied;
            return await ApplyDesiredLockedAsync(state, force: true, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Called when the dock card switches back to independent lighting or turns lighting off.</summary>
    internal void ForgetDock(RazerHidDeviceConnection connection)
    {
        if (!IsDock(connection))
            return;
        lock (_stateGate)
            RemoveDockLocked(connection);
    }

    /// <summary>Waits for an in-flight automated write before another owner changes the dock.</summary>
    internal async Task ReleaseDockAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        if (!IsDock(connection) || Volatile.Read(ref _disposed) != 0)
            return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_stateGate)
                RemoveDockLocked(connection);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void RemoveDockLocked(RazerHidDeviceConnection connection)
    {
        if (_docks.TryGetValue(connection.InstanceId, out var state) &&
            (connection.DevicePath is null ||
             StringComparer.OrdinalIgnoreCase.Equals(state.Connection.DevicePath, connection.DevicePath)))
            _docks.Remove(connection.InstanceId);
    }

    internal void UpdateMouseBattery(RazerHidDeviceConnection connection, int? percent, bool? charging)
    {
        if (!IsSourceMouse(connection))
            return;
        var changed = false;
        lock (_stateGate)
        {
            if (!connection.IsReady || percent is not { } value || value is < 0 or > 100)
                changed = _batteries.Remove(connection.InstanceId);
            else
            {
                var next = new BatteryReading(connection, value, charging);
                if (!_batteries.TryGetValue(connection.InstanceId, out var previous) || previous != next)
                {
                    _batteries[connection.InstanceId] = next;
                    changed = true;
                }
            }
        }
        if (changed)
            ScheduleReconcile();
    }

    internal void UpdateConnections()
    {
        var live = _connections();
        lock (_stateGate)
        {
            foreach (var (id, mouse) in _mouseLighting.ToArray())
            {
                if (!live.Any(connection => connection.IsReady && IsSourceMouse(connection) &&
                    connection.IsSameEndpoint(mouse.Connection) &&
                    StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, id)))
                    _mouseLighting.Remove(id);
            }
            foreach (var (id, reading) in _batteries.ToArray())
            {
                if (!live.Any(connection => connection.IsReady && IsSourceMouse(connection) &&
                    connection.IsSameEndpoint(reading.Connection) &&
                    StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, id)))
                    _batteries.Remove(id);
            }
            foreach (var (id, dock) in _docks.ToArray())
            {
                if (!live.Any(connection => connection.IsReady && IsDock(connection) &&
                    StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, id) &&
                    connection.IsSameEndpoint(dock.Connection)))
                    _docks.Remove(id);
            }
        }
        ScheduleReconcile();
    }

    internal async Task SuspendAsync(
        IReadOnlyCollection<string>? instanceIds,
        CancellationToken cancellationToken = default)
    {
        if (Volatile.Read(ref _disposed) != 0) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var ids = instanceIds?.ToHashSet(StringComparer.OrdinalIgnoreCase);
            lock (_stateGate)
            {
                foreach (var (id, state) in _docks)
                {
                    if (ids is null || ids.Contains(id))
                        state.Suspended = true;
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private void OnLightingEffectApplied(RazerHidDeviceConnection connection, RazerHidLightingSettings settings)
    {
        if (Volatile.Read(ref _disposed) != 0)
            return;
        if (IsDock(connection))
        {
            // A normal lighting apply on the dock supersedes these modes. Writes made
            // by this controller, including its own Off fallback, are not external.
            if (!_controllerWrite.Value)
                ForgetDock(connection);
            return;
        }
        if (!IsSourceMouse(connection) || !connection.IsReady)
            return;
        lock (_stateGate)
            _mouseLighting[connection.InstanceId] = new MouseLighting(connection, settings);
        ScheduleReconcile();
    }

    private void ScheduleReconcile()
    {
        lock (_scheduleGate)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            _pendingReconcile = ReconcileAfterAsync(_pendingReconcile);
        }
    }

    private async Task ReconcileAfterAsync(Task previous)
    {
        await previous.ConfigureAwait(false);
        // Leave the caller's context (often the UI thread or a mouse write event).
        await Task.Delay(1).ConfigureAwait(false);
        if (Volatile.Read(ref _disposed) != 0) return;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            await _gate.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                DockState[] docks;
                lock (_stateGate)
                    docks = _docks.Values.ToArray();
                foreach (var dock in docks)
                    await ApplyDesiredLockedAsync(dock, force: false, timeout.Token).ConfigureAwait(false);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"dock lighting refresh failed: {exception.Message}");
        }
    }

    internal Task FlushAsync()
    {
        lock (_scheduleGate)
            return _pendingReconcile;
    }

    private async Task<RazerMouseDockApplyOutcome> ApplyDesiredLockedAsync(
        DockState state,
        bool force,
        CancellationToken cancellationToken)
    {
        if (state.Suspended || !state.LightingEnabled || LightingHardwareControlPolicy.IsDisabled)
            return RazerMouseDockApplyOutcome.Applied;
        lock (_stateGate)
        {
            if (!_docks.TryGetValue(state.Connection.InstanceId, out var registered) ||
                !ReferenceEquals(registered, state))
                return RazerMouseDockApplyOutcome.Independent;
        }
        if (!_connections().Any(connection => connection.IsReady && connection.IsSameEndpoint(state.Connection)))
            return state.Mode == RazerMouseDockLightingMode.Battery
                ? RazerMouseDockApplyOutcome.WaitingForMouse
                : RazerMouseDockApplyOutcome.Applied;

        var (desired, outcome) = ResolveDesired(state);
        if (!force && state.LastApplied == desired)
            return outcome;
        _controllerWrite.Value = true;
        try
        {
            await _service.SetLightingAsync(state.Connection, desired, cancellationToken).ConfigureAwait(false);
            state.LastApplied = desired;
        }
        finally
        {
            _controllerWrite.Value = false;
        }
        return outcome;
    }

    private (RazerHidLightingSettings Settings, RazerMouseDockApplyOutcome Outcome) ResolveDesired(DockState dock)
    {
        var off = new RazerHidLightingSettings(
            RazerHidLightingEffect.Off, Zone: dock.Connection.Definition.DefaultLedZone);
        var source = _connections().FirstOrDefault(connection =>
            connection.IsReady && IsSourceMouse(connection));
        if (source is null)
            return (off, RazerMouseDockApplyOutcome.WaitingForMouse);

        if (dock.Mode == RazerMouseDockLightingMode.Battery)
        {
            BatteryReading? battery;
            lock (_stateGate)
                _batteries.TryGetValue(source.InstanceId, out battery);
            return battery is null
                ? (off, RazerMouseDockApplyOutcome.WaitingForMouse)
                : (CreateBatterySettings(battery.Percent, battery.Charging) with
                {
                    Zone = dock.Connection.Definition.DefaultLedZone,
                }, RazerMouseDockApplyOutcome.Applied);
        }

        MouseLighting? lighting;
        lock (_stateGate)
            _mouseLighting.TryGetValue(source.InstanceId, out lighting);
        if (lighting is null)
            return (off, RazerMouseDockApplyOutcome.WaitingForMouse);
        var effect = lighting.Settings.Effect;
        if (effect is RazerHidLightingEffect.Off or RazerHidLightingEffect.Custom)
            return (off, RazerMouseDockApplyOutcome.Applied);
        if (IsSoftwareOnly(effect))
            return (off, RazerMouseDockApplyOutcome.UnsupportedEffect);
        var mirrored = Mirror(dock.Connection, lighting.Settings);
        return mirrored.Effect == RazerHidLightingEffect.Off && effect != RazerHidLightingEffect.Off
            ? (mirrored, RazerMouseDockApplyOutcome.UnsupportedEffect)
            : (mirrored, RazerMouseDockApplyOutcome.Applied);
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;
        _service.LightingEffectApplied -= OnLightingEffectApplied;
        _lifetime.Cancel();
        Task pending;
        lock (_scheduleGate)
            pending = _pendingReconcile;
        try
        {
            await pending.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_stateGate)
            {
                _docks.Clear();
                _mouseLighting.Clear();
                _batteries.Clear();
            }
        }
        finally
        {
            _gate.Release();
        }
        _lifetime.Dispose();
    }
}
