using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    /// <summary>
    /// The DeathAdder V4 Pro family (00BE/00BF) keeps its onboard profile commands in
    /// class 0x03. Every other device uses class 0x05, so a class 0x05 write to a
    /// DeathAdder V4 Pro comes back as "the device rejected the query (0x03)".
    /// </summary>
    private static readonly IReadOnlySet<ushort> AltProfileClassProducts =
        new HashSet<ushort> { 0x00BE, 0x00BF };

    /// <summary>
    /// These mice report the shared five-profile firmware limit (or reject the active
    /// slot query) but Razer's own device definitions give them a single onboard slot.
    /// Creating id 2 is silently ignored, so mappings and DPI stages always target profile 1.
    /// </summary>
    private static readonly IReadOnlySet<ushort> SingleOnboardProfileProducts = new HashSet<ushort>
    {
        0x0061, 0x0062, 0x0065, 0x0076, 0x0077, 0x0078, 0x0080, 0x0082, 0x0083, 0x008A,
        0x008C, 0x0094, 0x0095, 0x0096, 0x0098, 0x009A, 0x009B, 0x009C, 0x009D, 0x009E, 0x009F,
        0x00A1, 0x00A3,
        0x00A5, 0x00A6, 0x00B4, 0x00B5, 0x00B6, 0x00B7, 0x00B8, 0x00B9,
        0x00BA, 0x00BE, 0x00BF, 0x00C0, 0x00C1, 0x00C2, 0x00C3, 0x00C4,
        0x00C5, 0x00C7, 0x00C8, 0x00D0, 0x00D1,
        0x00D3, 0x00D4, 0x00D5, 0x00DD, 0x00DE, 0x00DF, 0x00E0,
        0x00E1, 0x00E5, 0x00E6, 0x00EF, 0x00F0, 0xB005, 0xB006, 0xB007,
        0xB008,
    };

    public static bool ConfirmsProfileSwitch(ushort productId) =>
        UsesOnboardProfilePointer(productId);

    private static bool UsesAltProfileClass(RazerHidDeviceConnection connection) =>
        AltProfileClassProducts.Contains(connection.Definition.ProductId);

    /// <summary>
    /// Only the class 0x05 dialect declares a profile reset command.
    /// </summary>
    public static bool SupportsOnboardProfileReset(ushort productId) =>
        !AltProfileClassProducts.Contains(productId);

    public async Task<byte> GetOnboardProfileCountAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = UsesAltProfileClass(connection)
            ? RazerOnboardProfileProtocol.CreateAltGetNumberOfProfilesRequest(MiddlewareTransactionId)
            : RazerOnboardProfileProtocol.CreateGetNumberOfProfilesRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_onboard_get_profile_count", request), cancellationToken).ConfigureAwait(false);
        return RazerOnboardProfileProtocol.ParseNumberOfProfiles(response, request);
    }

    /// <summary>
    /// Reads the exact profile ids present on the device. The class 0x03 dialect used
    /// by 00BE/00BF has no JS-confirmed 0x81 command yet, so those devices return null
    /// and the UI falls back to the count/max range instead of sending a class 0x05
    /// frame the firmware is known to reject.
    /// </summary>
    public async Task<IReadOnlyList<byte>?> GetOnboardProfileIdsAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        if (UsesAltProfileClass(connection))
        {
            return null;
        }

        var request = RazerOnboardProfileProtocol.CreateGetProfileIdsRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_onboard_get_profile_ids", request), cancellationToken).ConfigureAwait(false);
        try
        {
            return RazerOnboardProfileProtocol.ParseProfileIds(response, request);
        }
        catch (InvalidOperationException exception)
        {
            // The transport only logs failed statuses; a rejected payload would otherwise
            // leave no trace of what the device actually answered.
            var size = Math.Min((int)response[6], response.Length - RazerFeatureReport.ArgumentsOffset);
            _diagnosticLog?.TryWrite(
                $"razer-hid-{connection.Definition.ProductId:X4}",
                $"onboard profile ids rejected: {exception.Message}; " +
                $"status=0x{response[1]:X2}, dataSize={response[6]}, " +
                $"args={Convert.ToHexString(response.AsSpan(RazerFeatureReport.ArgumentsOffset, size))}");
            throw;
        }
    }

    public async Task<byte> GetMaxOnboardProfilesAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = UsesAltProfileClass(connection)
            ? RazerOnboardProfileProtocol.CreateAltGetMaxProfilesSupportedRequest(MiddlewareTransactionId)
            : RazerOnboardProfileProtocol.CreateGetMaxProfilesSupportedRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_onboard_get_max_profiles", request), cancellationToken).ConfigureAwait(false);
        var max = RazerOnboardProfileProtocol.ParseMaxProfilesSupported(response, request);
        return SingleOnboardProfileProducts.Contains(connection.Definition.ProductId)
            ? (byte)1
            : max;
    }

    public async Task<byte> GetActiveOnboardProfileIdAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default)
    {
        // 0266 reports the driver slot, not the onboard slot, while streaming depth.
        if (AnalogHosts.Active(connection)?.MappingOnboardProfileId is int slot)
            return (byte)slot;
        // While a mapping write is in flight its slot is pinned before any
        // driver-mode switch; UI refreshes must not observe a firmware default there.
        if (SupportsMappingSlotPin(connection))
        {
            if (TryGetPinnedMappingSlot(connection, out var pinned)) return pinned;
            if (connection.Definition.Category == DeviceCategory.Mouse &&
                RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId) &&
                TryGetConfirmedOnboardProfileSlot(connection, out var held))
            {
                return held;
            }
        }
        return await ReadActiveOnboardProfileFromDeviceAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte> ReadActiveOnboardProfileFromDeviceAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken,
        bool observe = true)
    {
        var active = UsesOnboardProfilePointer(connection.Definition.ProductId)
            ? await ReadOnboardProfilePointerActiveIdAsync(connection, cancellationToken).ConfigureAwait(false)
            : await ReadActiveOnboardProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
        if (observe)
        {
            ObserveOnboardProfile(connection.InstanceId, active);
        }
        return active;
    }

    private async Task<byte> ReadActiveOnboardProfileIdAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken)
    {
        RequireReady(connection);
        // Fixed-slot mice always use profile 1 for mappings and DPI; some reject 05:84 even after a valid 05:8A.
        var alternate = UsesAltProfileClass(connection);
        if (!alternate && SingleOnboardProfileProducts.Contains(connection.Definition.ProductId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return RazerHidMappingProtocol.ProfileId;
        }
        var request = alternate
            ? RazerOnboardProfileProtocol.CreateAltGetActiveProfileIdRequest(MiddlewareTransactionId)
            : RazerOnboardProfileProtocol.CreateGetActiveProfileIdRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_onboard_get_active_profile", request), cancellationToken).ConfigureAwait(false);
        return RazerOnboardProfileProtocol.ParseProfileId(response, request);
    }

    public async Task<string> GetOnboardProfileNameAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        var structure = await ReadOnboardProfileStructureAsync(
            connection, profileId, requireComplete: false, cancellationToken).ConfigureAwait(false);
        return RazerOnboardProfileProtocol.DecodeProfileName(structure);
    }

    public async Task<RazerProfileColor> GetOnboardProfileColorAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        var request = RazerOnboardProfileProtocol.CreateGetProfileColorRequest(MiddlewareTransactionId, profileId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_onboard_get_profile_color", request), cancellationToken).ConfigureAwait(false);
        return RazerOnboardProfileProtocol.ParseProfileColor(response, request);
    }

    public Task SetActiveOnboardProfileIdAsync(RazerHidDeviceConnection connection, byte profileId,
        CancellationToken cancellationToken = default) => connection.Definition.ProductId == RazerAnalogHostOptions.ProductId
        ? AnalogHosts.SwitchSlotAsync(connection, profileId, cancellationToken)
        : SelectOnboardSlotAsync(connection, profileId, cancellationToken);

    internal async Task SelectOnboardSlotAsync(RazerHidDeviceConnection connection, byte profileId,
        CancellationToken cancellationToken)
    {
        await SetActiveOnboardProfileCoreAsync(connection, profileId, cancellationToken).ConfigureAwait(false);
        _observedOnboardProfiles[connection.InstanceId] = profileId;
        await SyncKeypadProfileIndicatorAsync(connection, profileId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Tartarus/Orbweaver/Nostromo expose three dedicated profile LEDs rather than a
    /// single profile-color zone. Razer's bundle maps onboard profiles 1..8 onto the
    /// red/green/blue combination and rewrites all three LEDs after every switch:
    /// <c>Me=[12,13,14]</c>, <c>Be</c> in the 022B device chunk. The LEDs live in
    /// storage 0 (temporary), so this is a best-effort indicator refresh and must not
    /// turn a successful profile switch into a failure.
    /// </summary>
    private async Task SyncKeypadProfileIndicatorAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken)
    {
        var device = connection.Definition;
        if (profileId is < 1 or > 8 ||
            !device.HasSourceCapability("keypad_set_profile_led_red") ||
            !device.HasSourceCapability("keypad_set_profile_led_green") ||
            !device.HasSourceCapability("keypad_set_profile_led_blue") ||
            !device.Transactions.ContainsKey("razer_chroma_standard_set_led_state"))
        {
            return;
        }

        var (red, green, blue) = profileId switch
        {
            1 => (true, false, false),
            2 => (false, true, false),
            3 => (false, false, true),
            4 => (true, true, false),
            5 => (true, false, true),
            6 => (false, true, true),
            7 => (true, true, true),
            _ => (false, false, false),
        };

        try
        {
            await ExecuteWithoutResultAsync(connection,
                RazerHidStandardProtocol.SetLedState(device, 0, (byte)RazerHidLedZone.ProfileRed, red),
                cancellationToken).ConfigureAwait(false);
            await ExecuteWithoutResultAsync(connection,
                RazerHidStandardProtocol.SetLedState(device, 0, (byte)RazerHidLedZone.ProfileGreen, green),
                cancellationToken).ConfigureAwait(false);
            await ExecuteWithoutResultAsync(connection,
                RazerHidStandardProtocol.SetLedState(device, 0, (byte)RazerHidLedZone.ProfileBlue, blue),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is not OperationCanceledException &&
            exception is IOException or InvalidOperationException or NotSupportedException or
                RazerCommandRejectedException or RazerReportMismatchException or
                RazerDeviceTimeoutException)
        {
            WriteDiagnostic(device.ProductId,
                $"keypad profile indicator update failed for profile {profileId}: {exception.Message}");
        }
    }

    private async Task SetActiveOnboardProfileCoreAsync(
        RazerHidDeviceConnection connection, byte profileId, CancellationToken cancellationToken)
    {
        RequireReady(connection);
        if (UsesOnboardProfilePointer(connection.Definition.ProductId))
        {
            await RunExclusiveAsync(connection,
                token => SetOnboardProfilePointerAsync(connection, profileId, token), cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        var request = new RazerHidRequest("razer_onboard_set_active_profile",
            UsesAltProfileClass(connection)
                ? RazerOnboardProfileProtocol.CreateAltSetActiveProfileIdRequest(MiddlewareTransactionId, profileId)
                : RazerOnboardProfileProtocol.CreateSetActiveProfileIdRequest(MiddlewareTransactionId, profileId));
        await ExecuteWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
    }

    public async Task CreateOnboardProfileAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        await ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_onboard_create_profile",
                UsesAltProfileClass(connection)
                    ? RazerOnboardProfileProtocol.CreateAltCreateNewProfileRequest(MiddlewareTransactionId, profileId)
                    : RazerOnboardProfileProtocol.CreateNewProfileRequest(MiddlewareTransactionId, profileId)),
            cancellationToken).ConfigureAwait(false);
        InvalidateOnboardProfilePointerMap(connection);
    }

    public async Task DeleteOnboardProfileAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        await ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_onboard_delete_profile",
                UsesAltProfileClass(connection)
                    ? RazerOnboardProfileProtocol.CreateAltDeleteProfileRequest(MiddlewareTransactionId, profileId)
                    : RazerOnboardProfileProtocol.CreateDeleteProfileRequest(MiddlewareTransactionId, profileId)),
            cancellationToken).ConfigureAwait(false);
        InvalidateOnboardProfilePointerMap(connection);
    }

    public async Task ResetOnboardProfileAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        await ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_onboard_reset_profile",
                // The class 0x03 dialect has no reset command, so a DeathAdder V4 Pro
                // reports the unsupported command instead of writing the wrong table.
                UsesAltProfileClass(connection)
                    ? throw new NotSupportedException("This device does not support resetting a profile.")
                    : RazerOnboardProfileProtocol.CreateSetProfileResetRequest(MiddlewareTransactionId, profileId)),
            cancellationToken).ConfigureAwait(false);
        InvalidateOnboardProfilePointerMap(connection);
    }

    public Task SetOnboardProfileColorAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        byte red,
        byte green,
        byte blue,
        CancellationToken cancellationToken = default)
    {
        RequireReady(connection);
        return ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_onboard_set_profile_color",
                RazerOnboardProfileProtocol.CreateSetProfileColorRequest(
                    MiddlewareTransactionId, profileId, red, green, blue)),
            cancellationToken);
    }

    internal async Task ProbeOnboardProfileAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        ISet<RazerHidBackendCapability> result,
        CancellationToken cancellationToken)
    {
        if (definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard))
        {
            return;
        }

        var request = AltProfileClassProducts.Contains(definition.ProductId)
            ? RazerOnboardProfileProtocol.CreateAltGetMaxProfilesSupportedRequest(MiddlewareTransactionId)
            : RazerOnboardProfileProtocol.CreateGetMaxProfilesSupportedRequest(MiddlewareTransactionId);
        var supported = await ProbeMiddlewareAsync(
            definition.ProductId,
            devicePath,
            definition.DeviceWait,
            "onboard.maxProfiles",
            request,
            response => RazerOnboardProfileProtocol.ParseMaxProfilesSupported(response, request) > 0,
            cancellationToken).ConfigureAwait(false);
        if (!supported)
        {
            return;
        }

        result.Add(RazerHidBackendCapability.OnboardProfileRead);
        result.Add(RazerHidBackendCapability.OnboardProfileWrite);
    }
}
