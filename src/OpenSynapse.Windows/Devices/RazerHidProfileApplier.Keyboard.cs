using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidProfileApplier
{
    private const byte KnobId = RazerKnobProtocol.KnobId;

    private async Task ApplyKeyboardAsync(
        KeyboardProfileSettings profile,
        LightingProfile lighting,
        IReadOnlyDictionary<string, DeviceSettingValue>? extras,
        RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results,
        bool applyMappings,
        CancellationToken cancellationToken,
        RazerKeyboardMappingTransaction? transaction = null)
    {
        if (profile.PollingRateHertz is { } polling)
        {
            if (!connection.EffectivePollingRates.Contains(polling))
            {
                results.Add(new("keyboard.polling-rate", ProfileSettingApplyStatus.Skipped,
                    $"Polling rate {polling} Hz is not supported by this keyboard connection."));
            }
            else
            {
                await ApplySettingAsync(
                    results, "keyboard.polling-rate", connection,
                    RazerHidBackendCapability.PollingRateRead,
                    RazerHidBackendCapability.PollingRateWrite,
                    token => _service.GetPollingRateAsync(connection, token),
                    async (value, token) => _ = await _service.SetPollingRateAsync(connection, value, token),
                    polling, (left, right) => left == right, cancellationToken);
            }
        }

        if (TryParseKeyswitch(profile.SwitchType, out var keyswitch))
        {
            await ApplySettingAsync(
                results, "keyboard.keyswitch", connection,
                RazerHidBackendCapability.KeyswitchOptimizationRead,
                RazerHidBackendCapability.KeyswitchOptimizationWrite,
                token => _service.GetKeyswitchOptimizationAsync(connection, token),
                (value, token) => _service.SetKeyswitchOptimizationAsync(connection, value, token),
                keyswitch, (left, right) => left == right, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(profile.SwitchType))
        {
            results.Add(new ProfileSettingApplyResult(
                "keyboard.keyswitch", ProfileSettingApplyStatus.Failed, "Unknown keyswitch type."));
        }

        if (profile.SnapTapEnabled is { } snapTap)
        {
            await ApplySnapTapAsync(connection, snapTap, results, cancellationToken);
        }
        if (transaction is null && profile.ModTapEnabled is { } modTap)
        {
            await ApplyModTapAsync(connection, modTap, results, cancellationToken);
        }

        // A slotted keyboard applies inside a mapping transaction that rolls the
        // onboard slot back when a later mapping write fails. Host dynamic-keystroke
        // playback has no undo entry in that transaction, so applying it here would
        // leave a session that contradicts the rolled-back profile. The slotted
        // caller replays it after the transaction commits.
        if (transaction is null)
        {
            await ApplyDynamicKeystrokeAsync(connection, extras, results, cancellationToken);
        }

        if (profile.DebounceMilliseconds is { } debounce)
        {
            await ApplyDebounceAsync(connection, (byte)debounce, results, cancellationToken);
        }

        if (profile.OledBrightness is { } oledBrightness)
        {
            await ApplySettingAsync(
                results, "keyboard.oled-brightness", connection,
                RazerHidBackendCapability.OledRead,
                RazerHidBackendCapability.OledWrite,
                token => _service.GetOledBrightnessAsync(connection, token),
                (value, token) => _service.SetOledBrightnessAsync(connection, value, token),
                (byte)oledBrightness, (left, right) => left == right, cancellationToken);
        }

        if (TryParseOledLanguage(profile.OledLanguage, out var language))
        {
            await ApplySettingAsync(
                results, "keyboard.oled-language", connection,
                RazerHidBackendCapability.OledRead,
                RazerHidBackendCapability.OledWrite,
                token => _service.GetOledLanguageAsync(connection, token),
                (value, token) => _service.SetOledLanguageAsync(connection, value, token),
                language, (left, right) => left == right, cancellationToken);
        }
        else if (!string.IsNullOrWhiteSpace(profile.OledLanguage))
        {
            results.Add(new ProfileSettingApplyResult(
                "keyboard.oled-language", ProfileSettingApplyStatus.Failed, "Unknown OLED language."));
        }

        var customDialOwnsKnob =
            RazerCommandDialProfile.Supports(connection.Definition.ProductId) &&
            RazerCommandDialProfile.HasStoredSettings(extras);
        if (profile.KnobMode is { } knobMode && !customDialOwnsKnob)
        {
            await ApplyKnobAsync(connection, (byte)knobMode, results, cancellationToken);
        }

        if (profile.WristRestLightingEnabled is { } wristRest)
        {
            // The wrist-rest command only carries a colour. The lighting section is
            // the existing colour source; lighting itself remains applied elsewhere.
            await ApplyWristRestAsync(
                connection, wristRest, lighting, results, cancellationToken);
        }

        // Disable first, then restore the key table; enabling only after the controller
        // mappings are in place keeps the keyboard usable if the profile fails halfway.
        if (applyMappings && profile.GamepadRemapEnabled == false)
        {
            await ApplyJoystickModeAsync(connection, false, results, cancellationToken);
        }

        if (!applyMappings)
        {
            results.Add(new("mapping", ProfileSettingApplyStatus.Skipped,
                "This keyboard restores mappings once per Windows logon; manual saves remain available."));
        }
        else if (RazerHidDeviceService.UsesHostKeypadMapping(connection))
        {
            try
            {
                var keymaps = RazerKeypadKeymapProfiles.FromSettings(
                    profile, extras, connection.Definition.ProductId);
                await _service.ReplaceKeypadMappingsAsync(
                    connection, profile.ButtonMappings ?? [], cancellationToken, keymaps)
                    .ConfigureAwait(false);
                results.Add(Applied("mapping"));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) { results.Add(Failed("mapping", exception)); }
        }
        else if (profile.ButtonMappings is { Count: > 0 } mappings)
        {
            await ApplyButtonMappingsAsync(connection, mappings, results, cancellationToken, transaction);
            if (transaction is not null && results.Any(MappingFailed)) return;
        }

        if (applyMappings && profile.GamepadRemapEnabled == true)
        {
            await ApplyJoystickModeAsync(connection, true, results, cancellationToken);
        }
    }

    private static bool MappingFailed(ProfileSettingApplyResult result) =>
        result.Status == ProfileSettingApplyStatus.Failed &&
        (result.Key.StartsWith("mapping", StringComparison.Ordinal) || result.Key == "keyboard.gamepad-remap");

    private async Task<bool> ApplySlottedKeyboardAsync(
        DeviceProfileApplyContext context, RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results, CancellationToken token)
    {
        try
        {
            if (context.Profile.Keyboard.MappingOnboardProfileId is not { } profileId)
                throw new InvalidOperationException(
                    "The saved keyboard mappings are not assigned to an onboard profile. Save the mappings again before applying this profile.");
            var previous = await _service.ConfirmKeyboardMappingSlotsAsync(connection, profileId, token,
                writesMappings: context.Profile.Keyboard.ButtonMappings is { Count: > 0 });
            await using var transaction = new RazerKeyboardMappingTransaction(_service, connection, previous);
            await transaction.ApplyAsync((byte)profileId, ct => ApplyKeyboardAsync(context.Profile.Keyboard,
                context.Profile.Lighting,
                ProfileResolver.ResolveDeviceExtras(
                    context.Document, context.Device, context.Document.ActiveProfileName),
                connection, results, true, ct, transaction), token);
            token.ThrowIfCancellationRequested();
            if (results.Any(MappingFailed)) return false;
            transaction.Commit();
            if (previous != profileId) results.Add(Applied("mapping.onboard-profile"));
            await ApplyDynamicKeystrokeAsync(
                connection,
                ProfileResolver.ResolveDeviceExtras(
                    context.Document, context.Device, context.Document.ActiveProfileName),
                results, token).ConfigureAwait(false);
            if (context.Profile.Keyboard.ModTapEnabled is { } modTap)
            {
                await ApplyModTapAsync(connection, modTap, results, token).ConfigureAwait(false);
            }
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            results.Add(Failed("mapping.onboard-profile", exception));
            return false;
        }
    }

    private async Task ApplySnapTapAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.snap-tap";
        if (!Has(connection, RazerHidBackendCapability.AnalogKeyWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.AnalogKeyWrite));
            return;
        }

        var canRead = Has(connection, RazerHidBackendCapability.AnalogKeyRead);
        if (enabled && !canRead)
        {
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.Skipped,
                "Reading the current Snap Tap pairs is required before enabling it."));
            return;
        }

        try
        {
            var profileId = await _service.ResolveActiveProfileIdAsync(connection, cancellationToken);
            RazerAnalogSnapTapState? previous = null;
            IReadOnlyList<RazerAnalogSnapTapPair> pairs = [];
            if (canRead)
            {
                var current = await _service.GetAnalogSnapTapAsync(connection, profileId, cancellationToken);
                if (current.ProfileId != profileId)
                    throw new InvalidDataException("Snap Tap returned a different onboard profile.");
                if (current.Enabled == enabled)
                {
                    results.Add(Applied(key) with { Changed = false });
                    return;
                }
                previous = current;
                pairs = current.Pairs;
            }

            try
            {
                await _service.SetAnalogSnapTapAsync(connection, profileId, enabled, pairs, cancellationToken);
                if (!canRead)
                {
                    results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.AppliedUnverified));
                    return;
                }
                var applied = await _service.GetAnalogSnapTapAsync(connection, profileId, cancellationToken);
                if (applied.ProfileId != profileId || applied.Enabled != enabled || !applied.Pairs.SequenceEqual(pairs))
                    throw new InvalidDataException("Snap Tap readback did not match the requested state.");
                results.Add(Applied(key));
            }
            catch (Exception failure)
            {
                if (previous is not null)
                {
                    try
                    {
                        await _service.SetAnalogSnapTapAsync(connection, profileId, previous.Enabled,
                            previous.Pairs, CancellationToken.None);
                    }
                    catch (Exception rollback)
                    {
                        throw new AggregateException("Snap Tap apply and restore failed.", failure, rollback);
                    }
                }
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplyModTapAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.mod-tap";
        if (!Has(connection, RazerHidBackendCapability.ModTapWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.ModTapWrite));
            return;
        }
        if (!Has(connection, RazerHidBackendCapability.ModTapRead))
        {
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.Skipped,
                "Reading the current Mod Tap assignments is required before changing it."));
            return;
        }

        try
        {
            var profileId = await _service.ResolveActiveProfileIdAsync(
                connection, allowFallback: false, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var layoutId = await _service.GetKeyboardLayoutIdAsync(connection, cancellationToken)
                .ConfigureAwait(false);
            var keyIds = RazerKeyboardModTap.GetKeyIds(connection.Definition.ProductId, layoutId);
            var current = await _service.GetAnalogKeyModTapAssignmentsAsync(
                connection, profileId, keyIds, cancellationToken).ConfigureAwait(false);
            if (current.ClassId != profileId)
            {
                throw new InvalidDataException(
                    "Mod Tap readback returned a different onboard profile.");
            }

            var currentEnabled = RazerKeyboardModTap.IsEnabled(current);
            if (currentEnabled == enabled)
            {
                results.Add(Applied(key) with { Changed = false });
                return;
            }

            var target = RazerKeyboardModTap.CreateTargetAssignments(
                current, connection.Definition.ProductId, layoutId, enabled);
            var restore = RazerKeyboardModTap.CreateTargetAssignments(
                current, connection.Definition.ProductId, layoutId, currentEnabled);
            try
            {
                await _service.SetAnalogKeyModTapAssignmentsAsync(
                    connection, profileId, target, cancellationToken,
                    mirrorActiveSlot: true).ConfigureAwait(false);
                var readback = await _service.GetAnalogKeyModTapAssignmentsAsync(
                    connection, profileId, keyIds, cancellationToken).ConfigureAwait(false);
                if (readback.ClassId != profileId ||
                    RazerKeyboardModTap.IsEnabled(readback) != enabled ||
                    !RazerKeyboardModTap.AreEquivalent(readback.Entries, target))
                {
                    throw new InvalidDataException(
                        "Mod Tap readback did not match the requested state.");
                }
                results.Add(Applied(key));
            }
            catch (Exception failure)
            {
                try
                {
                    await _service.SetAnalogKeyModTapAssignmentsAsync(
                        connection, profileId, restore, CancellationToken.None,
                        mirrorActiveSlot: true).ConfigureAwait(false);
                    var restored = await _service.GetAnalogKeyModTapAssignmentsAsync(
                        connection, profileId, keyIds, CancellationToken.None).ConfigureAwait(false);
                    if (restored.ClassId != profileId ||
                        RazerKeyboardModTap.IsEnabled(restored) != currentEnabled)
                    {
                        throw new InvalidDataException(
                            "Mod Tap restore readback did not match the previous state.");
                    }
                }
                catch (Exception rollback)
                {
                    throw new AggregateException(
                        "Mod Tap apply and restore failed.", failure, rollback);
                }
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplyDynamicKeystrokeAsync(
        RazerHidDeviceConnection connection,
        IReadOnlyDictionary<string, DeviceSettingValue>? extras,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.dynamic-keystroke";
        if (!_service.SupportsDynamicKeystroke(connection))
        {
            return;
        }

        var settings = new DeviceProfileSettings();
        if (extras is not null)
        {
            settings.Extras = extras.ToDictionary(
                pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
        }
        if (!RazerDynamicKeystrokeProfile.TryRead(
            settings, connection.Definition.ProductId, out var configuration, out var error))
        {
            results.Add(new ProfileSettingApplyResult(
                key, ProfileSettingApplyStatus.Failed,
                error ?? "Dynamic keystroke profile settings are invalid."));
            try
            {
                await _service.ApplyDynamicKeystrokeAsync(
                    connection,
                    new RazerDynamicKeystrokeConfiguration
                    {
                        ProductId = connection.Definition.ProductId,
                        Enabled = false,
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception cleanup)
            {
                results.Add(Failed("keyboard.dynamic-keystroke.cleanup", cleanup));
            }
            return;
        }

        try
        {
            await _service.ApplyDynamicKeystrokeAsync(
                connection, configuration, cancellationToken).ConfigureAwait(false);
            results.Add(Applied(key));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplyDebounceAsync(
        RazerHidDeviceConnection connection,
        byte debounce,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.debounce";
        if (!Has(connection, RazerHidBackendCapability.ProfileDebounceTimeWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.ProfileDebounceTimeWrite));
            return;
        }

        var canRead = Has(connection, RazerHidBackendCapability.ProfileDebounceTimeRead);
        try
        {
            var current = canRead
                ? await _service.GetProfileDebounceTimeAsync(connection, cancellationToken)
                : null;
            if (current is not null &&
                current.MakeDebounceTimeMs == debounce &&
                current.BreakDebounceTimeMs == debounce)
            {
                results.Add(Applied(key));
                return;
            }

            await _service.SetProfileDebounceTimeAsync(
                connection,
                debounce,
                current?.MakeMaskTimeMs ?? 0,
                debounce,
                current?.BreakMaskTimeMs ?? 0,
                cancellationToken);
            if (!canRead)
            {
                results.Add(new ProfileSettingApplyResult(key,
                    ProfileSettingApplyStatus.AppliedUnverified));
                return;
            }

            var applied = await _service.GetProfileDebounceTimeAsync(connection, cancellationToken);
            results.Add(applied.MakeDebounceTimeMs == debounce &&
                applied.BreakDebounceTimeMs == debounce
                    ? Applied(key)
                    : Mismatch(key, "debounce times did not match the write"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplyKnobAsync(
        RazerHidDeviceConnection connection,
        byte mode,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.knob-mode";
        if (!Has(connection, RazerHidBackendCapability.KnobWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.KnobWrite));
            return;
        }
        if (!Has(connection, RazerHidBackendCapability.KnobRead))
        {
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.Skipped,
                "Reading the current knob stage is required before changing its mode."));
            return;
        }
        if (RazerKnobProtocol.GetModeTable(connection.Definition.ProductId) is not { } table)
        {
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.Skipped,
                "This keyboard has no product-specific command-dial table."));
            return;
        }

        try
        {
            var profileId = await _service.ResolveActiveProfileIdAsync(connection, cancellationToken);
            var configuration = await _service.GetKnobConfigurationAsync(
                connection, profileId, KnobId, cancellationToken);
            var current = await _service.GetKnobModeAsync(
                connection, profileId, KnobId, cancellationToken);
            if (table.Find(mode) is null)
            {
                results.Add(Mismatch(key, $"mode {mode} is not in this keyboard's dial table"));
                return;
            }
            var changed = current.Stage.ModeId != mode;
            if (changed)
            {
                var stage = current.Stage with { ModeId = mode };
                await _service.SetKnobModeAsync(
                    connection, profileId, KnobId, stage, cancellationToken);
            }
            if (Has(connection, RazerHidBackendCapability.OledWrite))
            {
                var flags = RazerKnobProtocol.CreateModeStateFlags(table, configuration.Stages);
                await _service.SetKnobModeStateAsync(
                    connection, profileId, flags, cancellationToken);
                if (RazerKnobProtocol.FindActiveMode(table, configuration.Stages, mode) is { } active)
                {
                    await _service.SetKnobActiveModeAsync(
                        connection, profileId, active, cancellationToken);
                }
            }
            var applied = changed
                ? await _service.GetKnobModeAsync(connection, profileId, KnobId, cancellationToken)
                : current;
            results.Add(applied.Stage.ModeId == mode
                ? (changed ? Applied(key) : Applied(key) with { Changed = false })
                : Mismatch(key, $"expected {mode}, got {applied.Stage.ModeId}"));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplyJoystickModeAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.gamepad-remap";
        if (!Has(connection, RazerHidBackendCapability.AnalogJoystickWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.AnalogJoystickWrite));
            return;
        }

        try
        {
            var changed = await _service.SetAnalogJoystickReportModeIfChangedAsync(
                connection, enabled ? (byte)0x01 : (byte)0x00, cancellationToken);
            results.Add(changed ? Applied(key) : Applied(key) with { Changed = false });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private async Task ApplyWristRestAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        LightingProfile lighting,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.wrist-rest";
        if (!RazerHidWristRestProtocol.Supports(connection.Definition) ||
            !Has(connection, RazerHidBackendCapability.MatrixFrameWrite))
        {
            results.Add(Unsupported(key, RazerHidBackendCapability.MatrixFrameWrite));
            return;
        }

        var color = enabled && TryGetLightingColor(lighting, out var profileColor)
            ? profileColor
            : default;
        if (enabled && color == default)
        {
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.Skipped,
                "The profile does not contain a wrist-rest colour."));
            return;
        }

        try
        {
            await _service.SetWristRestColorAsync(connection, color, cancellationToken);
            results.Add(new ProfileSettingApplyResult(key, ProfileSettingApplyStatus.AppliedUnverified));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            results.Add(Failed(key, exception));
        }
    }

    private static bool TryParseKeyswitch(string? value, out RazerHidKeyswitchOptimization optimization)
    {
        optimization = default;
        return !string.IsNullOrWhiteSpace(value) &&
            Enum.TryParse(value, ignoreCase: true, out optimization) &&
            Enum.IsDefined(optimization);
    }

    private static bool TryParseOledLanguage(string? value, out byte language)
    {
        language = 0;
        if (string.IsNullOrWhiteSpace(value) ||
            !Enum.TryParse<KeyboardOledLanguage>(value, ignoreCase: true, out var parsed) ||
            !Enum.IsDefined(parsed))
        {
            return false;
        }

        language = (byte)parsed;
        return true;
    }

    private static bool TryGetLightingColor(LightingProfile lighting, out RazerHidColor color)
    {
        color = default;
        if (!lighting.Parameters.TryGetValue("color", out var raw) || raw.Length != 6)
        {
            return false;
        }

        if (!byte.TryParse(raw[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var red) ||
            !byte.TryParse(raw[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var green) ||
            !byte.TryParse(raw[4..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var blue))
        {
            return false;
        }

        color = new RazerHidColor(red, green, blue);
        return true;
    }
}
