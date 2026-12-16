using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidProfileApplier
{
    /// <summary>
    /// Replays BlackWidow V4 Pro (028D) Command Dial state. Built-in profiles keep
    /// their existing firmware path; profiles with saved custom modes write only a
    /// built-in fallback to OBM and activate the host runtime for the active custom mode.
    /// </summary>
    private async Task ApplyCommandDialAsync(
        DeviceProfileApplyContext context,
        RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "keyboard.command-dial";
        var productId = connection.Definition.ProductId;
        if (!RazerCommandDialProfile.Supports(productId)) return;

        var descriptor = connection.ToDescriptor();
        var extras = ProfileResolver.ResolveDeviceExtras(
            context.Document, descriptor, context.Document.ActiveProfileName);
        if (!RazerCommandDialProfile.HasStoredSettings(extras))
        {
            // Switching from a custom profile to an older profile (or a built-in
            // profile) must release any host output owned by the previous profile.
            if (_commandDialHost is not null)
            {
                await _commandDialHost.RemoveAsync(
                    connection.InstanceId, cancellationToken).ConfigureAwait(false);
            }
            return;
        }

        if (!RazerCommandDialProfile.TryReadExtras(
                extras, productId,
                (byte)(context.Profile.Keyboard.KnobMode ?? 0),
                out var settings, out var error) ||
            settings is null)
        {
            if (_commandDialHost is not null)
                await _commandDialHost.RemoveAsync(connection.InstanceId, cancellationToken)
                    .ConfigureAwait(false);
            results.Add(Mismatch(key, error ?? "Invalid custom Command Dial settings."));
            return;
        }

        if (!Has(connection, RazerHidBackendCapability.KnobRead))
        {
            if (_commandDialHost is not null)
                await _commandDialHost.RemoveAsync(connection.InstanceId, cancellationToken)
                    .ConfigureAwait(false);
            results.Add(new ProfileSettingApplyResult(
                key, ProfileSettingApplyStatus.Skipped,
                "Reading the current knob configuration is required for custom dial modes."));
            return;
        }
        if (!Has(connection, RazerHidBackendCapability.KnobWrite))
        {
            if (_commandDialHost is not null)
                await _commandDialHost.RemoveAsync(connection.InstanceId, cancellationToken)
                    .ConfigureAwait(false);
            results.Add(Unsupported(key, RazerHidBackendCapability.KnobWrite));
            return;
        }

        try
        {
            var profileId = await _service.ResolveActiveProfileIdAsync(
                connection, cancellationToken).ConfigureAwait(false);
            var configuration = await _service.GetKnobConfigurationAsync(
                connection, profileId, RazerKnobProtocol.KnobId, cancellationToken)
                .ConfigureAwait(false);
            var current = await _service.GetKnobModeAsync(
                connection, profileId, RazerKnobProtocol.KnobId, cancellationToken)
                .ConfigureAwait(false);
            var table = RazerKnobProtocol.GetModeTable(productId);
            if (table is null)
            {
                results.Add(new ProfileSettingApplyResult(
                    key, ProfileSettingApplyStatus.Skipped,
                    "This keyboard has no product-specific command-dial table."));
                return;
            }

            var target = RazerCommandDialProfile.ResolveHardwareTarget(
                configuration, table, settings, current.Stage);
            var changed = !SameKnobStage(current.Stage, target.Stage);
            if (changed)
            {
                await _service.SetKnobModeAsync(
                    connection, profileId, RazerKnobProtocol.KnobId, target.Stage,
                    cancellationToken).ConfigureAwait(false);
                var applied = await _service.GetKnobModeAsync(
                    connection, profileId, RazerKnobProtocol.KnobId, cancellationToken)
                    .ConfigureAwait(false);
                if (!SameKnobStage(applied.Stage, target.Stage))
                {
                    await TryRestoreKnobStageAsync(
                        connection, profileId, current.Stage).ConfigureAwait(false);
                    results.Add(Mismatch(
                        key, "The Command Dial mode read-back did not match the requested stage."));
                    if (_commandDialHost is not null)
                        await _commandDialHost.RemoveAsync(connection.InstanceId, cancellationToken)
                            .ConfigureAwait(false);
                    return;
                }
            }

            if (Has(connection, RazerHidBackendCapability.OledWrite))
            {
                var flags = RazerKnobProtocol.CreateModeStateFlags(table, configuration.Stages);
                await _service.SetKnobModeStateAsync(
                    connection, profileId, flags, cancellationToken).ConfigureAwait(false);
                if (!target.CustomSelected &&
                    RazerKnobProtocol.FindActiveMode(
                        table, configuration.Stages, target.ModeId) is { } active)
                {
                    await _service.SetKnobActiveModeAsync(
                        connection, profileId, active, cancellationToken).ConfigureAwait(false);
                }
            }

            if (_commandDialHost is not null)
            {
                await _commandDialHost.ConfigureAsync(
                    connection,
                    settings,
                    configuration.Stages,
                    ActiveProfileMacros(context.Document),
                    cancellationToken).ConfigureAwait(false);
            }
            results.Add(Applied(key) with
            {
                Changed = changed || target.CustomSelected || settings.CustomModes.Count > 0,
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (_commandDialHost is not null)
            {
                try
                {
                    await _commandDialHost.RemoveAsync(
                        connection.InstanceId, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
            throw;
        }
        catch (Exception exception)
        {
            if (_commandDialHost is not null)
            {
                try
                {
                    await _commandDialHost.RemoveAsync(
                        connection.InstanceId, CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                }
            }
            results.Add(Failed(key, exception));
        }
    }

    private async Task TryRestoreKnobStageAsync(
        RazerHidDeviceConnection connection, byte profileId, RazerKnobStage stage)
    {
        try
        {
            await _service.SetKnobModeAsync(
                connection, profileId, RazerKnobProtocol.KnobId, stage,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Preserve the original read-back failure.
        }
    }

    private static bool SameKnobStage(RazerKnobStage left, RazerKnobStage right) =>
        left.Disabled == right.Disabled &&
        left.Stage == right.Stage &&
        left.ModeId == right.ModeId &&
        left.Red == right.Red &&
        left.Green == right.Green &&
        left.Blue == right.Blue;

    private static IReadOnlyList<MacroDefinition> ActiveProfileMacros(ProfileDocument document)
    {
        if (!document.Profiles.TryGetValue(document.ActiveProfileName, out var active) ||
            active is null)
            return [];
        return active.Macros.Concat(active.SystemMacros)
            .Select(MacroDocumentService.Clone).ToArray();
    }
}
