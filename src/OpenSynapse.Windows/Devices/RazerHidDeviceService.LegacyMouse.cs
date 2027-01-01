using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private async Task<RazerKeypadMappingSession> GetLegacyMouseSessionAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken,
        IReadOnlyList<RazerHidButtonAssignment>? assignments = null)
    {
        _ = await GetKeypadRuntimeAsync(connection, cancellationToken, assignments).ConfigureAwait(false);
        await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_keypadSessions.TryGetValue(connection.InstanceId, out var session))
                throw new IOException("The legacy mouse mapping session was disconnected.");
            session.RequireRunning();
            return session;
        }
        finally { _keypadGate.Release(); }
    }

    internal async Task ReplaceLegacyMouseMappingsAsync(RazerHidDeviceConnection connection,
        IReadOnlyCollection<ButtonMappingProfile> mappings, CancellationToken cancellationToken)
    {
        var assignments = ToKeypadAssignments(mappings, connection.Definition.ProductId);
        ValidateLegacyMouseActionCapabilities(connection, assignments);
        if (assignments.Count == 0)
        {
            await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { if (!_keypadSessions.ContainsKey(connection.InstanceId)) return; }
            finally { _keypadGate.Release(); }
        }
        var session = await GetLegacyMouseSessionAsync(connection, cancellationToken, assignments).ConfigureAwait(false);
        await session.ReplaceLegacyMouseAssignmentsAsync(assignments, cancellationToken).ConfigureAwait(false);
    }

    internal async Task<ProfileDeviceApplyResult> ApplyLegacyMouseProfileAsync(RazerHidDeviceConnection connection,
        IReadOnlyCollection<ButtonMappingProfile> mappings, Func<Task<ProfileDeviceApplyResult>> applyHardware,
        CancellationToken cancellationToken)
    {
        var assignments = ToKeypadAssignments(mappings, connection.Definition.ProductId);
        ValidateLegacyMouseActionCapabilities(connection, assignments);
        RazerKeypadMappingSession? session;
        await _keypadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { _keypadSessions.TryGetValue(connection.InstanceId, out session); }
        finally { _keypadGate.Release(); }
        static bool ReplaceMappings(ProfileDeviceApplyResult result) => !result.Items.Any(item =>
            item.Key == "mouse.onboard-profile" &&
            item.Status is not (ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified));
        if (session is not null)
            return await session.ApplyLegacyMouseProfileAsync(assignments,
                applyHardware, ReplaceMappings, cancellationToken).ConfigureAwait(false);
        var result = await applyHardware().ConfigureAwait(false);
        if (ReplaceMappings(result)) await ReplaceLegacyMouseMappingsAsync(connection, mappings, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<RazerHidButtonAssignment> GetLegacyMouseAssignmentAsync(
        RazerHidDeviceConnection connection, byte button, byte mode, CancellationToken cancellationToken) =>
        await (await GetLegacyMouseSessionAsync(connection, cancellationToken).ConfigureAwait(false))
            .GetLegacyMouseAssignmentAsync(button, mode, cancellationToken).ConfigureAwait(false);

    private async Task SetLegacyMouseAssignmentAsync(RazerHidDeviceConnection connection,
        byte button, byte mode, byte function, IReadOnlyList<byte> data, CancellationToken cancellationToken)
    {
        ValidateLegacyMouseActionCapabilities(connection, [new(button, mode, function, data)]);
        await (await GetLegacyMouseSessionAsync(connection, cancellationToken).ConfigureAwait(false))
            .SetLegacyMouseAssignmentAsync(new(button, mode, function, data), cancellationToken).ConfigureAwait(false);
    }

    internal static void ValidateLegacyMouseActionCapabilities(RazerHidDeviceConnection connection,
        IEnumerable<RazerHidButtonAssignment> assignments)
    {
        if (assignments.Any(assignment => assignment.FunctionId == RazerHidMappingFunctions.Dpi && assignment.Data.Count == 5) &&
            (!connection.Capabilities.Contains(RazerHidBackendCapability.DpiRead) ||
             !connection.Capabilities.Contains(RazerHidBackendCapability.DpiWrite)))
            throw new NotSupportedException("DPI clutch requires a readable and writable DPI channel on this connection.");
    }

    internal Func<RazerHidButtonAssignment, bool, CancellationToken, Task> CreateMouseDpiClutchAction(
        RazerHidDeviceConnection connection)
    {
        (int X, int Y)? clutchRestore = null;
        var clutches = new List<(byte Button, int X, int Y)>();
        return async (assignment, down, token) =>
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            token = timeout.Token;
            var data = assignment.Data;
            if (assignment.FunctionId != RazerHidMappingFunctions.Dpi)
                throw new NotSupportedException("The legacy mouse native action is unsupported.");
            if (data.Count == 5)
            {
                if (down)
                {
                    clutchRestore ??= await GetDpiAsync(connection, token).ConfigureAwait(false);
                    clutches.RemoveAll(item => item.Button == assignment.ButtonId);
                    clutches.Add((assignment.ButtonId, data[1] << 8 | data[2], data[3] << 8 | data[4]));
                    await SetDpiAsync(connection, data[1] << 8 | data[2], data[3] << 8 | data[4], token).ConfigureAwait(false);
                }
                else if (clutchRestore is { } previous)
                {
                    clutches.RemoveAll(item => item.Button == assignment.ButtonId);
                    var target = clutches.Count > 0 ? (clutches[^1].X, clutches[^1].Y) : previous;
                    await SetDpiAsync(connection, target.X, target.Y, token).ConfigureAwait(false);
                    if (clutches.Count == 0) clutchRestore = null;
                }
                return;
            }
            throw new NotSupportedException("Legacy mouse DPI stage actions belong to the rzudd driver, not the modern HID stage table.");
        };
    }
}
