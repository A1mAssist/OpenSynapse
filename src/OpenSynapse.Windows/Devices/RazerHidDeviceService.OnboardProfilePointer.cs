using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class RazerMappingProfileUnconfirmedException(Exception? inner = null)
    : InvalidOperationException("The active keyboard preset could not be confirmed for mapping.", inner);

public sealed partial class RazerHidDeviceService
{
    private static readonly IReadOnlySet<ushort> OnboardProfilePointerProducts =
        new HashSet<ushort> { 0x02A6, 0x02A7, 0x02B0, 0x02CF };
    private static readonly TimeSpan OnboardProfilePointerReadbackDelay = TimeSpan.FromMilliseconds(200);
    private const int OnboardProfilePointerReadbackAttempts = 8;

    private readonly ConditionalWeakTable<RazerHidDeviceConnection, CachedPresets> _onboardProfilePointerMaps = new();
    private sealed record CachedPresets(Guid Pointer, long Generation, OnboardPresetMap Map)
    {
        internal long Created { get; } = Environment.TickCount64;
    }

    /// <summary>
    /// The Huntsman V3 Pro family keeps the last-used profile GUID in slot 1; the real
    /// presets live in slots 2..n. Selecting a slot writes that GUID to slot 1, not 05:04.
    /// </summary>
    public static bool UsesOnboardProfilePointer(ushort productId) =>
        OnboardProfilePointerProducts.Contains(RazerProductAliases.Canonical(productId));

    private void InvalidateOnboardProfilePointerMap(RazerHidDeviceConnection connection) =>
        _onboardProfilePointerMaps.Remove(connection);

    private async Task<byte> ReadKeyboardMappingSlotAsync(RazerHidDeviceConnection connection, CancellationToken token,
        bool forWrite = true)
    {
        if (!UsesOnboardProfilePointer(connection.Definition.ProductId))
            return await GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);

        // A previous selection or a cached GUID map cannot authorize a new mapping write.
        if (forWrite) InvalidateOnboardProfilePointerMap(connection);
        byte slot;
        try
        {
            slot = await ReadOnboardProfilePointerActiveIdAsync(connection, token, allowCachedSlot: false).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or TimeoutException or
            NotSupportedException or InvalidOperationException and not RazerEndpointContentionException)
        {
            throw new RazerMappingProfileUnconfirmedException(error);
        }
        if (forWrite && slot < 2) throw new RazerMappingProfileUnconfirmedException();
        ObserveOnboardProfile(connection.InstanceId, slot);
        return slot;
    }

    private async Task<byte> ReadOnboardProfilePointerActiveIdAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken, bool allowCachedSlot = true)
    {
        RequireReady(connection);
        var generation = GetCalibrationConnectionGeneration(connection);
        if (connection.IsDisconnected) throw new IOException("The keyboard was disconnected.");
        var slot = await ResolvePointerSlotAsync(connection, generation, cancellationToken, allowCachedSlot).ConfigureAwait(false);
        CheckPointerLink(connection, generation);
        return slot;
    }

    private async Task<byte> ResolvePointerSlotAsync(RazerHidDeviceConnection connection, long generation,
        CancellationToken cancellationToken, bool allowCachedSlot)
    {
        Guid pointer;
        try
        {
            pointer = await ReadOnboardProfileGuidAsync(connection, 1, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is NotSupportedException or InvalidOperationException)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"onboard pointer active: slot-1 pointer read failed ({exception.GetType().Name}); falling back.");
            return await ReadRawOnboardProfileIdForPointerFallbackAsync(connection, cancellationToken, allowCachedSlot)
                .ConfigureAwait(false);
        }

        if (pointer == OnboardPresetMap.FactoryMarker)
            return await ReadRawOnboardProfileIdForPointerFallbackAsync(connection, cancellationToken, allowCachedSlot: false)
                .ConfigureAwait(false);

        if (!OnboardPresetMap.IsUsable(pointer))
        {
            WriteDiagnostic(connection.Definition.ProductId,
                "onboard pointer active: slot-1 pointer GUID is empty; falling back.");
            return await ReadRawOnboardProfileIdForPointerFallbackAsync(connection, cancellationToken, allowCachedSlot)
                .ConfigureAwait(false);
        }

        if (!_onboardProfilePointerMaps.TryGetValue(connection, out var cached) || cached.Pointer != pointer ||
            cached.Generation != generation || Environment.TickCount64 - cached.Created >= 30_000)
        {
            var map = await ReadPresetsAsync(connection, null, cancellationToken).ConfigureAwait(false);
            CheckPointerLink(connection, generation);
            cached = new(pointer, generation, map);
            _onboardProfilePointerMaps.AddOrUpdate(connection, cached);
        }
        var matches = cached.Map.MatchingSlots(pointer);
        if (matches.Length == 1)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"onboard pointer active: slot={matches[0]} (pointer match, guid={pointer:N}, profiles={cached.Map.Count})");
            return matches[0];
        }

        WriteDiagnostic(connection.Definition.ProductId,
            $"onboard pointer active: pointer matches {matches.Length} profiles (guid={pointer:N}, profiles={cached.Map.Count}); falling back.");
        return await ReadRawOnboardProfileIdForPointerFallbackAsync(connection, cancellationToken, allowCachedSlot)
            .ConfigureAwait(false);
    }

    private async Task<byte> ReadRawOnboardProfileIdForPointerFallbackAsync(
        RazerHidDeviceConnection connection, CancellationToken cancellationToken, bool allowCachedSlot)
    {
        try
        {
            var raw = await ReadActiveOnboardProfileIdAsync(connection, cancellationToken).ConfigureAwait(false);
            var ids = raw < 2 ? null : await GetOnboardProfileIdsAsync(connection, cancellationToken).ConfigureAwait(false);
            var resolved = ids is not null && ids.Contains(raw) ? raw : (byte)0;
            WriteDiagnostic(connection.Definition.ProductId,
                $"onboard pointer active: slot={resolved} (raw 05:84={raw})");
            return resolved;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            // The raw id query is unavailable (a driver-mode mapping session or an
            // older firmware). Only then use a slot this session already confirmed,
            // and only when that slot still exists on the device.
            if (allowCachedSlot && IsMappingDriverModeActive(connection) &&
                TryGetConfirmedOnboardProfileSlot(connection, out var confirmed) &&
                await OnboardProfileExistsAsync(connection, confirmed, cancellationToken).ConfigureAwait(false))
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"onboard pointer active: slot={confirmed} (confirmed; raw 05:84 read failed: {exception.GetType().Name})");
                return confirmed;
            }

            WriteDiagnostic(connection.Definition.ProductId,
                $"onboard pointer active: raw 05:84 read failed ({exception.GetType().Name}); no confirmed slot returned.");
            return 0;
        }
    }

    private bool IsMappingDriverModeActive(RazerHidDeviceConnection connection) =>
        _mappingModeSessions.ContainsKey(connection.InstanceId) ||
        RazerDeviceModeOwnership.IsDriverModeHeld(connection.Definition.ProductId);

    private async Task<bool> OnboardProfileExistsAsync(
        RazerHidDeviceConnection connection, byte slot, CancellationToken cancellationToken)
    {
        try
        {
            var ids = await GetOnboardProfileIdsAsync(connection, cancellationToken).ConfigureAwait(false);
            return ids is not null && ids.Contains(slot);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private async Task<OnboardPresetMap> ReadPresetsAsync(RazerHidDeviceConnection connection,
        byte? requiredSlot, CancellationToken token)
    {
        var ids = await GetOnboardProfileIdsAsync(connection, token).ConfigureAwait(false) ?? [];
        return await OnboardPresetMap.ReadAsync(ids, requiredSlot,
            slot => ReadOnboardProfileGuidAsync(connection, slot, token)).ConfigureAwait(false);
    }

    private void CheckPointerLink(RazerHidDeviceConnection connection, long generation)
    {
        if (!HasCurrentLink(connection, generation))
            throw new IOException("The keyboard connection changed during onboard profile selection.");
    }

    private async Task<byte[]> ReadOnboardProfileStructureAsync(
        RazerHidDeviceConnection connection,
        byte profileId,
        bool requireComplete,
        CancellationToken cancellationToken)
    {
        RequireReady(connection);
        if (UsesAltProfileClass(connection))
        {
            throw new NotSupportedException(
                "The class 0x03 profile dialect has no profile name structure.");
        }

        var structure = new byte[RazerOnboardProfileProtocol.ProfileNameStructureLength];
        for (var offset = 0; offset < structure.Length; offset += RazerOnboardProfileProtocol.ProfileNameChunkSize)
        {
            var size = Math.Min(
                RazerOnboardProfileProtocol.ProfileNameChunkSize, structure.Length - offset);
            var request = RazerOnboardProfileProtocol.CreateGetProfileNameRequest(
                MiddlewareTransactionId, profileId, offset, size);
            var response = await ExecuteAsync(connection,
                new RazerHidRequest("razer_onboard_get_profile_name", request), cancellationToken)
                .ConfigureAwait(false);
            var chunk = RazerOnboardProfileProtocol.ParseProfileNameChunk(
                response, request, profileId, offset);
            if (requireComplete && chunk.Length < size)
            {
                throw new InvalidOperationException(
                    $"Profile {profileId} returned a truncated name structure at offset {offset}.");
            }
            chunk.AsSpan(0, Math.Min(chunk.Length, size)).CopyTo(structure.AsSpan(offset));
        }

        return structure;
    }

    private async Task<Guid> ReadOnboardProfileGuidAsync(
        RazerHidDeviceConnection connection, byte profileId, CancellationToken cancellationToken)
    {
        var request = RazerOnboardProfileProtocol.CreateGetProfileNameRequest(
            MiddlewareTransactionId, profileId, 0, RazerOnboardProfileProtocol.ProfileNameChunkSize);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_onboard_get_profile_name", request), cancellationToken)
            .ConfigureAwait(false);
        var chunk = RazerOnboardProfileProtocol.ParseProfileNameChunk(
            response, request, profileId, 0);
        return RazerOnboardProfileProtocol.DecodeProfileGuid(chunk);
    }

    private async Task SetOnboardProfilePointerAsync(
        RazerHidDeviceConnection connection, byte profileId, CancellationToken cancellationToken)
    {
        if (profileId < 2)
        {
            throw new ArgumentOutOfRangeException(
                nameof(profileId), "Slot 1 is the last-used profile pointer, not a selectable profile.");
        }

        var generation = GetCalibrationConnectionGeneration(connection);
        Task CheckLink()
        {
            CheckPointerLink(connection, generation);
            return Task.CompletedTask;
        }
        CheckPointerLink(connection, generation);
        var profiles = await ReadPresetsAsync(connection, profileId, cancellationToken).ConfigureAwait(false);
        var targetGuid = profiles.RequireUnique(profileId);

        var snapshot = await ReadOnboardProfileStructureAsync(
                connection, 1, requireComplete: true, cancellationToken)
            .ConfigureAwait(false);
        CheckPointerLink(connection, generation);
        var previousGuid = RazerOnboardProfileProtocol.DecodeProfileGuid(snapshot);
        if (previousGuid == targetGuid)
        {
            _onboardProfilePointerMaps.AddOrUpdate(connection, new(targetGuid, generation, profiles));
            return;
        }

        var pointerStructure = RazerOnboardProfileProtocol.CreateProfilePointerStructure(targetGuid);
        Exception? failure = null;
        var createCompleted = false;
        var restoreNeeded = true;
        try
        {
            await ExecuteWithoutResultAsync(connection,
                new RazerHidRequest("razer_onboard_set_profile_pointer_reset",
                    RazerOnboardProfileProtocol.CreateNewProfileRequest(MiddlewareTransactionId, 1)),
                cancellationToken, CheckLink).ConfigureAwait(false);
            createCompleted = true;
            await WriteOnboardProfileStructureAsync(connection, 1, pointerStructure, CheckLink, cancellationToken)
                .ConfigureAwait(false);
            await VerifyOnboardProfilePointerAsync(connection, targetGuid, generation, cancellationToken).ConfigureAwait(false);
        }
        catch (NotSupportedException exception) when (!createCompleted)
        {
            failure = exception;
            restoreNeeded = false;
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        if (failure is not null)
        {
            InvalidateOnboardProfilePointerMap(connection);
            if (restoreNeeded && HasCurrentLink(connection, generation))
            {
                try
                {
                    await WriteOnboardProfileStructureAsync(
                        connection, 1, snapshot, CheckLink, CancellationToken.None).ConfigureAwait(false);
                    await VerifyOnboardProfilePointerAsync(
                        connection, previousGuid, generation, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception restoreFailure)
                {
                    throw new IOException(
                        "Could not switch the onboard profile and failed to restore the previous pointer.",
                        new AggregateException(failure, restoreFailure));
                }
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
        }

        _onboardProfilePointerMaps.AddOrUpdate(connection, new(targetGuid, generation, profiles));
    }

    private async Task WriteOnboardProfileStructureAsync(
        RazerHidDeviceConnection connection, byte profileId, byte[] structure, Func<Task> checkLink, CancellationToken cancellationToken)
    {
        for (var offset = 0; offset < structure.Length; offset += RazerOnboardProfileProtocol.ProfileNameChunkSize)
        {
            var size = Math.Min(RazerOnboardProfileProtocol.ProfileNameChunkSize, structure.Length - offset);
            var request = RazerOnboardProfileProtocol.CreateSetProfileNameRequest(
                MiddlewareTransactionId, profileId, offset, structure.Length, structure.AsSpan(offset, size));
            await ExecuteWithoutResultAsync(connection,
                new RazerHidRequest("razer_onboard_set_profile_name", request), cancellationToken, checkLink)
                .ConfigureAwait(false);
        }
    }

    private async Task VerifyOnboardProfilePointerAsync(
        RazerHidDeviceConnection connection, Guid expected, long generation, CancellationToken cancellationToken)
    {
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < OnboardProfilePointerReadbackAttempts; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(OnboardProfilePointerReadbackDelay, cancellationToken).ConfigureAwait(false);
            }
            CheckPointerLink(connection, generation);
            try
            {
                var actual = await ReadOnboardProfileGuidAsync(connection, 1, cancellationToken).ConfigureAwait(false);
                if (actual == expected)
                {
                    CheckPointerLink(connection, generation);
                    return;
                }
                lastFailure = new IOException(
                    $"The device reported profile pointer {actual} instead of {expected}.");
            }
            catch (Exception exception) when (
                exception is RazerDeviceTimeoutException or RazerReportMismatchException or IOException)
            {
                lastFailure = exception;
            }
        }

        throw new IOException(
            $"The device did not confirm onboard profile pointer {expected}.", lastFailure);
    }
}
