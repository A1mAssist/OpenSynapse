using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // Firmware that rejects the 00:84 mode read cannot be switched into driver mode,
    // so remember it instead of failing (and re-logging) every mapping operation.
    private readonly ConcurrentDictionary<string, bool> _mappingModeUnavailable =
        new(StringComparer.OrdinalIgnoreCase);
    // A mapping table that rejected a full read is not retried by every refresh.
    // The explicit mapping read clears this so a user-initiated retry still works.
    private readonly ConcurrentDictionary<string, bool> _mappingReadUnavailable =
        new(StringComparer.OrdinalIgnoreCase);
    // Tartarus firmware can answer the 00:84 mode read with a payload that cannot be
    // parsed, but still switches modes through 00:04. Remember that so later rows skip it.
    private readonly ConcurrentDictionary<string, bool> _mappingModeBlind =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool> _mappingProfileReadUnavailable =
        new(StringComparer.OrdinalIgnoreCase);
    // Mapping reads and writes must stay on the slot that was active before any
    // driver-mode switch. Firmware can report profile 1 while in driver mode.
    private readonly object _pinnedMappingSlotsSync = new();
    private readonly Dictionary<string, PinnedMappingSlot> _pinnedMappingSlots =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed class PinnedMappingSlot(byte slot)
    {
        internal byte Slot { get; } = slot;
        internal int Leases { get; set; } = 1;
        internal TaskCompletionSource? RestoreCompletion { get; set; }
    }

    private readonly record struct MappingSlotPin(byte Slot, PinnedMappingSlot? Entry)
    {
        internal bool Pinned => Entry is not null;
    }
    /// <summary>
    /// Mapping tables are keyed by the profile the device is actually on. Profile 1 is
    /// only the table for a device that has a single onboard slot. A multi-slot device
    /// must confirm its active slot; guessing profile 1 would write the wrong table.
    /// </summary>
    private async Task<byte> ResolveMappingProfileIdAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken,
        bool allowFallback = true)
    {
        // A profile operation may never fall back to slot 1 or follow a physical
        // slot change partway through its table, even if an optional read failed.
        if (_requiredMappingSlots.TryGetValue(connection, out var expected))
        {
            await VerifyKeyboardMappingSlotAsync(connection, expected, cancellationToken).ConfigureAwait(false);
            return expected;
        }
        if (TryGetPinnedMappingSlot(connection, out var pinnedSlot))
        {
            return pinnedSlot;
        }
        // A single onboard profile is always id 1. Reading it only risks a
        // rejection such as the Naga V2 HyperSpeed's 05:84 response.
        if (SingleOnboardProfileProducts.Contains(connection.Definition.ProductId) ||
            !connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead))
        {
            return RazerHidMappingProtocol.ProfileId;
        }
        // A mouse held in driver mode by the private-key runtime cannot be trusted to
        // answer 05:84 consistently. Use the last slot confirmed by the device/UI.
        if (connection.Definition.Category == DeviceCategory.Mouse &&
            RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId) &&
            TryGetConfirmedOnboardProfileSlot(connection, out var heldSlot))
        {
            return heldSlot;
        }
        if (allowFallback && _mappingProfileReadUnavailable.ContainsKey(connection.InstanceId))
        {
            if (connection.Definition.Category != DeviceCategory.Mouse)
            {
                return RazerHidMappingProtocol.ProfileId;
            }
            return ConfirmedMappingProfileIdOrThrow(connection, "The active onboard profile is unavailable.");
        }

        byte profileId;
        try
        {
            profileId = await GetActiveOnboardProfileIdAsync(connection, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (allowFallback && exception is (RazerDeviceTimeoutException or
            RazerCommandRejectedException or NotSupportedException or InvalidOperationException))
        {
            // A rejected optional query must not consume every row's rollback budget.
            // Only suppress it for this session; a later mode/connection may answer it.
            if (_mappingModeSessions.ContainsKey(connection.InstanceId) &&
                exception is RazerCommandRejectedException or NotSupportedException)
                _mappingProfileReadUnavailable.TryAdd(connection.InstanceId, true);
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping.activeProfile read failed: {exception.Message}");
            if (connection.Definition.Category != DeviceCategory.Mouse)
            {
                return RazerHidMappingProtocol.ProfileId;
            }
            if (!TryGetConfirmedOnboardProfileSlot(connection, out var confirmed))
            {
                throw new InvalidDataException(
                    "The active onboard profile could not be confirmed; refusing to use profile 1.", exception);
            }
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping.activeProfile using last confirmed profile {confirmed}");
            return confirmed;
        }

        // Profile ids are one-based; a zero answer means the read did not resolve a table.
        if (profileId != 0)
        {
            return profileId;
        }
        if (connection.Definition.Category != DeviceCategory.Mouse)
        {
            if (!allowFallback)
            {
                throw new InvalidDataException("The device did not report an active onboard profile.");
            }
            return RazerHidMappingProtocol.ProfileId;
        }
        if (!allowFallback)
        {
            throw new InvalidDataException("The device did not report an active onboard profile.");
        }
        if (TryGetConfirmedOnboardProfileSlot(connection, out var lastKnown))
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping.activeProfile returned no slot; using last confirmed profile {lastKnown}");
            return lastKnown;
        }
        return ConfirmedMappingProfileIdOrThrow(connection, "The device did not report an active onboard profile.");
    }

    private static bool SupportsMappingSlotPin(RazerHidDeviceConnection connection) =>
        connection.Definition.Category switch
        {
            DeviceCategory.Mouse => !SingleOnboardProfileProducts.Contains(connection.Definition.ProductId) &&
                connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead) &&
                connection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite),
            DeviceCategory.Keyboard => SupportsKeyboardMappingSlots(connection),
            _ => false,
        };

    private bool TryGetPinnedMappingSlot(RazerHidDeviceConnection connection, out byte slot)
    {
        lock (_pinnedMappingSlotsSync)
        {
            if (_pinnedMappingSlots.TryGetValue(connection.InstanceId, out var pin))
            {
                slot = pin.Slot;
                return true;
            }
        }
        slot = 0;
        return false;
    }

    private bool TryGetConfirmedOnboardProfileSlot(RazerHidDeviceConnection connection, out byte slot)
    {
        if (_observedOnboardProfiles.TryGetValue(connection.InstanceId, out slot) && slot != 0)
        {
            return true;
        }
        if (_manualOnboardProfiles.TryGetValue(connection.InstanceId, out slot) && slot != 0)
        {
            return true;
        }
        slot = 0;
        return false;
    }

    private byte ConfirmedMappingProfileIdOrThrow(RazerHidDeviceConnection connection, string message) =>
        TryGetConfirmedOnboardProfileSlot(connection, out var confirmed)
            ? confirmed
            : throw new InvalidDataException(message);

    private async Task<MappingSlotPin> PinMappingSlotAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (!SupportsMappingSlotPin(connection) ||
            connection.Definition.Category == DeviceCategory.Keyboard && _requiredMappingSlots.ContainsKey(connection))
        {
            return default;
        }

        while (true)
        {
            Task? restoreWait = null;
            lock (_pinnedMappingSlotsSync)
            {
                if (_pinnedMappingSlots.TryGetValue(connection.InstanceId, out var existing))
                {
                    if (existing.RestoreCompletion is null)
                    {
                        existing.Leases++;
                        return new MappingSlotPin(existing.Slot, existing);
                    }
                    restoreWait = existing.RestoreCompletion.Task;
                }
            }
            if (restoreWait is not null)
            {
                await restoreWait.WaitAsync(cancellationToken).ConfigureAwait(false);
                continue;
            }

            byte slot;
            var driverModeHeld = RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId);
            if (driverModeHeld && TryGetConfirmedOnboardProfileSlot(connection, out var knownHeldSlot))
            {
                slot = knownHeldSlot;
            }
            else
            {
                var driverMode = false;
                if (RequiresMappingDriverMode(connection) || driverModeHeld)
                {
                    try
                    {
                        driverMode = await ReadMappingDeviceModeAsync(connection, cancellationToken).ConfigureAwait(false)
                            == RazerHidStandardProtocol.DriverDeviceMode;
                    }
                    catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or
                        RazerCommandRejectedException or RazerDeviceTimeoutException or RazerReportMismatchException)
                    {
                        // A firmware that rejects the mode read can still answer the active profile.
                    }
                }
                if (driverMode && TryGetConfirmedOnboardProfileSlot(connection, out var knownDriverSlot))
                {
                    slot = knownDriverSlot;
                }
                else if (driverMode)
                {
                    throw new InvalidDataException(
                        "The device is in driver mode and its active onboard profile has not been confirmed.");
                }
                else
                {
                    try
                    {
                        slot = await GetActiveOnboardProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is RazerDeviceTimeoutException or
                        RazerCommandRejectedException or NotSupportedException or InvalidOperationException or
                        RazerReportMismatchException or IOException)
                    {
                        if (!TryGetConfirmedOnboardProfileSlot(connection, out slot))
                        {
                            throw new InvalidDataException(
                                "The active onboard profile could not be confirmed before writing mappings.", exception);
                        }
                    }
                }
            }

            if (slot == 0 && !TryGetConfirmedOnboardProfileSlot(connection, out slot))
            {
                throw new InvalidDataException(
                    "The active onboard profile could not be confirmed before writing mappings.");
            }

            lock (_pinnedMappingSlotsSync)
            {
                if (_pinnedMappingSlots.TryGetValue(connection.InstanceId, out var raced))
                {
                    if (raced.RestoreCompletion is null)
                    {
                        raced.Leases++;
                        return new MappingSlotPin(raced.Slot, raced);
                    }
                    restoreWait = raced.RestoreCompletion.Task;
                }
                else
                {
                    var pin = new PinnedMappingSlot(slot);
                    _pinnedMappingSlots.Add(connection.InstanceId, pin);
                    return new MappingSlotPin(slot, pin);
                }
            }
            await restoreWait!.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<Exception?> ReleaseMappingSlotAsync(
        RazerHidDeviceConnection connection,
        MappingSlotPin pin,
        Exception? failure)
    {
        if (!pin.Pinned)
        {
            return null;
        }

        PinnedMappingSlot? restore = null;
        lock (_pinnedMappingSlotsSync)
        {
            if (_pinnedMappingSlots.TryGetValue(connection.InstanceId, out var current) &&
                ReferenceEquals(current, pin.Entry) &&
                --current.Leases == 0 && current.RestoreCompletion is null)
            {
                current.RestoreCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
                restore = current;
            }
        }
        if (restore is null)
        {
            return null;
        }

        try
        {
            await RestoreMappingSlotAsync(connection, pin.Slot, CancellationToken.None)
                .ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            if (failure is not null)
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"mapping slot restore failed: {exception.Message}");
                return null;
            }
            return exception;
        }
        finally
        {
            TaskCompletionSource? completion;
            lock (_pinnedMappingSlotsSync)
            {
                if (_pinnedMappingSlots.TryGetValue(connection.InstanceId, out var current) &&
                    ReferenceEquals(current, restore))
                {
                    _pinnedMappingSlots.Remove(connection.InstanceId);
                }
                completion = restore.RestoreCompletion;
                restore.RestoreCompletion = null;
            }
            completion?.TrySetResult();
        }
    }

    private async Task RestoreMappingSlotAsync(
        RazerHidDeviceConnection connection,
        byte expected,
        CancellationToken cancellationToken)
    {
        if (!SupportsMappingSlotPin(connection) ||
            RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId))
        {
            return;
        }

        byte actual;
        try
        {
            actual = await ReadActiveOnboardProfileFromDeviceAsync(
                connection, cancellationToken, observe: false).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RazerDeviceTimeoutException or
            RazerCommandRejectedException or NotSupportedException or InvalidOperationException or
            RazerReportMismatchException or IOException)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping slot verify failed after save: {exception.Message}");
            actual = 0;
        }
        if (actual == expected)
        {
            return;
        }

        await SetActiveOnboardProfileIdAsync(connection, expected, cancellationToken).ConfigureAwait(false);
        var verified = await ReadActiveOnboardProfileFromDeviceAsync(
            connection, cancellationToken, observe: false).ConfigureAwait(false);
        if (verified != expected)
        {
            throw new InvalidOperationException(
                $"The device kept onboard profile {verified} instead of {expected} after saving mappings.");
        }
        KeepOnboardSelection(connection.InstanceId, expected);
        WriteDiagnostic(connection.Definition.ProductId,
            $"mapping restored active onboard profile {expected} after mode switch");
    }

    /// <summary>
    /// Resolves the live active profile for the analog-key short commands, which
    /// use the same profile slot as the mapping table.
    /// </summary>
    public Task<byte> ResolveActiveProfileIdAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default) =>
        ResolveMappingProfileIdAsync(connection, cancellationToken);

    /// <summary>Disables the optional fallback when a write must target a verified active slot.</summary>
    public Task<byte> ResolveActiveProfileIdAsync(
        RazerHidDeviceConnection connection,
        bool allowFallback,
        CancellationToken cancellationToken = default) =>
        ResolveMappingProfileIdAsync(connection, cancellationToken, allowFallback);

    public Task<RazerHidButtonAssignment> GetButtonAssignmentAsync(
        RazerHidDeviceConnection connection,
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default) =>
        RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null
        ? GetLegacyMouseAssignmentAsync(connection, buttonId, mode, cancellationToken)
        : RunExclusiveCoreAsync(connection, _ => WithMappingModeAsync(connection,
            () => GetButtonAssignmentCoreAsync(connection, buttonId, mode, cancellationToken),
            cancellationToken, forWrite: false), cancellationToken, reserveMouseMapping: false);

    /// <summary>
    /// Multi-key keyboards read up to eight {keyId, mode} slots per 0x9E request,
    /// as Synapse does; per-key 0x9E reads hold the HID channel for ~5s and starve
    /// software lighting. Returns null when this device uses another mapping table.
    /// </summary>
    public async Task<IReadOnlyDictionary<byte, RazerHidButtonAssignment>?> GetButtonAssignmentsAsync(
        RazerHidDeviceConnection connection,
        IReadOnlyList<byte> buttonIds,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        if (!UsesMultiKeyAssignments(connection) || buttonIds.Count == 0)
            return null;
        return await RunExclusiveCoreAsync(connection, _ => WithMappingModeAsync(connection,
            () => GetButtonAssignmentsCoreAsync(connection, buttonIds, mode, cancellationToken),
            cancellationToken, forWrite: false), cancellationToken, reserveMouseMapping: false)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<byte, RazerHidButtonAssignment>> GetButtonAssignmentsCoreAsync(
        RazerHidDeviceConnection connection,
        IReadOnlyList<byte> buttonIds,
        byte mode,
        CancellationToken cancellationToken)
    {
        var profileId = await ResolveMappingProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
        var requested = buttonIds.Where(id => id != 0).Distinct().ToArray();
        var assignments = new Dictionary<byte, RazerHidButtonAssignment>(requested.Length);
        // Dial ids live in the single-assignment table, so the batch skips them and
        // the per-key pass below reads them through their own command.
        var batchable = requested.Where(id =>
            !RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(connection.Definition.ProductId, id, out _)).ToArray();
        for (var start = 0; start < batchable.Length; start += 8)
        {
            var batch = batchable.Skip(start).Take(8).ToArray();
            try
            {
                var response = await ExecuteAsync(connection,
                    RazerHidMappingProtocol.GetMultiKeyAssignments(profileId, batch, mode),
                    cancellationToken).ConfigureAwait(false);
                foreach (var assignment in
                    RazerHidMappingProtocol.ParseMultiKeyAssignments(response, batch, mode))
                {
                    assignments[assignment.Key] = assignment.Value;
                }
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or
                InvalidOperationException)
            {
                // A rejected batch is retried as single-key reads below; one key the
                // firmware refuses must not hide the other seven.
                WriteDiagnostic(connection.Definition.ProductId,
                    $"mapping.multiKey batch failed: {exception.Message}");
            }
        }

        foreach (var id in requested.Where(id => !assignments.ContainsKey(id)))
        {
            try
            {
                assignments[id] = await GetButtonAssignmentCoreAsync(
                    connection, id, mode, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is InvalidDataException or NotSupportedException or
                InvalidOperationException)
            {
                // The page reports the key as unreadable, exactly as a single read would.
                WriteDiagnostic(connection.Definition.ProductId,
                    $"mapping.multiKey fallback 0x{id:X2} failed: {exception.Message}");
            }
        }
        return assignments;
    }

    private async Task<RazerHidButtonAssignment> GetButtonAssignmentCoreAsync(
        RazerHidDeviceConnection connection,
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken)
    {
        ValidateKeypadFirmwareInput(connection, buttonId, mode);
        if (UsesHostKeypadMapping(connection))
        {
            var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
            return runtime.GetAssignment(buttonId, mode);
        }

        if (RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(
                connection.Definition.ProductId, buttonId, out var dialButtonId))
        {
            var dialProfileId = await ResolveMappingProfileIdAsync(
                connection, cancellationToken).ConfigureAwait(false);
            return RazerHidMappingProtocol.ParseAssignment(
                await ReadAssignmentReportAsync(connection,
                    RazerHidMappingProtocol.GetAssignment(dialProfileId, dialButtonId, mode),
                    cancellationToken).ConfigureAwait(false));
        }

        var profileId = await ResolveMappingProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
        if (UsesMultiKeyAssignments(connection))
        {
            try
            {
                return RazerHidMappingProtocol.ParseMultiKeyAssignment(
                    await ExecuteAsync(connection,
                        RazerHidMappingProtocol.GetMultiKeyAssignment(profileId, buttonId, mode),
                        cancellationToken).ConfigureAwait(false),
                    buttonId, mode);
            }
            catch (NotSupportedException) when (connection.Definition.ProductId == 0x02A7 && buttonId == 0xD0)
            {
                // This TKL macro button can reject 0x9E; read the single-key table paired with its 0x0D write.
                var single = RazerHidMappingProtocol.ParseAssignment(await ReadAssignmentReportAsync(connection,
                    RazerHidMappingProtocol.GetKeyAssignment(profileId, buttonId, mode),
                    cancellationToken).ConfigureAwait(false));
                if (single.ButtonId != buttonId || single.Mode != mode)
                    throw new InvalidDataException(
                        $"RazerHid did not return key 0x{buttonId:X2} layer {mode} in the single-key assignment table.");
                return single;
            }
        }

        if (UsesAnalogKeyAssignments(connection))
        {
            return RazerHidMappingProtocol.ParseAnalogAssignment(await ReadAssignmentReportAsync(connection,
                RazerHidMappingProtocol.GetAnalogKeyAssignment(profileId, buttonId, mode), cancellationToken)
                .ConfigureAwait(false));
        }

        var request = UsesKeyAssignments(connection)
            ? RazerHidMappingProtocol.GetKeyAssignment(profileId, buttonId, mode)
            : RazerHidMappingProtocol.GetAssignment(profileId, buttonId, mode);
        var response = await ReadAssignmentReportAsync(connection, request, cancellationToken).ConfigureAwait(false);
        var assignment = RazerHidMappingProtocol.ParseAssignment(response);
        if (connection.Definition.Category == DeviceCategory.Mouse &&
            (assignment.ButtonId != buttonId || assignment.Mode != mode))
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"mapping.assignment echo differs: profile=0x{profileId:X2}, " +
                $"requested button=0x{buttonId:X2} layer={mode}, " +
                $"returned button=0x{assignment.ButtonId:X2} layer={assignment.Mode}; " +
                $"payload={Convert.ToHexString(response.AsSpan(RazerFeatureReport.ArgumentsOffset, response[6]))}");
            // Synapse keys mouse assignments by the request; firmware need not echo the button and layer.
            assignment = assignment with { ButtonId = buttonId, Mode = mode };
        }
        return assignment;
    }

    // Keyboards act on the key table; the button table accepts writes but never
    // drives a key press. Analog keyboards keep a separate table with the actuation band.
    // Synapse's OBM engine makes the same split.
    private static bool UsesKeyAssignments(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Keyboard;

    // 0266/0282 Huntsman analog read the key table with the actuation band through 0x92/0x12.
    private static bool UsesAnalogKeyAssignments(RazerHidDeviceConnection connection) =>
        connection.Definition.ProductId is 0x0266 or 0x0282;

    // Huntsman V3 Pro firmware rejects 0x8D for modifiers and navigation keys.
    // 02A5's BlackWidow OBM engine also reads every key through 0x9E; only 65 of
    // its 81 keys answer 0x8D. 02EB's keypad engine reads 0x9E as well.
    private static bool UsesMultiKeyAssignments(RazerHidDeviceConnection connection) =>
        connection.Definition.ProductId is 0x02A5 or 0x02A6 or 0x02A7 or 0x02B0 or 0x02CF or 0x02EB;

    // Synapse switches these keyboards to driver mode before its mapping page. In normal
    // mode the 02EB answers 0x05 and the Huntsman V3 Pro family answers
    // 0x01 busy for the OBM tables, which looks like a dead device.
    private static bool RequiresMappingDriverMode(RazerHidDeviceConnection connection) =>
        // The Basilisk V3 Pro pair accepts an OBM write in normal mode but keeps
        // applying the old assignment until the host switches to driver mode.
        connection.Definition.ProductId is 0x00AA or 0x00AB or
            0x02A6 or 0x02A7 or 0x02B0 or 0x02CF or 0x02EB;

    // 02A6/02A7/02B0/02CF/02EB reject the 00:84 mode read but still need
    // driver mode for their OBM and analog-key writes.
    private static bool UsesBlindMappingDriverMode(RazerHidDeviceConnection connection) =>
        connection.Definition.ProductId is 0x02A6 or 0x02A7 or
            0x02B0 or 0x02CF or 0x02EB;

    // Huntsman V3 Pro runs the OBM engine with analogKeyboard=false: it reads the
    // multi-key table but writes through the normal 0x0D key command. 02EB's keypad
    // engine similarly reads 0x9E and writes single assignments through 0x0D.
    private static bool WritesMultiKeyThroughKeyTable(RazerHidDeviceConnection connection) =>
        connection.Definition.ProductId is 0x02A5 or 0x02A6 or 0x02A7 or 0x02B0 or 0x02CF or 0x02EB;

    public async Task SetButtonAssignmentAsync(
        RazerHidDeviceConnection connection,
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        if (RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
        {
            await SetLegacyMouseAssignmentAsync(connection, buttonId, mode, functionId, data, cancellationToken).ConfigureAwait(false);
            return;
        }
        using var access = await ReserveMouseMappingAccessAsync(connection, forWrite: true, cancellationToken)
            .ConfigureAwait(true);
        await RunExclusiveAsync(connection, token => SetButtonAssignmentCoreAsync(
            connection, buttonId, mode, functionId, data, token), cancellationToken).ConfigureAwait(false);
    }

    private async Task SetButtonAssignmentCoreAsync(
        RazerHidDeviceConnection connection,
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default)
    {
        ValidateKeypadFirmwareInput(connection, buttonId, mode);
        if (UsesHostKeypadMapping(connection))
        {
            var assignment = new RazerHidButtonAssignment(buttonId, mode, functionId, data);
            RazerKeypadInputCatalog.ValidateAssignment(assignment, connection.Definition.ProductId);
            var runtime = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
            await runtime.SetAssignmentAsync(assignment, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Persistent driver mode belongs to the prepared mouse host session.
        // Devices needing it only for an OBM transaction use the scope below.
        // A bare modifier is [bit, 0] on NKRO products and [0, usage] elsewhere; the device
        // also decides what the read-back comparison must expect.
        data = RazerHidMappingActions.NormalizeKeyData(
            functionId, data, connection.Definition.ProductId);

        var slotPin = await PinMappingSlotAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        Exception? failure = null;
        Exception? restoreFailure = null;
        try
        {
            await WithMappingModeAsync(connection, async () =>
            {
            var profileId = await ResolveMappingProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
            if (RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(
                    connection.Definition.ProductId, buttonId, out var dialButtonId))
            {
                await ExecuteWithoutResultAsync(connection,
                    RazerHidMappingProtocol.SetAssignment(
                        profileId, dialButtonId, mode, functionId, data.ToArray()),
                    cancellationToken).ConfigureAwait(false);
                var dialApplied = await GetButtonAssignmentCoreAsync(
                    connection, buttonId, mode, cancellationToken).ConfigureAwait(false);
                if (dialApplied.FunctionId != functionId || !dialApplied.Data.SequenceEqual(data))
                {
                    throw new InvalidOperationException(
                        "The device kept a different dial assignment.");
                }

                return;
            }

            RazerHidRequest request;
            if (UsesMultiKeyAssignments(connection))
            {
                request = WritesMultiKeyThroughKeyTable(connection)
                    ? RazerHidMappingProtocol.SetKeyAssignment(
                        profileId, buttonId, mode, functionId, data.ToArray())
                    : RazerHidMappingProtocol.SetMultiKeyAssignment(
                        profileId, buttonId, mode, functionId, data.ToArray());
            }
            else if (UsesAnalogKeyAssignments(connection))
            {
                // Preserve the key's actuation band; changing it would alter how the key feels.
                var current = await GetButtonAssignmentCoreAsync(connection, buttonId, mode, cancellationToken)
                    .ConfigureAwait(false);
                request = RazerHidMappingProtocol.SetAnalogKeyAssignment(profileId, buttonId, mode,
                    current.ThresholdL, current.ThresholdH, functionId, data.ToArray());
            }
            else
            {
                request = UsesKeyAssignments(connection)
                    ? RazerHidMappingProtocol.SetKeyAssignment(profileId, buttonId, mode, functionId, data.ToArray())
                    : RazerHidMappingProtocol.SetAssignment(profileId, buttonId, mode, functionId, data.ToArray());
            }
            await ExecuteWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
            var applied = await GetButtonAssignmentCoreAsync(connection, buttonId, mode, cancellationToken)
                .ConfigureAwait(false);
            if (applied.FunctionId != functionId || !applied.Data.SequenceEqual(data))
            {
                throw new InvalidOperationException(
                    "The device kept a different button assignment. Reconnect it over its 2.4 GHz " +
                    "receiver or USB cable, then retry; Bluetooth links cannot write onboard mappings.");
            }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            failure = exception;
            throw;
        }
        finally
        {
            restoreFailure = await ReleaseMappingSlotAsync(connection, slotPin, failure)
                .ConfigureAwait(false);
        }
        if (restoreFailure is not null)
        {
            ExceptionDispatchInfo.Capture(restoreFailure).Throw();
        }
    }

    private async Task<(bool Supported, bool Unsupported)> ProbeKeyAssignmentAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        var unsupported = false;
        // Host keypads have no hardware OBM mapping table to probe.
        if (RazerKeypadInputCatalog.UsesHostMapping(definition.ProductId))
        {
            return (false, false);
        }

        var analog = definition.ProductId is 0x0266 or 0x0282;
        var multi = definition.ProductId is 0x02A5 or 0x02A6 or 0x02A7 or 0x02B0 or
            0x02CF or 0x02EB;
        // 02EB uses the generic firmware ids, starting with key 1.
        (bool Multi, byte Id)[] probes = definition.ProductId switch
        {
            0x02EB => [(true, 0x01)],
            _ => [(multi, (byte)0x02)],
        };

        // A deleted profile 1 must not hide the whole mapping page; ask which profile is live.
        byte activeProfile = 0;
        var activeRequest = RazerOnboardProfileProtocol.CreateGetActiveProfileIdRequest(MiddlewareTransactionId);
        _ = await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
            "mapping.activeProfile", activeRequest,
            response =>
            {
                activeProfile = RazerOnboardProfileProtocol.ParseProfileId(response, activeRequest);
                return true;
            }, cancellationToken, cacheSuccess: false).ConfigureAwait(false);
        byte[] profileIds = activeProfile != 0 && activeProfile != RazerHidMappingProtocol.ProfileId
            ? [activeProfile, RazerHidMappingProtocol.ProfileId]
            : [RazerHidMappingProtocol.ProfileId];

        foreach (var profileId in profileIds)
        foreach (var (useMulti, keyId) in probes)
        {
            WriteDiagnostic(definition.ProductId,
                $"mapping probe profile={profileId} key=0x{keyId:X2} multi={useMulti} analog={analog}");
            var assignment = useMulti
                ? RazerHidMappingProtocol.GetMultiKeyAssignment(
                    profileId, keyId, RazerHidMappingProtocol.NormalMode)
                : analog
                    ? RazerHidMappingProtocol.GetAnalogKeyAssignment(
                        profileId, keyId, RazerHidMappingProtocol.NormalMode)
                    : RazerHidMappingProtocol.GetKeyAssignment(
                        profileId, keyId, RazerHidMappingProtocol.NormalMode);
            if (await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                    "mapping.keyAssignment", assignment.Report,
                    response =>
                    {
                        if (useMulti)
                        {
                            _ = RazerHidMappingProtocol.ParseMultiKeyAssignment(
                                response, keyId, RazerHidMappingProtocol.NormalMode);
                        }
                        else if (analog)
                        {
                            _ = RazerHidMappingProtocol.ParseAnalogAssignment(response);
                        }
                        else
                        {
                            _ = RazerHidMappingProtocol.ParseAssignment(response);
                        }
                        return true;
                    }, cancellationToken,
                    observed: (_, error) => unsupported |= error is NotSupportedException)
                    .ConfigureAwait(false))
            {
                return (true, unsupported);
            }
        }

        return (false, unsupported);
    }

    public async Task<IReadOnlyList<byte>> GetMappingButtonIdsAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        if (_mappingReadUnavailable.ContainsKey(connection.InstanceId))
        {
            throw new NotSupportedException(
                "The device mapping table is unavailable for this session.");
        }

        try
        {
            return await WithMappingModeAsync(connection,
                () => GetMappingButtonIdsCoreAsync(connection, cancellationToken),
                cancellationToken, forWrite: false).ConfigureAwait(false);
        }
        catch (NotSupportedException)
        {
            _mappingReadUnavailable.TryAdd(connection.InstanceId, true);
            throw;
        }
    }

    internal void MarkMappingUnavailable(RazerHidDeviceConnection connection) =>
        _mappingReadUnavailable.TryAdd(connection.InstanceId, true);

    internal bool IsMappingUnavailable(RazerHidDeviceConnection connection) =>
        _mappingReadUnavailable.ContainsKey(connection.InstanceId);

    internal void ClearMappingUnavailable(RazerHidDeviceConnection connection) =>
        _mappingReadUnavailable.TryRemove(connection.InstanceId, out _);

    /// <summary>
    /// 02CF keeps the volume dial's rotation in the mouse/button table while its
    /// keys live in the firmware key table. Probe both rotation ids once; without
    /// this the page either hides the dial or invents two rows the device rejects.
    /// </summary>
    public Task<IReadOnlyList<byte>> GetDialButtonIdsAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken = default) =>
        WithMappingModeAsync(connection,
            () => GetDialButtonIdsCoreAsync(connection, mode, cancellationToken),
            cancellationToken, forWrite: false);

    private async Task<IReadOnlyList<byte>> GetDialButtonIdsCoreAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        CancellationToken cancellationToken)
    {
        if (connection.Definition.ProductId != 0x02CF)
        {
            return [];
        }

        var profileId = await ResolveMappingProfileIdAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        foreach (var id in RazerKeyboardExtraKeyCatalog.DialButtonIds)
        {
            _ = RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(
                connection.Definition.ProductId, id, out var protocolId);
            try
            {
                _ = RazerHidMappingProtocol.ParseAssignment(
                    await ExecuteAsync(connection,
                        RazerHidMappingProtocol.GetAssignment(profileId, protocolId, mode),
                        cancellationToken).ConfigureAwait(false));
            }
            catch (Exception exception) when (
                exception is NotSupportedException or InvalidDataException or
                    RazerCommandRejectedException or RazerDeviceTimeoutException)
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"mapping dial rotation 0x{id:X2} unavailable: {exception.Message}");
                return [];
            }
        }

        return RazerKeyboardExtraKeyCatalog.DialButtonIds;
    }

    private async Task<IReadOnlyList<byte>> GetMappingButtonIdsCoreAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        if (RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
        {
            _ = await GetLegacyMouseSessionAsync(connection, cancellationToken).ConfigureAwait(false);
            return RazerLegacyMouseMappingProtocol.ForProduct(connection.Definition.ProductId).ButtonIds;
        }
        if (UsesHostKeypadMapping(connection))
        {
            _ = await GetKeypadRuntimeAsync(connection, cancellationToken).ConfigureAwait(false);
            return RazerKeypadInputCatalog.GetButtonIds(connection.Definition.ProductId);
        }

        if (connection.Definition.ProductId == 0x02EB)
            return RazerKeypadKeyCatalog.TartarusV2ProMappingIds;

        // Keyboards list their key table with 0x8F. The 0x84 button list also carries
        // modifier buttons that 0x8D rejects, so it cannot drive keyboard rows.
        if (connection.Definition.Category == DeviceCategory.Keyboard)
        {
            // Razer's OBM page never asks the firmware for a key table: it builds the
            // button ids from the product mapping (getButtonIdFromUIMappingList). On these
            // products 0x8F answers with something that is not a key list, so sending it
            // only burns retries and logs a false failure. The bundle layout is the list.
            if (RazerHuntsmanV3ProKeys.UsesFirmwareKeyIds(connection.Definition.ProductId))
            {
                return [];
            }

            try
            {
                var profileId = await ResolveMappingProfileIdAsync(connection, cancellationToken)
                    .ConfigureAwait(false);
                var keyResponse = await ExecuteAsync(connection,
                    RazerHidMappingProtocol.GetKeyAssignmentList(
                        profileId, RazerHidMappingProtocol.NormalMode), cancellationToken)
                    .ConfigureAwait(false);
                var keyIds = RazerHidMappingProtocol.ParseKeyAssignmentList(keyResponse);
                if (keyIds.Count > 0)
                {
                    if (RazerHidMappingProtocol.IsValidKeyIdList(keyIds))
                    {
                        return AddExtraButtonIds(connection.Definition.ProductId, keyIds);
                    }

                    // 0x8F can answer with assignment records after a driver rebind.
                    // Returning empty lets the mapping page use the product key layout.
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"mapping 0x8F returned an invalid key list: count={keyIds.Count}, " +
                        $"unique={keyIds.Distinct().Count()}, zeros={keyIds.Count(id => id == 0)}");
                    return [];
                }
            }
            catch (Exception exception) when (
                exception is NotSupportedException or RazerDeviceTimeoutException or RazerCommandRejectedException)
            {
                // Some firmware only answers the button list; keep the existing fallback.
            }
        }

        try
        {
            var response = await ExecuteAsync(connection,
                RazerHidMappingProtocol.GetButtonList(), cancellationToken).ConfigureAwait(false);
            // The middleware only builds a button list when the reply declares data; a
            // zero-length success means the firmware stores no table, not that the read failed.
            var ids = response[6] == 0 ? [] : RazerHidMappingProtocol.ParseButtonList(response);
            return AddExtraButtonIds(connection.Definition.ProductId, ids);
        }
        catch (Exception exception) when (exception is NotSupportedException or RazerDeviceTimeoutException or
            RazerCommandRejectedException)
        {
            // Razer's own UI never asks this GET for every product; some firmware only
            // answers the assignment table. The caller falls back to the product bundle ids.
            return [];
        }
    }

    private static IReadOnlyList<byte> AddExtraButtonIds(
        ushort productId,
        IReadOnlyList<byte> ids)
    {
        var extra = RazerKeypadKeyCatalog.ExtraButtonIds(productId);
        if (extra.Count == 0)
        {
            extra = RazerKeyboardExtraKeyCatalog.ExtraButtonIds(productId);
        }
        // An empty firmware list means "use the product layout"; returning only the
        // extras here would hide the layout keys and leave the wheel/D-pad alone.
        return extra.Count == 0 || ids.Count == 0
            ? ids
            : ids.Concat(extra).Distinct().Order().ToArray();
    }

}
