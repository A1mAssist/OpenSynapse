using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    internal async Task RefreshHostKeyboardsAsync(IEnumerable<RazerHidDeviceConnection> connections,
        Action<string> reportError, CancellationToken token)
    {
        foreach (var device in connections.Where(c => c.IsReady && c.UsesHostKeyboard &&
                     !RazerPeripheralFirmwareMaintenance.IsMaintained(c.Definition.ProductId, c.InstanceId)))
        {
            if (HostMappingsPaused) return;
            try { await ReplaceHostKeyboardAsync(device, KeypadMappingProfileResolver?.Invoke(device) ?? [], token); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                WriteDiagnostic(device.Definition.ProductId, $"keyboard binding refresh failed: {e.Message}");
                reportError(e.Message);
            }
        }
    }

    internal Task ReplaceHostKeyboardAsync(RazerHidDeviceConnection connection,
        IReadOnlyList<ButtonMappingProfile> mappings, CancellationToken token) =>
        SwapHostKeyboardAsync(connection, RazerHostKeyboard.Assignments(connection.Definition.ProductId, mappings), token);

    internal async Task<RazerHidButtonAssignment[]?> SwapHostKeyboardAsync(RazerHidDeviceConnection connection,
        RazerHidButtonAssignment[] next, CancellationToken token)
    {
        RequireReady(connection);
        var product = connection.Definition.ProductId;
        if (!connection.UsesHostKeyboard || !RazerHostKeyboardCatalog.IsCandidate(product))
            throw new NotSupportedException("This keyboard does not use host mapping.");
        await _keypadGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            var key = connection.InstanceId;
            if (_keypadSessions.TryGetValue(key, out var session))
            {
                session.RequireRunning();
                if (session.Runtime.HasKeyboardAssignments(next)) return null;
                var previous = session.Runtime.KeyboardAssignments();
                if (RazerHostKeyboard.Hooks(product, previous).ToHashSet().SetEquals(RazerHostKeyboard.Hooks(product, next)))
                {
                    await session.Runtime.ReplaceAssignmentsAsync(next, token).ConfigureAwait(false);
                    return previous;
                }

                // A changed hook set needs a new recovery marker before any key is suppressed.
                _keypadSessions.Remove(key);
                await session.DisposeAsync().ConfigureAwait(false);
                if (next.Length == 0) return previous;
                try { await GetKeypadRuntimeLockedAsync(connection, token, next, null).ConfigureAwait(false); }
                catch when (!_keypadStopped && !HostMappingsPaused)
                {
                    await GetKeypadRuntimeLockedAsync(connection, CancellationToken.None, previous, null).ConfigureAwait(false);
                    throw;
                }
                return previous;
            }
            if (next.Length == 0) return null;
            await GetKeypadRuntimeLockedAsync(connection, token, next, null).ConfigureAwait(false);
            return [];
        }
        finally { _keypadGate.Release(); }
    }
}
