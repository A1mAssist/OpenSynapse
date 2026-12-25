using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly SemaphoreSlim _keypadGate = new(1, 1);
    private readonly Dictionary<string, RazerKeypadMappingSession> _keypadSessions = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _keypadKeymapCacheGate = new();
    private readonly Dictionary<string, RazerKeypadKeymapSet> _keypadKeymapCache =
        new(StringComparer.OrdinalIgnoreCase);
    private bool _keypadStopped;
    private int _hostMappingsPaused;
    private readonly object _profileMappingReplacementGate = new();
    private readonly Dictionary<string, int> _profileMappingReplacements =
        new(StringComparer.OrdinalIgnoreCase);
    internal bool HostMappingsPaused => Volatile.Read(ref _hostMappingsPaused) != 0;
    internal void SetHostMappingsPaused(bool paused) =>
        Volatile.Write(ref _hostMappingsPaused, paused ? 1 : 0);

    public event Action<MacroInput, bool, bool>? HostMappingInput;

    internal void RaiseHostMappingInput(MacroInput input, bool isDown, bool layer) =>
        HostMappingInput?.Invoke(input, isDown, layer);
    internal Func<RazerHidDeviceConnection, IReadOnlyList<ButtonMappingProfile>>? KeypadMappingProfileResolver { get; set; }
    internal Func<RazerHidDeviceConnection, RazerKeypadKeymapSet?>? KeypadKeymapProfileResolver { get; set; }
    internal event Action<RazerHidDeviceConnection, RazerKeypadKeymapSet>? KeypadKeymapsChanged;
    internal Func<RazerHidDeviceConnection, IReadOnlyList<RazerHidButtonAssignment>, CancellationToken,
        Task<RazerKeypadMappingSession>>? KeypadSessionFactory { get; set; }

    internal static bool UsesHostKeypadMapping(RazerHidDeviceConnection connection) =>
        RazerKeypadInputCatalog.UsesHostMapping(connection.Definition.ProductId);

    private static void ValidateKeypadFirmwareInput(RazerHidDeviceConnection connection, byte buttonId, byte mode)
    {
        if (connection.Definition.ProductId != 0x02EB) return;
        if (!RazerKeypadKeyCatalog.TartarusV2ProMappingIds.Contains(buttonId))
            throw new NotSupportedException($"Keypad input 0x{buttonId:X2} has no editable firmware assignment.");
        if (mode > 1) throw new ArgumentOutOfRangeException(nameof(mode));
    }

    // A keymap is a second selector inside a profile. Keep a whole batch, including readback
    // and recovery, on the same target even when the user changes the live keymap.
    private readonly AsyncLocal<(string Device, byte Profile, byte Map)?> _keypadTarget = new();

    internal async Task<byte> GetActiveKeypadKeymapAsync(
        RazerHidDeviceConnection connection, byte profile, CancellationToken token)
    {
        if (connection.Definition.ProductId != 0x02EB) throw new NotSupportedException();
        var reply = await ExecuteAsync(connection, RazerHidMappingProtocol.GetActiveKeymap(profile), token)
            .ConfigureAwait(false);
        var args = RazerHidStandardProtocol.Arguments(reply, 2);
        if (args[0] != profile || args[1] is < 1 or > 8)
            throw new InvalidDataException("The keypad returned an invalid active keymap.");
        return args[1];
    }

    internal Task RunAnalogKeymapAsync(RazerHidDeviceConnection connection, byte profile, byte? expectedMap,
        Func<byte?, Task> action, CancellationToken cancellationToken)
    {
        if (connection.Definition.ProductId != 0x02EB) return action(null);
        return RunMappingModeSessionAsync(connection, _ =>
        {
            if (_keypadTarget.Value is not { } target || target.Device != connection.InstanceId ||
                target.Profile != profile || expectedMap.HasValue && expectedMap != target.Map)
                throw new InvalidOperationException("The keypad profile or keymap changed. Refresh before editing.");
            return action(target.Map);
        }, cancellationToken, forWrite: expectedMap.HasValue);
    }

    private Task<T> WithKeypadKeymapAsync<T>(
        RazerHidDeviceConnection connection, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        if (connection.Definition.ProductId != 0x02EB || _keypadTarget.Value?.Device == connection.InstanceId)
            return action();
        return RunExclusiveAsync(connection, async token =>
        {
            var profile = await ResolveMappingProfileIdAsync(connection, token, allowFallback: false).ConfigureAwait(false);
            var active = await GetActiveKeypadKeymapAsync(connection, profile, token).ConfigureAwait(false);
            var previous = RazerHidMappingProtocol.ParseObmKeymap(await ExecuteAsync(
                connection, RazerHidMappingProtocol.GetObmKeymap(), token).ConfigureAwait(false));
            if (previous is < 1 or > 8) throw new InvalidDataException("Invalid keypad target keymap.");
            var outer = _keypadTarget.Value;
            try
            {
                if (previous != active)
                    await ExecuteWithoutResultAsync(connection, RazerHidMappingProtocol.SetObmKeymap(active), token)
                        .ConfigureAwait(false);
                _keypadTarget.Value = (connection.InstanceId, profile, active);
                return await action().ConfigureAwait(false);
            }
            finally
            {
                _keypadTarget.Value = outer;
                if (previous != active)
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await ExecuteWithoutResultAsync(connection, RazerHidMappingProtocol.SetObmKeymap(previous),
                        cleanup.Token).ConfigureAwait(false);
                }
            }
        }, cancellationToken);
    }

    private async Task<RazerKeypadMappingRuntime> GetKeypadRuntimeAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken,
        IReadOnlyList<RazerHidButtonAssignment>? initialAssignments = null,
        RazerKeypadKeymapSet? initialKeymaps = null)
    {
        RequireReady(connection);
        await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await GetKeypadRuntimeLockedAsync(connection, cancellationToken, initialAssignments, initialKeymaps).ConfigureAwait(false);
        }
        finally { _keypadGate.Release(); }
    }

    private async Task<RazerKeypadMappingRuntime> GetKeypadRuntimeLockedAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken,
        IReadOnlyList<RazerHidButtonAssignment>? initialAssignments, RazerKeypadKeymapSet? initialKeymaps)
    {
        if (_keypadStopped) throw new RazerKeypadMappingUnavailableException(
            RazerKeypadMappingUnavailableReason.Stopped, "Keypad mapping is shutting down.");
        if (HostMappingsPaused) throw new RazerKeypadMappingUnavailableException(
            RazerKeypadMappingUnavailableReason.Stopped, "Device I/O is paused for system idle.");
        var keymapSet = initialKeymaps ??
            (connection.Definition.ProductId == 0x0244
                ? KeypadKeymapProfileResolver?.Invoke(connection)
                : null);
        if (keymapSet is null && connection.Definition.ProductId == 0x0244)
        {
            lock (_keypadKeymapCacheGate)
            {
                _keypadKeymapCache.TryGetValue(connection.InstanceId, out keymapSet);
            }
        }
        if (!_keypadSessions.TryGetValue(connection.InstanceId, out var session))
        {
            var assignments = initialAssignments ??
                (keymapSet is { Keymaps.Count: > 0 }
                    ? ActiveKeymapAssignments(keymapSet)
                    : ToKeypadAssignments(
                        KeypadMappingProfileResolver?.Invoke(connection) ?? [],
                        connection.Definition.ProductId));
            session = KeypadSessionFactory is { } factory
                ? await factory(connection, assignments, cancellationToken).ConfigureAwait(false)
                : RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null
                ? await RazerKeypadMappingSession.StartLegacyMouseAsync(connection, assignments,
                    RaiseHostMappingInput, CreateLegacyMouseNativeAction(connection),
                    message => WriteDiagnostic(connection.Definition.ProductId, message), cancellationToken,
                    _mappingInputFallback).ConfigureAwait(false)
                : await RazerKeypadMappingSession.StartAsync(connection, _transport, assignments,
                    (input, down, layer) => HostMappingInput?.Invoke(input, down, layer),
                    message => WriteDiagnostic(connection.Definition.ProductId, message), cancellationToken,
                    keymapSet, mappingInputFallback: _mappingInputFallback).ConfigureAwait(false);
            // Pause can flip while the asynchronous session factory is
            // creating hooks and filter handles. Do not publish a session
            // that would keep injecting after the watchdog returned idle.
            if (HostMappingsPaused || _keypadStopped)
            {
                try { await session.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"keypad paused startup cleanup: {exception.Message}");
                }
                throw new RazerKeypadMappingUnavailableException(
                    RazerKeypadMappingUnavailableReason.Stopped,
                    HostMappingsPaused
                        ? "Device I/O is paused for system idle."
                        : "Keypad mapping is shutting down.");
            }
            _keypadSessions.Add(connection.InstanceId, session);
            CacheKeypadKeymaps(connection, session.Runtime);
            session.Runtime.StateChanged += () =>
                PublishKeypadKeymapsChanged(connection, session.Runtime);
            WriteDiagnostic(connection.Definition.ProductId, "device-scoped host mapping ready; hardware OBM is not used");
        }
        session.RequireRunning();
        return session.Runtime;
    }

    internal async Task ReplaceKeypadMappingsAsync(
        RazerHidDeviceConnection connection, IReadOnlyCollection<ButtonMappingProfile> mappings,
        CancellationToken cancellationToken,
        RazerKeypadKeymapSet? keymaps = null)
    {
        var instanceId = connection.InstanceId;
        lock (_profileMappingReplacementGate)
        {
            _profileMappingReplacements[instanceId] =
                _profileMappingReplacements.GetValueOrDefault(instanceId) + 1;
        }
        try
        {
            var supportsKeymaps = connection.Definition.ProductId == 0x0244;
            var hasKeymaps = keymaps is { Keymaps.Count: > 0 };
            var assignments = hasKeymaps ? ActiveKeymapAssignments(keymaps!) :
                ToKeypadAssignments(mappings, connection.Definition.ProductId);
            RazerKeypadKeymapSet? replacement = null;
            if (supportsKeymaps)
            {
                replacement = hasKeymaps
                    ? keymaps!
                    : new RazerKeypadKeymapSet(
                        [new RazerKeypadKeymapDefinition(
                            RazerKeypadMappingRuntime.DefaultKeymapId, "Keymap 1", assignments)],
                        RazerKeypadMappingRuntime.DefaultKeymapId);
            }
            var runtime = await GetKeypadRuntimeAsync(
                connection, cancellationToken, assignments, replacement).ConfigureAwait(false);
            if (replacement is not null)
            {
                await runtime.ReplaceKeymapsAsync(
                    replacement.Keymaps, replacement.ActiveKeymapId, cancellationToken).ConfigureAwait(false);
                CacheKeypadKeymaps(connection, runtime);
            }
            else
            {
                await runtime.ReplaceAssignmentsAsync(assignments, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            lock (_profileMappingReplacementGate)
            {
                var remaining = _profileMappingReplacements.GetValueOrDefault(instanceId) - 1;
                if (remaining > 0) _profileMappingReplacements[instanceId] = remaining;
                else _profileMappingReplacements.Remove(instanceId);
            }
        }
    }

    private static IReadOnlyList<RazerHidButtonAssignment> ActiveKeymapAssignments(
        RazerKeypadKeymapSet keymaps)
    {
        var active = keymaps.ActiveKeymapId;
        var definition = (active is null
            ? null
            : keymaps.Keymaps.FirstOrDefault(item => string.Equals(item.Id, active, StringComparison.Ordinal)))
            ?? keymaps.Keymaps.FirstOrDefault()
            ?? throw new ArgumentException("The keypad keymap set has no active keymap.", nameof(keymaps));
        return definition.Assignments;
    }

    public async Task<RazerKeypadKeymapSet> GetKeypadKeymapSetAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
        return runtime.SnapshotKeymaps();
    }

    public async Task<RazerKeypadKeymapInfo> AddKeypadKeymapAsync(
        RazerHidDeviceConnection connection,
        string? name,
        CancellationToken cancellationToken = default)
    {
        var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
        return await runtime.AddKeymapAsync(name, copyActive: true, cancellationToken).ConfigureAwait(false);
    }

    public async Task SelectKeypadKeymapAsync(
        RazerHidDeviceConnection connection,
        string id,
        CancellationToken cancellationToken = default)
    {
        var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
        await runtime.SelectKeymapAsync(id, cancellationToken).ConfigureAwait(false);
    }

    public async Task RenameKeypadKeymapAsync(
        RazerHidDeviceConnection connection,
        string id,
        string name,
        CancellationToken cancellationToken = default)
    {
        var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
        await runtime.RenameKeymapAsync(id, name, cancellationToken).ConfigureAwait(false);
    }

    public async Task<string> RemoveKeypadKeymapAsync(
        RazerHidDeviceConnection connection,
        string id,
        CancellationToken cancellationToken = default)
    {
        var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
        return await runtime.RemoveKeymapAsync(id, cancellationToken).ConfigureAwait(false);
    }

    internal async Task ReplaceKeypadGamepadBindingsAsync(
        RazerHidDeviceConnection connection,
        string keymapId,
        IReadOnlyList<RazerKeypadGamepadBinding> bindings,
        CancellationToken cancellationToken = default)
    {
        var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
        await runtime.ReplaceGamepadBindingsAsync(keymapId, bindings, cancellationToken)
            .ConfigureAwait(false);
    }

    private void PublishKeypadKeymapsChanged(
        RazerHidDeviceConnection connection,
        RazerKeypadMappingRuntime runtime)
    {
        lock (_profileMappingReplacementGate)
        {
            if (_profileMappingReplacements.GetValueOrDefault(connection.InstanceId) > 0) return;
        }
        if (!_keypadSessions.TryGetValue(connection.InstanceId, out var current) ||
            !ReferenceEquals(current.Runtime, runtime))
        {
            return;
        }
        CacheKeypadKeymaps(connection, runtime);
        KeypadKeymapsChanged?.Invoke(connection, runtime.SnapshotKeymaps());
    }

    private void CacheKeypadKeymaps(RazerHidDeviceConnection connection, RazerKeypadMappingRuntime runtime)
    {
        if (connection.Definition.ProductId != 0x0244) return;
        lock (_keypadKeymapCacheGate)
        {
            _keypadKeymapCache[connection.InstanceId] = runtime.SnapshotKeymaps();
        }
    }

    internal void RememberKeypadKeymaps(
        RazerHidDeviceConnection connection, RazerKeypadKeymapSet? keymaps)
    {
        if (connection.Definition.ProductId != 0x0244) return;
        lock (_keypadKeymapCacheGate)
        {
            if (keymaps is null) _keypadKeymapCache.Remove(connection.InstanceId);
            else _keypadKeymapCache[connection.InstanceId] = keymaps;
        }
    }

    internal RazerKeypadKeymapSet? RememberedKeypadKeymaps(RazerHidDeviceConnection connection)
    {
        if (connection.Definition.ProductId != 0x0244) return null;
        lock (_keypadKeymapCacheGate)
        {
            return _keypadKeymapCache.GetValueOrDefault(connection.InstanceId);
        }
    }

    internal static IReadOnlyList<RazerHidButtonAssignment> ToKeypadAssignments(
        IEnumerable<ButtonMappingProfile> mappings, ushort productId)
    {
        var assignments = mappings.Where(mapping => mapping.FunctionId.HasValue)
            // Earlier versions invented five extra D-pad rows. Keep them on disk, but never execute them.
            .Where(mapping => !RazerKeypadInputCatalog.IsLegacy(productId) || mapping.ButtonId is not (>= 0xF4 and <= 0xF8))
            .Select(mapping => new RazerHidButtonAssignment(mapping.ButtonId, mapping.Mode ?? 0,
                mapping.FunctionId!.Value, mapping.FunctionData?.ToArray() ?? [])
            {
                Actuation = mapping.AnalogActuationThreshold is { } press && mapping.AnalogReleaseThreshold is { } release
                    ? new RazerAnalogActuation(press, release) : null,
            }).ToArray();
        foreach (var assignment in assignments)
        {
            if (RazerLegacyMouseMappingCatalog.Find(productId) is not null) RazerLegacyMouseMappingProtocol.ForProduct(productId).ValidateAssignment(assignment);
            else RazerKeypadInputCatalog.ValidateAssignment(assignment, productId);
            if (assignment.Actuation is { } actuation)
            {
                if (productId != 0x0244 || !RazerKeypadInputCatalog.IsAnalogButton(assignment.ButtonId))
                    throw new NotSupportedException("This input does not have an analog actuation point.");
                RazerAnalogActuationCatalog.Validate(productId, actuation);
            }
        }
        if (assignments.Select(item => (item.ButtonId, item.Mode)).Distinct().Count() != assignments.Length)
            throw new ArgumentException("A keypad input has more than one assignment in the same layer.", nameof(mappings));
        return assignments;
    }

    internal async Task SyncKeypadMappingsAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections, CancellationToken cancellationToken)
    {
        if (HostMappingsPaused)
        {
            await PauseHostMappingsAsync(cancellationToken).ConfigureAwait(false);
            return;
        }
        var active = connections.Where(connection => connection.IsReady &&
                (connection.UsesHostKeyboard || UsesHostKeypadMapping(connection) || RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null))
            .ToDictionary(connection => connection.InstanceId, StringComparer.OrdinalIgnoreCase);
        await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var pair in _keypadSessions.ToArray())
            {
                var keep = active.TryGetValue(pair.Key, out var connection) &&
                    string.Equals(pair.Value.DevicePath, connection.DevicePath, StringComparison.OrdinalIgnoreCase);
                if (keep)
                {
                    try { pair.Value.RequireRunning(); }
                    catch (InvalidOperationException) { keep = false; }
                }
                if (keep) continue;
                _keypadSessions.Remove(pair.Key);
                lock (_keypadKeymapCacheGate) _keypadKeymapCache.Remove(pair.Key);
                try { await pair.Value.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception) { WriteDiagnostic(pair.Value.Runtime.ProductId, $"keypad disconnect cleanup: {exception.Message}"); }
            }
        }
        finally { _keypadGate.Release(); }

        foreach (var connection in active.Values)
        {
            try
            {
                if (RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
                {
                    await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    try
                    {
                        if (!_keypadSessions.ContainsKey(connection.InstanceId))
                            await RazerKeypadMappingSession.RecoverLegacyMouseMarkerAsync(connection,
                                RazerKeypadMappingSession.LegacyMouseRecoveryPath(connection),
                                marker => BladeRecoveryClient.IsOwnerProcessAlive(marker.OwnerPid, marker.StartedAtUtc.UtcDateTime),
                                marker => BladeRecoveryCoordinator.RecoverAsync(marker, []), cancellationToken).ConfigureAwait(false);
                    }
                    finally { _keypadGate.Release(); }
                }
                var mappings = KeypadMappingProfileResolver?.Invoke(connection);
                if (connection.UsesHostKeyboard)
                {
                    await ReplaceHostKeyboardAsync(connection, mappings ?? [], cancellationToken).ConfigureAwait(false);
                    continue;
                }
                var hasMappings = mappings?.Count is > 0;
                var hasKeymaps = connection.Definition.ProductId == 0x0244 &&
                    (KeypadKeymapProfileResolver?.Invoke(connection) is { Keymaps.Count: > 0 } ||
                     RememberedKeypadKeymaps(connection) is { Keymaps.Count: > 0 });
                if (!hasMappings && !hasKeymaps) continue;
                await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                WriteDiagnostic(connection.Definition.ProductId, $"keypad mapping unavailable: {exception.Message}");
            }
        }
    }

    internal async Task<bool> PauseHostMappingsAsync(CancellationToken cancellationToken = default)
    {
        var succeeded = true;
        await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            foreach (var pair in _keypadSessions.ToArray())
            {
                _keypadSessions.Remove(pair.Key);
                try { await pair.Value.DisposeAsync().ConfigureAwait(false); }
                catch (Exception exception)
                {
                    succeeded = false;
                    WriteDiagnostic(pair.Value.Runtime.ProductId, $"keypad suspend cleanup: {exception.Message}");
                }
            }
        }
        finally { _keypadGate.Release(); }
        var framesSucceeded = await PauseFrameSessionsAsync(cancellationToken).ConfigureAwait(false);
        return await PauseDynamicKeystrokeAsync(cancellationToken).ConfigureAwait(false) &&
            framesSucceeded && succeeded;
    }

    internal async Task StopKeypadMappingsAsync()
    {
        await _keypadGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _keypadStopped = true;
            lock (_keypadKeymapCacheGate) _keypadKeymapCache.Clear();
        }
        finally { _keypadGate.Release(); }
        await SyncKeypadMappingsAsync([], CancellationToken.None).ConfigureAwait(false);
    }
}
