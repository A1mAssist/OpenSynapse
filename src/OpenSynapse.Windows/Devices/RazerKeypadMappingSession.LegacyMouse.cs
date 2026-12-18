using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class RazerKeypadMappingSession
{
    private RazerLegacyMouseMappingProtocol Protocol => RazerLegacyMouseMappingProtocol.ForProduct(Runtime.ProductId);
    private readonly SemaphoreSlim _legacyMouseGate = new(1, 1);
    private RazerLegacyMouseMappingControl? _legacyMouse;
    private string _legacyMouseSnapshot = string.Empty;
    private string _legacyMouseHardwareSnapshot = string.Empty;
    private Dictionary<byte, RazerHidButtonAssignment> _legacyMouseAssignments = [];
    private IReadOnlyList<byte[]> _legacyMouseOwnedRecords = [];

    internal static string LegacyMouseRecoveryPath(RazerHidDeviceConnection connection)
    {
        var prefix = connection.Definition.ProductId == 0x0032 ? "ouroboros-" : $"legacy-mouse-{connection.Definition.ProductId:X4}-";
        return AppDataPaths.Combine(prefix + string.Concat(connection.InstanceId.Select(
            ch => char.IsAsciiLetterOrDigit(ch) ? ch : '_')) + ".json");
    }

    internal static async Task RecoverLegacyMouseMarkerAsync(RazerHidDeviceConnection connection, string markerPath,
        Func<BladeRecoveryMarker, bool> ownerAlive, Func<BladeRecoveryMarker, Task> recover, CancellationToken cancellationToken)
    {
        if (!File.Exists(markerPath)) return;
        await using var gate = await BladeRecoveryClient.AcquireMarkerGateAsync(markerPath,
            TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false);
        await BladeRecoveryClient.EnsurePreviousMarkerClearedAsync(markerPath, TimeSpan.Zero, ownerAlive, marker =>
        {
            if (marker.LegacyMouseMappings.Length == 0 ||
                BladeRecoveryProtocol.GetLegacyKeypadIdentity(marker).ProductId != connection.Definition.ProductId)
                throw new InvalidDataException("The stale mouse marker belongs to a different product.");
            return recover(marker);
        }, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<RazerKeypadMappingSession> StartLegacyMouseAsync(
        RazerHidDeviceConnection connection, IReadOnlyList<RazerHidButtonAssignment> assignments,
        Action<MacroInput, bool, bool> onInput,
        Func<RazerHidButtonAssignment, bool, CancellationToken, Task> nativeAction,
        Action<string>? log, CancellationToken cancellationToken,
        IMacroInputSink? mappingInputFallback = null)
    {
        var protocol = RazerLegacyMouseMappingProtocol.ForProduct(connection.Definition.ProductId);
        foreach (var assignment in assignments) protocol.ValidateAssignment(assignment);
        RazerHidDeviceService.ValidateLegacyMouseActionCapabilities(connection, assignments);
        var control = await Task.Run(() => RazerLegacyMouseMappingControl.Discover(
            connection.DevicePath!, connection.Definition.ProductId, cancellationToken), cancellationToken).ConfigureAwait(false);
        var recoveryPath = Path.Combine(AppContext.BaseDirectory, "OpenSynapse.RecoveryHost.exe");
        if (!File.Exists(recoveryPath)) throw new IOException(
            "OpenSynapse.RecoveryHost.exe is required before enabling legacy mouse mappings.");
        var snapshot = string.Empty;
        var hardwareSnapshot = string.Empty;
        var ownedRecords = assignments.Select(protocol.ManagedRecord).ToArray();
        var recovery = await BladeRecoveryClient.StartAsync(recoveryPath, LegacyMouseRecoveryPath(connection),
            connection.DevicePath!, control.Identity.Path, [], TimeSpan.FromSeconds(5), cancellationToken,
            restoreDeviceMode: false, legacyKeypadIdentity: control.Identity.Value,
            legacyMouseMappingsFactory: () => snapshot = protocol.EncodeSnapshot(control.Read()),
            legacyMouseOwnedMappings: protocol.EncodeOwnedMappings(ownedRecords),
            legacyMouseHardwareMappingsFactory: () => hardwareSnapshot = control.CaptureHardwareSnapshot())
            .ConfigureAwait(false);
        RazerKeypadMappingSession? session = null;
        RazerKeypadMappingRuntime? runtime = null;
        try
        {
            runtime = CreateLegacyMouseRuntime(connection.Definition.ProductId, connection.InstanceId,
                mappingInputFallback ?? new WindowsMacroInputSink(),
                onInput, keys => recovery.UpdateSyntheticKeys(keys.Select(ToRecoveryKey).ToArray()),
                nativeAction);
            var legacy = new RazerLegacyKeypadInputHost(
                new WindowsRazerFilterDriverChannel(control.Identity.Path, legacyKeypad: true),
                () =>
                {
                    session!._legacyMouseGate.Wait(cancellationToken);
                    try
                    {
                        if (ownedRecords.Length > 0)
                        {
                            var original = protocol.DecodeSnapshot(snapshot);
                            protocol.Table.VerifyReadback(assignments.Select(assignment =>
                                protocol.Find(original, assignment.ButtonId)).ToArray(), control.Read());
                        }
                        control.Set(ownedRecords);
                        control.ApplyHardwareMappings(hardwareSnapshot, [], ownedRecords);
                    }
                    finally { session._legacyMouseGate.Release(); }
                },
                () => { }, async input =>
                {
                    await session!._legacyMouseGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (session._legacyMouseAssignments.TryGetValue((byte)input.Code, out var assignment) &&
                            !protocol.UsesNativeDpi(assignment))
                            await runtime.ProcessButtonAsync((byte)input.Code, input.IsDown).ConfigureAwait(false);
                    }
                    finally { session._legacyMouseGate.Release(); }
                }, protocol.ParseInput, () => session!.RestoreLegacyMouseAsync());
            session = new RazerKeypadMappingSession(connection.DevicePath!, runtime, null, recovery, null, log, legacy,
                ouroboros: control, ouroborosSnapshot: snapshot)
            {
                _legacyMouseAssignments = assignments.ToDictionary(assignment => assignment.ButtonId),
                _legacyMouseOwnedRecords = ownedRecords,
                _legacyMouseHardwareSnapshot = hardwareSnapshot,
            };
            await runtime.ReplaceAssignmentsAsync(assignments, cancellationToken).ConfigureAwait(false);
            if (recovery.Completion.IsCompleted) throw new IOException(
                "The legacy mouse recovery host stopped before mappings were armed.");
            await legacy.StartAsync(cancellationToken).ConfigureAwait(false);
            _ = session.SuperviseAsync();
            session.RequireRunning();
            return session;
        }
        catch
        {
            if (session is not null) await session.DisposeAsync().ConfigureAwait(false);
            else
            {
                if (runtime is not null) await runtime.DisposeAsync().ConfigureAwait(false);
                try { await recovery.RecoverAndShutdownAsync().ConfigureAwait(false); }
                finally { await recovery.DisposeAsync().ConfigureAwait(false); }
            }
            throw;
        }
    }

    internal static RazerKeypadMappingRuntime CreateOuroborosRuntime(string instanceId, IMacroInputSink sink,
        Action<MacroInput, bool, bool>? onInput, Action<IReadOnlyCollection<MacroInput>>? heldOutputsChanged,
        Func<RazerHidButtonAssignment, bool, CancellationToken, Task> nativeAction) =>
        CreateLegacyMouseRuntime(0x0032, instanceId, sink, onInput, heldOutputsChanged, nativeAction);

    internal static RazerKeypadMappingRuntime CreateLegacyMouseRuntime(ushort productId, string instanceId, IMacroInputSink sink,
        Action<MacroInput, bool, bool>? onInput, Action<IReadOnlyCollection<MacroInput>>? heldOutputsChanged,
        Func<RazerHidButtonAssignment, bool, CancellationToken, Task> nativeAction)
    {
        var protocol = RazerLegacyMouseMappingProtocol.ForProduct(productId);
        return new(instanceId, sink,
            new HostMappingRuntimeOptions(protocol.ValidateInput, protocol.DefaultAssignment,
                button => button is 9 or 10, protocol.ValidateAssignment,
                button => new MacroInput { Kind = MacroInputKind.RazerKey, DeviceId = productId,
                    InstanceId = instanceId, RazerKeyCode = button }, NativeAction: nativeAction),
            onInput, heldOutputsChanged, productId);
    }

    internal async Task<RazerHidButtonAssignment> GetLegacyMouseAssignmentAsync(
        byte button, byte mode, CancellationToken cancellationToken)
    {
        Protocol.ValidateInput(button, mode);
        await _legacyMouseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireRunning();
            if (_legacyMouseAssignments.ContainsKey(button)) return Runtime.GetAssignment(button, mode);
            return new(button, mode, RazerLegacyMouseMappingProtocol.PreservedNativeFunction,
                Protocol.Find(Protocol.DecodeSnapshot(_legacyMouseSnapshot), button));
        }
        finally { _legacyMouseGate.Release(); }
    }

    internal async Task SetLegacyMouseAssignmentAsync(RazerHidButtonAssignment assignment, CancellationToken cancellationToken)
    {
        Protocol.ValidateInput(assignment.ButtonId, assignment.Mode);
        await _legacyMouseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var replacement = new Dictionary<byte, RazerHidButtonAssignment>(_legacyMouseAssignments);
            if (assignment.FunctionId == RazerLegacyMouseMappingProtocol.PreservedNativeFunction)
            {
                if (assignment.Data.Count != 0 &&
                    (!Protocol.TryGetButton(assignment.Data.ToArray(), out var source) || source != assignment.ButtonId))
                    throw new InvalidDataException("The preserved native assignment identifies a different source.");
                // Empty data explicitly releases this source; legacy payloads never authorize replaying foreign bytes.
                if (!replacement.Remove(assignment.ButtonId)) return;
            }
            else
            {
                Protocol.ValidateAssignment(assignment);
                replacement[assignment.ButtonId] = assignment with { Data = assignment.Data.ToArray() };
            }
            await ReplaceLegacyMouseCoreAsync(replacement, cancellationToken).ConfigureAwait(false);
        }
        finally { _legacyMouseGate.Release(); }
    }

    internal async Task ReplaceLegacyMouseAssignmentsAsync(
        IReadOnlyList<RazerHidButtonAssignment> assignments, CancellationToken cancellationToken)
    {
        foreach (var assignment in assignments) Protocol.ValidateAssignment(assignment);
        var replacement = assignments.ToDictionary(assignment => assignment.ButtonId);
        await _legacyMouseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { await ReplaceLegacyMouseCoreAsync(replacement, cancellationToken).ConfigureAwait(false); }
        finally { _legacyMouseGate.Release(); }
    }

    internal async Task<T> ApplyLegacyMouseProfileAsync<T>(IReadOnlyList<RazerHidButtonAssignment> assignments,
        Func<Task<T>> applyHardware, Func<T, bool> replaceMappings, CancellationToken cancellationToken)
    {
        foreach (var assignment in assignments) Protocol.ValidateAssignment(assignment);
        var replacement = assignments.ToDictionary(assignment => assignment.ButtonId);
        await _legacyMouseGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireRunning();
            // Release the old clutch before the new profile writes DPI, with input paused across both operations.
            await Runtime.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
            var result = await applyHardware().ConfigureAwait(false);
            if (replaceMappings(result)) await ReplaceLegacyMouseCoreAsync(replacement, cancellationToken).ConfigureAwait(false);
            return result;
        }
        finally { _legacyMouseGate.Release(); }
    }

    private async Task ReplaceLegacyMouseCoreAsync(
        Dictionary<byte, RazerHidButtonAssignment> replacement, CancellationToken cancellationToken)
    {
        RequireRunning();
        try
        {
            var original = Protocol.DecodeSnapshot(_legacyMouseSnapshot);
            var current = await Task.Run(() => _legacyMouse!.Read(), cancellationToken).ConfigureAwait(false);
            var buttons = _legacyMouseAssignments.Keys.Union(replacement.Keys).ToArray();
            foreach (var button in buttons)
            {
                var expected = _legacyMouseAssignments.TryGetValue(button, out var previous) ? Protocol.ManagedRecord(previous)
                    : Protocol.Find(original, button);
                if (!Protocol.Find(current, button).AsSpan().SequenceEqual(expected))
                    throw new IOException("Another application changed this legacy mouse mapping. Rescan before applying it.");
            }
            var nextOwnedRecords = replacement.Values.Select(Protocol.ManagedRecord).ToArray();
            // Journal both sides before Set: a driver can accept a write and then fail its readback.
            var attemptedRecords = _legacyMouseOwnedRecords.Concat(nextOwnedRecords)
                .DistinctBy(record => Convert.ToBase64String(record)).ToArray();
            await JournalLegacyMouseOwnershipAsync(attemptedRecords, cancellationToken).ConfigureAwait(false);
            RequireRunning();
            await Runtime.ReplaceAssignmentsAsync(replacement.Values, cancellationToken).ConfigureAwait(false);
            RequireRunning();
            await Task.Run(() => _legacyMouse!.Set(buttons.Select(button => replacement.TryGetValue(button, out var assignment)
                ? Protocol.ManagedRecord(assignment) : Protocol.Find(original, button)).ToArray()))
                .ConfigureAwait(false);
            await Task.Run(() => _legacyMouse!.ApplyHardwareMappings(_legacyMouseHardwareSnapshot,
                _legacyMouseAssignments.Values.Select(Protocol.ManagedRecord).ToArray(), nextOwnedRecords))
                .ConfigureAwait(false);
            await JournalLegacyMouseOwnershipAsync(nextOwnedRecords, CancellationToken.None).ConfigureAwait(false);
            _legacyMouseAssignments = replacement;
        }
        catch (Exception error)
        {
            _failure = error;
            // Stop outside the input gate: disposal waits for the ordered notification reader.
            _ = Task.Run(async () =>
            {
                try { await DisposeAsync().ConfigureAwait(false); }
                catch (Exception cleanupError) { _log?.Invoke(cleanupError.ToString()); }
            });
            throw;
        }
    }

    private async Task JournalLegacyMouseOwnershipAsync(IReadOnlyList<byte[]> records, CancellationToken cancellationToken)
    {
        var encoded = Protocol.EncodeOwnedMappings(records);
        if (_recovery is not null)
            await _recovery.UpdateLegacyMouseOwnedMappingsAsync(encoded, cancellationToken).ConfigureAwait(false);
        _legacyMouseOwnedRecords = records;
    }

    private async Task RestoreLegacyMouseAsync()
    {
        await _legacyMouseGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_legacyMouse is null || _legacyMouseOwnedRecords.Count == 0) return;
            await Task.Run(() => _legacyMouse.Restore(_legacyMouseSnapshot, _legacyMouseOwnedRecords,
                hardwareSnapshot: _legacyMouseHardwareSnapshot)).ConfigureAwait(false);
            _legacyMouseOwnedRecords = [];
        }
        finally { _legacyMouseGate.Release(); }
    }
    internal Task<RazerHidButtonAssignment> GetOuroborosAssignmentAsync(byte button, byte mode, CancellationToken token) =>
        GetLegacyMouseAssignmentAsync(button, mode, token);
    internal Task SetOuroborosAssignmentAsync(RazerHidButtonAssignment assignment, CancellationToken token) =>
        SetLegacyMouseAssignmentAsync(assignment, token);
    internal Task ReplaceOuroborosAssignmentsAsync(IReadOnlyList<RazerHidButtonAssignment> assignments, CancellationToken token) =>
        ReplaceLegacyMouseAssignmentsAsync(assignments, token);
    internal Task<T> ApplyOuroborosProfileAsync<T>(IReadOnlyList<RazerHidButtonAssignment> assignments,
        Func<Task<T>> applyHardware, Func<T, bool> replaceMappings, CancellationToken token) =>
        ApplyLegacyMouseProfileAsync(assignments, applyHardware, replaceMappings, token);
}
