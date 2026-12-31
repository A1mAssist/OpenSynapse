using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeyboardService
{
    public static bool IsFactoryPreset(ushort productId, byte profileId) => productId == 0x02D0 && profileId == 2;

    /// <summary>Resolves the current onboard slot strictly, without falling back to a stale cache.</summary>
    public async Task<byte> ResolveActiveProfileIdAsync(CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var response = await QueryAsync(
            RazerKeyboardProtocol.GetActiveProfile,
            "read active profile",
            cancellationToken).ConfigureAwait(false);
        var profileId = RazerKeyboardProtocol.ReadActiveProfileId(response);
        if (profileId == 0)
            throw new InvalidDataException("The keyboard returned onboard profile slot 0.");
        _profileId = profileId;
        return profileId;
    }

    /// <summary>Switches the keyboard's active onboard slot and verifies it by reading back.</summary>
    public async Task SetActiveOnboardProfileIdAsync(
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        if (profileId == 0)
            throw new ArgumentOutOfRangeException(nameof(profileId), "Onboard profile slot 0 is not selectable.");

        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var previous = await ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        if (previous == profileId) return;

        try
        {
            await QueryPreparedAsync(
                RazerOnboardProfileProtocol.CreateSetActiveProfileIdRequest(NextTransactionId(), profileId),
                "set active profile",
                cancellationToken).ConfigureAwait(false);
            var actual = await ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
            if (actual != profileId)
            {
                throw new InvalidOperationException(
                    $"The keyboard kept onboard profile {actual} instead of {profileId}.");
            }
        }
        catch (Exception failure)
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await QueryPreparedAsync(
                    RazerOnboardProfileProtocol.CreateSetActiveProfileIdRequest(NextTransactionId(), previous),
                    "restore active profile",
                    cleanup.Token).ConfigureAwait(false);
                var restored = await ResolveActiveProfileIdAsync(cleanup.Token).ConfigureAwait(false);
                if (restored != previous)
                {
                    throw new InvalidOperationException(
                        $"The keyboard kept onboard profile {restored} instead of {previous}.");
                }
            }
            catch (Exception recovery)
            {
                // Keep the last slot observed by a readback instead of caching a slot
                // that the failed recovery could not confirm.
                throw new IOException(
                    "The keyboard onboard profile switch failed and the previous slot could not be restored.",
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }

    private void EnsureWritableProfile(byte profile, byte? expectedProfileId = null)
    {
        if (expectedProfileId is { } expected && profile != expected)
            throw new InvalidOperationException("The active onboard profile changed. Read the keyboard again.");
        if (IsFactoryPreset(_productId, profile))
            throw new InvalidOperationException("The factory-default keyboard profile is read-only.");
    }

    /// <summary>Reads the current onboard profile slot without changing the keyboard.</summary>
    public async Task<byte?> TryGetActiveOnboardProfileIdAsync(
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var profileId = await TryReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        _profileId = profileId;
        return profileId > 0 ? profileId : null;
    }

    /// <summary>
    /// Exact onboard slot ids for keyboards on this page. The protocol-25 keyboards
    /// answer the same class 0x05 profile dialect as the HID catalogue; null means
    /// the model rejects 0x81 and the caller should use its fallback range.
    /// </summary>
    public async Task<IReadOnlyList<byte>?> TryGetOnboardProfileIdsAsync(
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        try
        {
            var request = RazerOnboardProfileProtocol.CreateGetProfileIdsRequest(NextTransactionId());
            var response = await QueryPreparedAsync(request, "onboard profile ids", cancellationToken)
                .ConfigureAwait(false);
            return RazerOnboardProfileProtocol.ParseProfileIds(response, request)
                .Distinct().OrderBy(id => id).ToArray();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard onboard profile ids unavailable: {exception.Message}");
            return null;
        }
    }

    /// <summary>Reads one onboard slot's stored name from its 250-byte structure.</summary>
    public async Task<string> TryGetOnboardProfileNameAsync(
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var structure = new byte[RazerOnboardProfileProtocol.ProfileNameStructureLength];
        for (var offset = 0; offset < structure.Length; offset += RazerOnboardProfileProtocol.ProfileNameChunkSize)
        {
            var size = Math.Min(RazerOnboardProfileProtocol.ProfileNameChunkSize, structure.Length - offset);
            var request = RazerOnboardProfileProtocol.CreateGetProfileNameRequest(
                NextTransactionId(), profileId, offset, size);
            var response = await QueryPreparedAsync(request, "onboard profile name", cancellationToken)
                .ConfigureAwait(false);
            var chunk = RazerOnboardProfileProtocol.ParseProfileNameChunk(response, request, profileId, offset);
            chunk.AsSpan(0, Math.Min(chunk.Length, size)).CopyTo(structure.AsSpan(offset));
        }

        return RazerOnboardProfileProtocol.DecodeProfileName(structure);
    }

    private async Task<byte> TryReadActiveProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            return RazerKeyboardProtocol.ReadActiveProfileId(
                await QueryAsync(
                    RazerKeyboardProtocol.GetActiveProfile,
                    "read active profile",
                    cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard active profile unavailable: {exception.Message}");
            return _profileId;
        }
    }
}
