using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly ConcurrentDictionary<string, bool> _profileButtonModeDialect = new(StringComparer.OrdinalIgnoreCase);
    // Firmware choices survive discovery until the user explicitly applies a software profile.
    private readonly ConcurrentDictionary<string, byte> _observedOnboardProfiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _manualOnboardProfiles = new(StringComparer.OrdinalIgnoreCase);

    internal bool HasManualOnboardSelection(string instanceId) => _manualOnboardProfiles.ContainsKey(instanceId);
    internal void KeepOnboardSelection(string instanceId, byte profileId) => _manualOnboardProfiles[instanceId] = profileId;
    internal void ClearManualOnboardSelection(string instanceId) => _manualOnboardProfiles.TryRemove(instanceId, out _);
    internal void ClearManualOnboardSelections()
    {
        _manualOnboardProfiles.Clear();
        _observedOnboardProfiles.Clear();
        _onboardProfilePointerMaps.Clear();
        _onboardPointerActiveSlots.Clear();
    }

    private void ObserveOnboardProfile(string instanceId, byte profileId)
    {
        if (profileId == 0) return;
        if (_observedOnboardProfiles.TryGetValue(instanceId, out var previous) && previous != profileId)
            KeepOnboardSelection(instanceId, profileId);
        _observedOnboardProfiles[instanceId] = profileId;
    }

    internal static RazerHidDeviceConnection? ResolveProfileButtonConnection(
        IReadOnlyList<RazerHidDeviceConnection> connections, MacroInput input)
    {
        if (input.Kind != MacroInputKind.RazerKey || input.DeviceId is not (> 0 and <= ushort.MaxValue) ||
            !RazerPrivateKeyCatalog.IsProfileSwitch((ushort)input.DeviceId, input.RazerKeyCode))
            return null;

        var productId = RazerSpecialKeyMap.CatalogProductId((ushort)input.DeviceId);
        var candidates = connections.Where(connection => connection.IsReady &&
            connection.Definition.Category == DeviceCategory.Mouse &&
            connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead));
        var direct = candidates.Where(connection =>
            RazerSpecialKeyMap.CatalogProductId(connection.Definition.ProductId) == productId &&
            (string.IsNullOrWhiteSpace(input.InstanceId) ||
             StringComparer.OrdinalIgnoreCase.Equals(connection.InstanceId, input.InstanceId))).ToArray();
        if (direct.Length != 0) return direct.Length == 1 ? direct[0] : null;

        // A receiver can carry more than one child. Never choose an arbitrary mouse.
        if (string.IsNullOrWhiteSpace(input.InstanceId)) return null;
        var linked = candidates.Where(connection =>
            connection.InstanceId.StartsWith(input.InstanceId + "#linked-", StringComparison.OrdinalIgnoreCase) &&
            RazerPrivateKeyCatalog.IsProfileSwitch(connection.Definition.ProductId, input.RazerKeyCode)).ToArray();
        return linked.Length == 1 ? linked[0] : null;
    }

    internal Task<byte?> HandleProfileButtonAsync(
        RazerHidDeviceConnection connection, byte keyCode, bool hyperShift,
        CancellationToken cancellationToken = default) =>
        HandleProfileAsync(connection, keyCode, null, hyperShift, cancellationToken);

    internal Task<byte?> HandleProfileAssignmentAsync(
        RazerHidDeviceConnection connection, IReadOnlyList<byte> action, bool hyperShift = false,
        CancellationToken cancellationToken = default) =>
        action.Count == 0
            ? Task.FromResult<byte?>(null)
            : HandleProfileAsync(connection, null, action.ToArray(), hyperShift, cancellationToken);

    private Task<byte?> HandleProfileAsync(
        RazerHidDeviceConnection connection, byte? keyCode, IReadOnlyList<byte>? explicitAction,
        bool hyperShift, CancellationToken cancellationToken) =>
        RunExclusiveAsync<byte?>(connection, async token =>
        {
            if (connection.Definition.Category != DeviceCategory.Mouse ||
                keyCode is { } code &&
                    !RazerPrivateKeyCatalog.IsProfileSwitch(connection.Definition.ProductId, code) ||
                !connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead))
                return null;

            var current = await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
            if (SingleOnboardProfileProducts.Contains(connection.Definition.ProductId))
                return current;
            // Normal mode owns the key in firmware. Reading on release must not advance it twice.
            var softwareMode = await ReadProfileButtonSoftwareModeAsync(connection, token).ConfigureAwait(false);
            if (!softwareMode || !connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite))
            {
                if (current != 0) KeepOnboardSelection(connection.InstanceId, current);
                return current;
            }

            var ids = await GetOnboardProfileIdsAsync(connection, token).ConfigureAwait(false);
            if (ids is not { Count: > 1 }) return current;

            IReadOnlyList<byte> action = explicitAction ?? [0x04];
            if (explicitAction is null &&
                keyCode is { } pressedCode &&
                RazerSpecialKeyMap.TryResolveButtonId(connection.Definition.ProductId, pressedCode, out var buttonId))
            {
                var assignment = await GetButtonAssignmentCoreAsync(
                    connection, buttonId, hyperShift ? (byte)1 : (byte)0, token).ConfigureAwait(false);
                if (assignment.ButtonId != buttonId || assignment.Mode != (hyperShift ? 1 : 0))
                    throw new InvalidDataException("The device returned a different profile button assignment.");
                // A disabled or reassigned button must not regain its native action behind the user's back.
                if (assignment.FunctionId == RazerHidMappingFunctions.Profile)
                    action = assignment.Data;
                else if (assignment.FunctionId != RazerHidMappingFunctions.RazerKey ||
                    assignment.Data.Count != 1 || assignment.Data[0] != pressedCode)
                    return null;
            }
            var target = ResolveProfileButtonTarget(ids, current, action);
            if (target is null || target == current) return current;

            await SetActiveOnboardProfileIdAsync(connection, target.Value, token).ConfigureAwait(false);
            var actual = await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
            if (actual != target)
                throw new InvalidOperationException($"The device kept onboard profile {actual} instead of {target}.");
            KeepOnboardSelection(connection.InstanceId, actual);
            WriteDiagnostic(connection.Definition.ProductId,
                $"profile-button instance={connection.InstanceId} layer={(hyperShift ? 1 : 0)} from={current} to={actual}");
            return actual;
        }, cancellationToken);

    private async Task<bool> ReadProfileButtonSoftwareModeAsync(
        RazerHidDeviceConnection connection, CancellationToken token)
    {
        var dialect = _profileButtonModeDialect.GetValueOrDefault(connection.InstanceId,
            RazerHidStandardProtocol.UsesProtocol25DeviceMode(connection.Definition));
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var response = await ExecuteAsync(connection,
                    RazerHidStandardProtocol.GetDeviceMode(connection.Definition, dialect), token).ConfigureAwait(false);
                var mode = RazerHidStandardProtocol.ParseDeviceMode(response);
                if (mode > RazerHidStandardProtocol.DriverDeviceMode)
                    throw new InvalidDataException("The device did not report a valid device mode.");
                _profileButtonModeDialect[connection.InstanceId] = dialect;
                return mode == RazerHidStandardProtocol.DriverDeviceMode;
            }
            catch (Exception exception) when (attempt == 0 && !token.IsCancellationRequested &&
                exception is RazerCommandRejectedException or RazerDeviceTimeoutException or
                    RazerReportMismatchException or InvalidDataException or NotSupportedException)
            {
                // Private keys also exist on rzDevice30 mice whose mode is read through 01:82.
                dialect = !dialect;
            }
        }
    }

    internal static byte? ResolveProfileButtonTarget(
        IReadOnlyList<byte> ids, byte current, IReadOnlyList<byte> action)
    {
        var available = ids.Where(id => id != 0).Distinct().ToArray();
        var index = Array.IndexOf(available, current);
        if (index < 0 || action.Count == 0) return null;
        return action[0] switch
        {
            1 => available[Math.Min(index + 1, available.Length - 1)],
            2 => available[Math.Max(index - 1, 0)],
            3 when action.Count >= 2 && available.Contains(action[1]) => action[1],
            4 => available[(index + 1) % available.Length],
            5 => available[(index + available.Length - 1) % available.Length],
            _ => null,
        };
    }
}
