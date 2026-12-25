using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // The knob is addressed by onboard profile id plus knob id 0x24. Every
    // keyboard with a command dial shares this pair.
    private const byte KeyboardKnobProfileId = RazerKnobProtocol.DefaultProfileId;
    private const byte KeyboardKnobId = RazerKnobProtocol.KnobId;

    private Task ExecuteKeyboardWriteAsync(
        RazerHidDeviceConnection connection,
        RazerHidRequest request,
        CancellationToken cancellationToken) =>
        WithMappingModeAsync(connection,
            () => ExecuteWithoutResultAsync(connection, request, cancellationToken),
            cancellationToken);

    private async Task ExecuteKeyboardProfileWriteAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        bool mirrorActiveSlot,
        Func<byte, CancellationToken, Task> write,
        CancellationToken cancellationToken,
        bool mirrorFirst = false)
    {
        // Pointer-based Huntsman boards apply the live working copy in slot 1;
        // replay and save transactions keep their explicit single-slot writes.
        // Both slots of a mirror write share one driver-mode session, so the
        // device switches 0x03 -> 0x00 once per toggle instead of twice.
        //
        // The Synapse USBPcap of 02B0 (2026-12-25) shows Mod Tap writes going to
        // profile 1 first and the active preset second, while actuation and rapid
        // trigger go active-first. Mirror the Mod Tap ordering: the firmware keeps
        // the last-applied working copy in profile 1 and needs it updated before
        // the preset write settles.
        await WithMappingModeAsync(connection, async () =>
        {
            var mirror = mirrorActiveSlot && profileId > 1 &&
                UsesOnboardProfilePointer(connection.Definition.ProductId);
            if (mirror && mirrorFirst)
            {
                await write(1, cancellationToken).ConfigureAwait(false);
            }
            await write(profileId, cancellationToken).ConfigureAwait(false);
            if (mirror && !mirrorFirst)
            {
                await write(1, cancellationToken).ConfigureAwait(false);
            }
        }, cancellationToken).ConfigureAwait(false);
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

    public async Task<RazerAnalogKeyActuationTable> GetAnalogKeyActuationPointsAsync(
        RazerHidDeviceConnection connection,
        byte dataType,
        byte classId,
        IReadOnlyList<byte> keyIds,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyActuationPointRequest(
            MiddlewareTransactionId, dataType, classId, keyIds);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_actuation_points", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseMultiAnalogKeyActuationPoints(response);
    }

    public Task SetAnalogKeyActuationPointsAsync(
        RazerHidDeviceConnection connection,
        byte dataType,
        byte classId,
        IReadOnlyList<RazerAnalogActuationPoint> points,
        CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, (profile, token) =>
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"analog actuation write: profile=0x{profile:X2} type=0x{dataType:X2} keys={points.Count}");
            return ExecuteKeyboardWriteAsync(connection,
                new RazerHidRequest("razer_analog_set_actuation_points",
                    RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyActuationPointRequest(
                        MiddlewareTransactionId, dataType, profile, points)),
                token);
        }, cancellationToken);
    }

    public async Task<RazerAnalogKeyRapidTriggerTable> GetAnalogKeyRapidTriggersAsync(
        RazerHidDeviceConnection connection,
        byte dataType,
        byte classId,
        IReadOnlyList<byte> keyIds,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyRapidTriggerRequest(
            MiddlewareTransactionId, dataType, classId, keyIds);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_rapid_triggers", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseMultiAnalogKeyRapidTriggers(response);
    }

    public Task SetAnalogKeyRapidTriggersAsync(
        RazerHidDeviceConnection connection,
        byte dataType,
        byte classId,
        IReadOnlyList<RazerAnalogRapidTrigger> settings,
        CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot, (profile, token) =>
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"analog rapid-trigger write: profile=0x{profile:X2} type=0x{dataType:X2} keys={settings.Count}");
            return ExecuteKeyboardWriteAsync(connection,
                new RazerHidRequest("razer_analog_set_rapid_triggers",
                    RazerAnalogKeyProtocol.CreateSetMultiAnalogKeyRapidTriggerRequest(
                        MiddlewareTransactionId, dataType, profile, settings)),
                token);
        }, cancellationToken);
    }

    public async Task<RazerAnalogKeyContinuousRapidTrigger> GetAnalogKeyContinuousRapidTriggerAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogKeyContinuousRapidTriggerRequest(
            MiddlewareTransactionId, classId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_continuous_rapid_trigger", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseAnalogKeyContinuousRapidTrigger(response);
    }

    public Task SetAnalogKeyContinuousRapidTriggerAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        bool enabled,
        CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot,
            (profile, token) => ExecuteKeyboardWriteAsync(connection,
                new RazerHidRequest("razer_analog_set_continuous_rapid_trigger",
                    RazerAnalogKeyProtocol.CreateSetAnalogKeyContinuousRapidTriggerRequest(
                        MiddlewareTransactionId, profile, enabled)),
                token),
            cancellationToken);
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

    public Task SetAnalogKeyModTapAssignmentsAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        IReadOnlyList<RazerAnalogModTapAssignment> assignments,
        CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot,
            (profile, token) =>
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"analog mod tap write: profile=0x{profile:X2} keys={assignments.Count}");
                return ExecuteKeyboardWriteAsync(connection,
                    new RazerHidRequest("razer_analog_set_mod_tap_assignments",
                        RazerAnalogKeyProtocol.CreateSetMultiModTapKeyAssignmentRequest(
                            MiddlewareTransactionId, profile, assignments)),
                    token);
            },
            cancellationToken,
            mirrorFirst: true);
    }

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
        RequireReady(connection);
        var request = RazerAnalogKeyProtocol.CreateGetAnalogKeyBottomDeadZoneRequest(
            MiddlewareTransactionId, classId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_analog_get_bottom_dead_zone", request),
            cancellationToken).ConfigureAwait(false);
        return RazerAnalogKeyProtocol.ParseAnalogKeyBottomDeadZone(response);
    }

    public Task SetAnalogKeyBottomDeadZoneAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        byte bottomDeadZone,
        CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot,
            (profile, token) => ExecuteKeyboardWriteAsync(connection,
                new RazerHidRequest("razer_analog_set_bottom_dead_zone",
                    RazerAnalogKeyProtocol.CreateSetAnalogKeyBottomDeadZoneRequest(
                        MiddlewareTransactionId, profile, bottomDeadZone)),
                token),
            cancellationToken);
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

    public Task SetKeyboardKillSwitchAsync(
        RazerHidDeviceConnection connection,
        byte classId,
        bool enabled,
        byte keyId1,
        byte keyId2,
        CancellationToken cancellationToken = default,
        bool mirrorActiveSlot = false)
    {
        RequireReady(connection);
        return ExecuteKeyboardProfileWriteAsync(connection, classId, mirrorActiveSlot,
            (profile, token) => ExecuteKeyboardWriteAsync(connection,
                new RazerHidRequest("razer_keyboard_set_kill_switch",
                    RazerAnalogKeyProtocol.CreateSetKeyboardKillSwitchRequest(
                        MiddlewareTransactionId, profile, enabled, keyId1, keyId2)),
                token),
            cancellationToken);
    }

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
        if (definition.Category is not DeviceCategory.Keyboard)
        {
            return;
        }

        // Known analog models keep their editor when the device is busy during discovery.
        if (AnalogKeyboardLayouts.TryGet(definition.ProductId, out _))
        {
            result.Add(RazerHidBackendCapability.AnalogKeyRead);
            result.Add(RazerHidBackendCapability.AnalogKeyWrite);
            return;
        }
        // Report mode is an 8KHz-era command; discover other analog models through actuation.
        var request = RazerAnalogKeyProtocol.CreateGetMultiAnalogKeyActuationPointRequest(
            MiddlewareTransactionId, dataType: 0x00, classId: 0x01, keyIds: [0x1F]);
        if (await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "keyboard.analogKey", request, _ => true,
                cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.AnalogKeyRead);
            result.Add(RazerHidBackendCapability.AnalogKeyWrite);
        }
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
