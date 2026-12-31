using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>The six Synapse scroll-stage ids carried by protocol 25 class 0x15.</summary>
public static class RazerHidHapticScrollStageIds
{
    public const byte Standard = (byte)RazerHapticoreScrollStageType.Standard;
    public const byte Distinct = (byte)RazerHapticoreScrollStageType.Distinct;
    public const byte UltraFine = (byte)RazerHapticoreScrollStageType.UltraFine;
    public const byte Adaptive = (byte)RazerHapticoreScrollStageType.Adaptive;
    // Synapse renamed the protocol's FreeScroll stage to Smooth Scroll.
    public const byte SmoothScroll = (byte)RazerHapticoreScrollStageType.FreeScroll;
    public const byte Custom = (byte)RazerHapticoreScrollStageType.Custom;
}

public sealed partial class RazerHidDeviceService
{
    public async Task<RazerHapticoreScrollStageInformationState> GetHapticScrollStagesAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireHapticCurve(connection);
        var request = RazerHapticoreScrollProtocol.CreateGetStageInformationRequest(
            MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_hapticore_get_stage_information", request),
            cancellationToken).ConfigureAwait(false);
        return RazerHapticoreScrollProtocol.ParseStageInformation(response, request);
    }

    public async Task SetHapticScrollStagesAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        byte activeStageIndex,
        IReadOnlyList<byte> stageIds,
        CancellationToken cancellationToken = default)
    {
        RequireHapticCurve(connection);
        ArgumentNullException.ThrowIfNull(stageIds);
        if (stageIds.Count is < 1 or > RazerHapticoreScrollProtocol.MaxStage)
        {
            throw new ArgumentOutOfRangeException(
                nameof(stageIds),
                stageIds.Count,
                $"At most {RazerHapticoreScrollProtocol.MaxStage} Hapticore scroll stages fit.");
        }

        var stageTypes = new RazerHapticoreScrollStageType[stageIds.Count];
        for (var index = 0; index < stageIds.Count; index++)
        {
            var stageType = (RazerHapticoreScrollStageType)stageIds[index];
            if (!Enum.IsDefined(stageType))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(stageIds),
                    stageIds[index],
                    "Unknown Hapticore scroll stage id.");
            }

            stageTypes[index] = stageType;
        }

        // Synapse applies the active index before replacing the profile's stage list.
        var activeRequest = RazerHapticoreScrollProtocol.CreateSetActiveStageRequest(
            MiddlewareTransactionId, profileId, activeStageIndex);
        var stagesRequest = RazerHapticoreScrollProtocol.CreateSetStageInformationRequest(
            MiddlewareTransactionId, profileId, activeStageIndex, (byte)stageTypes.Length, stageTypes);
        await ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_hapticore_set_active_stage", activeRequest),
            cancellationToken).ConfigureAwait(false);
        await ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_hapticore_set_stage_information", stagesRequest),
            cancellationToken).ConfigureAwait(false);
    }

    internal async Task ProbeHapticScrollAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        ISet<RazerHidBackendCapability> result,
        CancellationToken cancellationToken)
    {
        if (definition.Category != DeviceCategory.Mouse || !SupportsHapticCurve(definition.ProductId))
        {
            return;
        }

        byte[]? request = null;
        var scrollSupported = await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "mouse.hapticScroll", async token =>
                {
                    var profileId = await ResolveProbeProfileIdAsync(
                        definition, devicePath, result, token).ConfigureAwait(false);
                    return request = RazerHapticoreScrollProtocol.CreateGetActiveStageRequest(
                        MiddlewareTransactionId, profileId);
                }, response =>
                {
                    var active = RazerHapticoreScrollProtocol.ParseActiveStage(response, request!);
                    if (active.ProfileId != RazerHapticoreScrollProtocol.RequestedStageProfile(request!))
                        throw new InvalidDataException("Hapticore returned a different onboard profile.");
                    return true;
                }, cancellationToken).ConfigureAwait(false);
        if (scrollSupported)
        {
            result.Add(RazerHidBackendCapability.HapticScrollRead);
            result.Add(RazerHidBackendCapability.HapticScrollWrite);
        }

        var browserRequest = RazerHapticoreScrollProtocol.CreateGetBrowserModeRequest(MiddlewareTransactionId);
        if (await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "mouse.hapticBrowserMode",
                browserRequest,
                response =>
                {
                    _ = RazerHapticoreScrollProtocol.ParseBrowserMode(response, browserRequest);
                    return true;
                },
                cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.HapticBrowserModeRead);
            result.Add(RazerHidBackendCapability.HapticBrowserModeWrite);
        }
    }

    public async Task<RazerHapticoreScrollBrowserModeState> GetHapticScrollBrowserModeAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        RequireHapticCurve(connection);
        var request = RazerHapticoreScrollProtocol.CreateGetBrowserModeRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_hapticore_get_browser_mode", request),
            cancellationToken).ConfigureAwait(false);
        return RazerHapticoreScrollProtocol.ParseBrowserMode(response, request);
    }

    /// <summary>
    /// Sets Hapticore browser mode and verifies the read-back. The firmware has no
    /// separate "unchanged" answer, so any rejected write or mismatched read-back
    /// restores the previous mode before surfacing the failure.
    /// </summary>
    public Task SetHapticScrollBrowserModeAsync(
        RazerHidDeviceConnection connection,
        bool enabled,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, async token =>
        {
            RequireHapticCurve(connection);
            var previous = await GetHapticScrollBrowserModeAsync(connection, token).ConfigureAwait(false);
            if (previous.Enabled == enabled)
            {
                return;
            }

            try
            {
                var request = RazerHapticoreScrollProtocol.CreateSetBrowserModeRequest(
                    MiddlewareTransactionId, enabled);
                var response = await ExecuteAsync(connection,
                    new RazerHidRequest("razer_hapticore_set_browser_mode", request), token).ConfigureAwait(false);
                if (!RazerFeatureReport.IsSuccessfulResponse(request, response, 0))
                {
                    throw new IOException("Hapticore rejected the browser mode write.");
                }

                var applied = await GetHapticScrollBrowserModeAsync(connection, token).ConfigureAwait(false);
                if (applied.Enabled != enabled)
                {
                    throw new RazerReportMismatchException(
                        $"Hapticore browser mode readback mismatch: requested={enabled}, read={applied.Enabled}.");
                }
            }
            catch (Exception error)
            {
                try
                {
                    var restoreRequest = RazerHapticoreScrollProtocol.CreateSetBrowserModeRequest(
                        MiddlewareTransactionId, previous.Enabled);
                    var restoreResponse = await ExecuteAsync(connection,
                        new RazerHidRequest("razer_hapticore_set_browser_mode", restoreRequest),
                        CancellationToken.None).ConfigureAwait(false);
                    if (!RazerFeatureReport.IsSuccessfulResponse(restoreRequest, restoreResponse, 0))
                    {
                        throw new IOException("Hapticore rejected the browser mode rollback.");
                    }

                    var restored = await GetHapticScrollBrowserModeAsync(
                        connection, CancellationToken.None).ConfigureAwait(false);
                    if (restored.Enabled != previous.Enabled)
                    {
                        throw new RazerReportMismatchException(
                            "Hapticore browser mode rollback readback did not match the snapshot.");
                    }
                }
                catch (Exception rollback)
                {
                    throw new IOException(
                        $"Hapticore browser mode apply failed: {error.Message} Restore also failed: {rollback.Message}",
                        new AggregateException(error, rollback));
                }

                throw;
            }
        }, cancellationToken);
}
