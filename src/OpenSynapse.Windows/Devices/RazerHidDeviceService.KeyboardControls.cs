using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // The knob is addressed by onboard profile id plus knob id 0x24. Every
    // keyboard with a command dial shares this pair.
    private const byte KeyboardKnobProfileId = RazerKnobProtocol.DefaultProfileId;
    private const byte KeyboardKnobId = RazerKnobProtocol.KnobId;

    private Task ExecuteKeyboardWriteAsync(RazerHidDeviceConnection connection, RazerHidRequest request,
        CancellationToken token) => WithMappingModeAsync(connection,
            () => ExecuteWithoutResultAsync(connection, request, token), token);

    private Task ExecuteKeyboardProfileWriteAsync(RazerHidDeviceConnection connection, byte profileId,
        bool mirrorActiveSlot, string command, Func<byte, byte[]> build, CancellationToken token,
        bool mirrorFirst = false, Func<Task>? beforeAttempt = null)
    {
        RequireReady(connection);
        var request = new RazerHidRequest(command, build(profileId));
        if (!mirrorActiveSlot || profileId <= 1 || !UsesOnboardProfilePointer(connection.Definition.ProductId))
        {
            return WithMappingModeAsync(connection, () =>
            {
                if (connection.Definition.ProductId == 0x02EB && _keypadTarget.Value?.Profile != profileId)
                    throw new InvalidOperationException("The keypad profile changed.");
                return ExecuteWithoutResultAsync(connection, request, token, beforeAttempt);
            }, token);
        }
        return RunExclusiveAsync(connection, ct => WithMappingModeAsync(connection, async () =>
        {
            // The 02B0 trace writes Mod Tap to slot 1 first; actuation and RT update the preset first.
            var live = new RazerHidRequest(command, build(1));
            Task ConfirmAsync() => ConfirmMirrorSlotAsync(connection, profileId, ct);
            await ExecuteWithoutResultAsync(connection, mirrorFirst ? live : request, ct, ConfirmAsync).ConfigureAwait(false);
            await ExecuteWithoutResultAsync(connection, mirrorFirst ? request : live, ct, ConfirmAsync).ConfigureAwait(false);
            await ConfirmAsync().ConfigureAwait(false);
        }, ct), token);
    }

    internal async Task ConfirmMirrorSlotAsync(RazerHidDeviceConnection connection, byte preset, CancellationToken token)
    {
        // A mapping pin or a previously observed slot cannot establish who owns slot 1 now.
        var active = await ReadOnboardProfilePointerActiveIdAsync(connection, token, allowCachedSlot: false).ConfigureAwait(false);
        if (active != preset)
            throw new RazerReportMismatchException($"Expected keyboard preset {preset}, but the device reported {active}.");
    }

    public async Task<RazerKnobConfiguration> GetKnobConfigurationAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        byte knobId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerKnobProtocol.CreateGetConfigurationRequest(
            MiddlewareTransactionId, profileId, knobId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_knob_get_configuration", request),
            cancellationToken).ConfigureAwait(false);
        return RazerKnobProtocol.ParseConfiguration(response, request);
    }

    public Task SetKnobConfigurationAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        byte knobId,
        IReadOnlyList<RazerKnobStage> stages,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        ArgumentNullException.ThrowIfNull(stages);
        return ExecuteKeyboardWriteAsync(connection,
            new RazerHidRequest("razer_knob_set_configuration",
                RazerKnobProtocol.CreateSetConfigurationRequest(
                    MiddlewareTransactionId, profileId, knobId, stages.ToArray())),
            cancellationToken);
    }

    public async Task<RazerKnobModeState> GetKnobModeAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        byte knobId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerKnobProtocol.CreateGetModeRequest(
            MiddlewareTransactionId, profileId, knobId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_knob_get_mode", request),
            cancellationToken).ConfigureAwait(false);
        return RazerKnobProtocol.ParseMode(response, request);
    }

    public Task SetKnobModeAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        byte knobId,
        RazerKnobStage stage,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteKeyboardWriteAsync(connection,
            new RazerHidRequest("razer_knob_set_mode",
                RazerKnobProtocol.CreateSetModeRequest(
                    MiddlewareTransactionId, profileId, knobId, stage)),
            cancellationToken);
    }

    public async Task<RazerCommandDialActiveMode> GetKnobActiveModeAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerOledProtocol.CreateGetCommandDialActiveModeRequest(
            MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_knob_get_active_mode", request),
            cancellationToken).ConfigureAwait(false);
        return RazerOledProtocol.ReadCommandDialActiveMode(response);
    }

    public Task SetKnobActiveModeAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        RazerKnobActiveMode mode,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_knob_set_active_mode",
                RazerOledProtocol.CreateSetCommandDialActiveModeRequest(
                    MiddlewareTransactionId,
                    profileId,
                    mode.ModeId,
                    mode.DisplayOrder,
                    mode.TotalEnabledFunctions)),
            cancellationToken);
    }

    public async Task<RazerCommandDialModeState> GetKnobModeStateAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerOledProtocol.CreateGetCommandDialModeStateRequest(
            MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_knob_get_mode_state", request),
            cancellationToken).ConfigureAwait(false);
        return RazerOledProtocol.ReadCommandDialModeState(response);
    }

    public Task SetKnobModeStateAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        ReadOnlyMemory<byte> flags,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_knob_set_mode_state",
                RazerOledProtocol.CreateSetCommandDialModeStateRequest(
                    MiddlewareTransactionId,
                    profileId,
                    flags.Span)),
            cancellationToken);
    }

    private static void CheckAnalogKeys(RazerHidDeviceConnection connection, IEnumerable<byte>? keys = null)
    {
        RequireReady(connection);
        var productId = connection.Definition.ProductId;
        if (AnalogKeyboardLayouts.IsSnapTapOnly(productId) || productId == 0x02EB &&
            keys?.Any(id => !RazerKeypadKeyCatalog.IsTartarusV2ProAnalogKey(id)) == true)
            throw new NotSupportedException("The input is not an analog switch.");
    }

    private Task<byte[]> ReadAnalogKeysAsync(RazerHidDeviceConnection connection, byte profile,
        RazerHidRequest request, CancellationToken token) => connection.Definition.ProductId != 0x02EB
        ? ExecuteAsync(connection, request, token)
        : WithMappingModeAsync(connection, () => _keypadTarget.Value?.Profile == profile
            ? ExecuteAsync(connection, request, token)
            : throw new InvalidOperationException("The keypad profile changed."), token, forWrite: false);

    public async Task<RazerAnalogKeyActuationTable> GetAnalogKeyActuationPointsAsync(RazerHidDeviceConnection connection,
        byte dataType, byte classId, IReadOnlyList<byte> keyIds, CancellationToken cancellationToken = default)
    {
        CheckAnalogKeys(connection, keyIds);
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyActuationPointRequest(
            MiddlewareTransactionId, dataType, classId, keyIds);
        var response = await ReadAnalogKeysAsync(connection, classId,
            new RazerHidRequest("razer_analog_get_actuation_points", request),
            cancellationToken).ConfigureAwait(false);
        var table = RazerAnalogKeyProtocol.ParseMultiAnalogKeyActuationPoints(response);
        if (table.DataType != dataType || table.ClassId != classId || table.Points.Count != keyIds.Count ||
            !table.Points.Select(point => point.KeyId).ToHashSet().SetEquals(keyIds))
            throw new InvalidDataException("Unexpected actuation keys or profile.");
        return table;
    }

    public Task SetAnalogKeyActuationPointsAsync(RazerHidDeviceConnection connection, byte dataType, byte classId,
        IReadOnlyList<RazerAnalogActuationPoint> points, CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        CheckAnalogKeys(connection, points.Select(point => point.KeyId));
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, "razer_analog_set_actuation_points",
            profile =>
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"analog actuation write: profile=0x{profile:X2} type=0x{dataType:X2} keys={points.Count}");
                return RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyActuationPointRequest(
                    MiddlewareTransactionId, dataType, profile, points);
            }, cancellationToken);
    }

    public async Task<RazerAnalogKeyRapidTriggerTable> GetAnalogKeyRapidTriggersAsync(RazerHidDeviceConnection connection,
        byte dataType, byte classId, IReadOnlyList<byte> keyIds, CancellationToken cancellationToken = default)
    {
        CheckAnalogKeys(connection, keyIds);
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyRapidTriggerRequest(
            MiddlewareTransactionId, dataType, classId, keyIds);
        var response = await ReadAnalogKeysAsync(connection, classId,
            new RazerHidRequest("razer_analog_get_rapid_triggers", request),
            cancellationToken).ConfigureAwait(false);
        var table = RazerAnalogKeyProtocol.ParseMultiAnalogKeyRapidTriggers(response);
        if (table.DataType != dataType || table.ClassId != classId || table.Entries.Count != keyIds.Count ||
            !table.Entries.Select(entry => entry.KeyId).ToHashSet().SetEquals(keyIds))
            throw new InvalidDataException("Unexpected Rapid Trigger keys or profile.");
        return table;
    }

    public Task SetAnalogKeyRapidTriggersAsync(RazerHidDeviceConnection connection, byte dataType, byte classId,
        IReadOnlyList<RazerAnalogRapidTrigger> settings, CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        CheckAnalogKeys(connection, settings.Select(entry => entry.KeyId));
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, "razer_analog_set_rapid_triggers",
            profile =>
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"analog rapid-trigger write: profile=0x{profile:X2} type=0x{dataType:X2} keys={settings.Count}");
                return RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyRapidTriggerRequest(
                    MiddlewareTransactionId, dataType, profile, settings);
            }, cancellationToken);
    }

    public async Task<RazerAnalogKeyContinuousRapidTrigger> GetAnalogKeyContinuousRapidTriggerAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        CancellationToken cancellationToken = default)
    {
        CheckAnalogKeys(connection);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogKeyContinuousRapidTriggerRequest(
            MiddlewareTransactionId, classId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_continuous_rapid_trigger", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseAnalogKeyContinuousRapidTrigger(response);
    }

    public Task SetAnalogKeyContinuousRapidTriggerAsync(RazerHidDeviceConnection connection, byte classId,
        bool enabled, CancellationToken cancellationToken = default, bool mirrorActiveSlot = false) =>
        WriteContinuousRapidTriggerAsync(connection, classId, enabled, cancellationToken, mirrorActiveSlot);

    internal Task WriteContinuousRapidTriggerAsync(RazerHidDeviceConnection connection, byte classId, bool enabled,
        CancellationToken cancellationToken, bool mirrorActiveSlot = false, Func<Task>? beforeAttempt = null)
    {
        CheckAnalogKeys(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, "razer_analog_set_continuous_rapid_trigger",
            profile => RazerAnalogKeyProtocol.CreateSetAnalogKeyContinuousRapidTriggerRequest(
                MiddlewareTransactionId, profile, enabled), cancellationToken, beforeAttempt: beforeAttempt);
    }

    public async Task<RazerAnalogKeyModTapTable> GetAnalogKeyModTapAssignmentsAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        IReadOnlyList<byte> keyIds,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetMultiModTapKeyAssignmentRequest(
            MiddlewareTransactionId, classId, keyIds);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_mod_tap_assignments", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseMultiModTapKeyAssignments(response);
    }

    public Task SetAnalogKeyModTapAssignmentsAsync(RazerHidDeviceConnection connection, byte classId,
        IReadOnlyList<RazerAnalogModTapAssignment> assignments, CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false) =>
        ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, "razer_analog_set_mod_tap_assignments",
            profile => RazerAnalogKeyProtocol.CreateSetMultiModTapKeyAssignmentRequest(
                MiddlewareTransactionId, profile, assignments), cancellationToken, mirrorFirst: true);

    public async Task<RazerAnalogKeyAssignmentTable> GetAnalogKeyAssignmentsAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        IReadOnlyList<RazerAnalogKeyAssignmentSelector> selectors,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetMultiKeyAssignmentRequest(
            MiddlewareTransactionId, classId, selectors);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_key_assignments", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseMultiKeyAssignments(response);
    }

    public Task SetAnalogKeyAssignmentsAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        IReadOnlyList<RazerAnalogKeyAssignment> assignments,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteKeyboardWriteAsync(connection,
            new RazerHidRequest("razer_analog_set_key_assignments",
                RazerAnalogKeyProtocol.CreateSetMultiKeyAssignmentRequest(
                    MiddlewareTransactionId, classId, assignments)),
            cancellationToken);
    }

    public async Task<RazerAnalogKeyBottomDeadZone> GetAnalogKeyBottomDeadZoneAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        CancellationToken cancellationToken = default)
    {
        CheckAnalogKeys(connection);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogKeyBottomDeadZoneRequest(
            MiddlewareTransactionId, classId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_bottom_dead_zone", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseAnalogKeyBottomDeadZone(response);
    }

    public Task SetAnalogKeyBottomDeadZoneAsync(RazerHidDeviceConnection connection, byte classId,
        byte bottomDeadZone, CancellationToken cancellationToken = default, bool mirrorActiveSlot = false)
    {
        CheckAnalogKeys(connection);
        if (connection.Definition.ProductId == 0x02EB &&
            (!AnalogKeyboardLayouts.TryGet(0x02EB, out var layout) || !layout.BottomDeadZonePresets.Contains(bottomDeadZone)))
            throw new ArgumentOutOfRangeException(nameof(bottomDeadZone));
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, "razer_analog_set_bottom_dead_zone",
            profile => RazerAnalogKeyProtocol.CreateSetAnalogKeyBottomDeadZoneRequest(
                MiddlewareTransactionId, profile, bottomDeadZone), cancellationToken);
    }

    public async Task<byte> GetAnalogReportModeAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogReportModeRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_report_mode", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseAnalogReportMode(response);
    }

    public Task SetAnalogReportModeAsync(
        RazerHidDeviceConnection connection,
        byte reportMode,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteKeyboardWriteAsync(connection,
            new RazerHidRequest("razer_analog_set_report_mode",
                RazerAnalogKeyProtocol.CreateSetAnalogReportModeRequest(
                    MiddlewareTransactionId, reportMode)),
            cancellationToken);
    }

    public async Task<RazerAnalogKeyKillSwitch> GetKeyboardKillSwitchAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetKeyboardKillSwitchRequest(
            MiddlewareTransactionId, classId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_keyboard_get_kill_switch", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseKeyboardKillSwitch(response);
    }

    public Task SetKeyboardKillSwitchAsync(RazerHidDeviceConnection connection, byte classId, bool enabled,
        byte keyId1, byte keyId2, CancellationToken cancellationToken = default, bool mirrorActiveSlot = false) =>
        WriteSnapTapAsync(connection, new(classId, enabled, [new(keyId1, keyId2, 0)]), legacy: true,
            cancellationToken, mirrorActiveSlot);

    /// <summary>
    /// Only the 02D1 bundle has been checked through the native get/set call sites.
    /// Other products carrying the shared feature flag need their own call trace.
    /// </summary>
    internal static bool SupportsDynamicKeystrokeInterrupts(ushort productId) =>
        productId == 0x02D1;

    public async Task<RazerDynamicKeystrokeInterruptSettings> GetDynamicKeystrokeInterruptsAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        if (!SupportsDynamicKeystrokeInterrupts(connection.Definition.ProductId))
        {
            throw new NotSupportedException(
                "Dynamic keystroke interrupt settings are enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        var request = RazerAnalogKeyProtocol.CreateGetDynamicKeystrokeInterruptsRequest(
            MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_dynamic_keystroke_interrupts", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseDynamicKeystrokeInterrupts(response);
    }

    public Task SetDynamicKeystrokeInterruptsAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        bool enabled,
        RazerDynamicKeystrokeInterruptMode mode,
        IReadOnlyList<byte> keyIds,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        if (!SupportsDynamicKeystrokeInterrupts(connection.Definition.ProductId))
        {
            throw new NotSupportedException(
                "Dynamic keystroke interrupt settings are enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        return ExecuteKeyboardWriteAsync(connection,
            new RazerHidRequest("razer_analog_set_dynamic_keystroke_interrupts",
                RazerAnalogKeyProtocol.CreateSetDynamicKeystrokeInterruptsRequest(
                    MiddlewareTransactionId, profileId, enabled, mode, keyIds)),
            cancellationToken);
    }

    internal async Task ProbeKnobAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        ISet<RazerHidBackendCapability> result,
        CancellationToken cancellationToken)
    {
        if (definition.Category is not DeviceCategory.Keyboard)
        {
            return;
        }
        if (RazerKnobProtocol.GetModeTable(definition.ProductId) is null)
        {
            return;
        }

        var request = RazerKnobProtocol.CreateGetModeRequest(
            MiddlewareTransactionId, KeyboardKnobProfileId, KeyboardKnobId);
        if (await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "keyboard.knobMode", request, response =>
                {
                    _ = RazerKnobProtocol.ParseMode(response, request);
                    return true;
                }, cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.KnobRead);
            result.Add(RazerHidBackendCapability.KnobWrite);
        }
    }

    internal async Task ProbeAnalogKeyAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        ISet<RazerHidBackendCapability> result,
        CancellationToken cancellationToken)
    {
        if (definition.Category is not DeviceCategory.Keyboard || AnalogKeyboardLayouts.IsSnapTapOnly(definition.ProductId))
        {
            return;
        }

        // Known analog models keep their editor when the device is busy during discovery.
        if (!AnalogKeyboardLayouts.TryGet(definition.ProductId, out _))
        {
            var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyActuationPointRequest(
                MiddlewareTransactionId, dataType: 0x00, classId: 0x01, keyIds: [0x1F]);
            if (!await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                    "keyboard.analogKey", request, _ => true, cancellationToken).ConfigureAwait(false)) return;
        }
        result.Add(RazerHidBackendCapability.AnalogKeyRead);
        result.Add(RazerHidBackendCapability.AnalogKeyWrite);
    }

    internal async Task ProbeModTapAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        ISet<RazerHidBackendCapability> result,
        CancellationToken cancellationToken)
    {
        if (definition.Category is not DeviceCategory.Keyboard ||
            !RazerKeyboardModTap.IsHidProbeCandidate(definition.ProductId))
        {
            return;
        }

        var request = RazerAnalogKeyProtocol.CreateGetMultiModTapKeyAssignmentRequest(
            MiddlewareTransactionId, classId: 0x01, keyIds: [62]);
        if (await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "keyboard.modTap", request, response =>
                {
                    var table = RazerAnalogKeyProtocol.ParseMultiModTapKeyAssignments(response);
                    return table.ClassId == 0x01 &&
                        table.Entries.Any(entry => entry.KeyId == 62);
                }, cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.ModTapRead);
            result.Add(RazerHidBackendCapability.ModTapWrite);
        }
    }
}
