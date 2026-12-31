using System.Collections.Concurrent;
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
    private static readonly TimeSpan OnboardProfilePointerMapTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan OnboardProfilePointerReadbackDelay = TimeSpan.FromMilliseconds(200);
    private static readonly Guid AllOnesProfileGuid = new("ffffffff-ffff-ffff-ffff-ffffffffffff");
    // Factory firmware puts this literal in the GUID field of the working copy.
    private static readonly Guid LastUseSynapse = new("Last-Use Synapse"u8);
    private const int OnboardProfilePointerReadbackAttempts = 8;

    private readonly ConcurrentDictionary<string, OnboardProfilePointerMap> _onboardProfilePointerMaps =
        new(StringComparer.OrdinalIgnoreCase);

    private sealed record OnboardProfilePointerMap(
        DateTimeOffset RefreshedAt,
        Guid LastPointerGuid,
        IReadOnlyList<(byte Slot, Guid Guid)> Profiles);

    /// <summary>
    /// The Huntsman V3 Pro family keeps the last-used profile GUID in slot 1; the real
    /// presets live in slots 2..n. Selecting a slot writes that GUID to slot 1, not 05:04.
    /// </summary>
    public static bool UsesOnboardProfilePointer(ushort productId) =>
        OnboardProfilePointerProducts.Contains(RazerProductAliases.Canonical(productId));

    private static bool IsUsableProfilePointerGuid(Guid guid) =>
        guid != Guid.Empty && guid != AllOnesProfileGuid && guid != LastUseSynapse;

    private void InvalidateOnboardProfilePointerMap(RazerHidDeviceConnection connection)
    {
        _onboardProfilePointerMaps.TryRemove(connection.InstanceId, out _);
    }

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

        if (pointer == LastUseSynapse)
            return await ReadRawOnboardProfileIdForPointerFallbackAsync(connection, cancellationToken, allowCachedSlot: false)
                .ConfigureAwait(false);

        if (!IsUsableProfilePointerGuid(pointer))
        {
            WriteDiagnostic(connection.Definition.ProductId,
                "onboard pointer active: slot-1 pointer GUID is empty; falling back.");
            return await ReadRawOnboardProfileIdForPointerFallbackAsync(connection, cancellationToken, allowCachedSlot)
                .ConfigureAwait(false);
        }

        var map = await GetOnboardProfilePointerMapAsync(connection, pointer, cancellationToken)
            .ConfigureAwait(false);
        var matches = map.Profiles.Where(item => item.Guid == pointer).Select(item => item.Slot).ToArray();
        if (matches.Length == 1)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"onboard pointer active: slot={matches[0]} (pointer match, guid={pointer:N}, profiles={map.Profiles.Count})");
            return matches[0];
        }

        WriteDiagnostic(connection.Definition.ProductId,
            $"onboard pointer active: pointer matches {matches.Length} profiles (guid={pointer:N}, profiles={map.Profiles.Count}); falling back.");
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

    private async Task<OnboardProfilePointerMap> GetOnboardProfilePointerMapAsync(
        RazerHidDeviceConnection connection, Guid pointerGuid, CancellationToken cancellationToken)
    {
        if (_onboardProfilePointerMaps.TryGetValue(connection.InstanceId, out var cached) &&
            cached.LastPointerGuid == pointerGuid &&
            DateTimeOffset.UtcNow - cached.RefreshedAt < OnboardProfilePointerMapTtl)
        {
            return cached;
        }

        var ids = await GetOnboardProfileIdsAsync(connection, cancellationToken).ConfigureAwait(false) ?? [];
        var profiles = new List<(byte Slot, Guid Guid)>();
        foreach (var id in ids.Where(id => id >= 2).Distinct().OrderBy(id => id))
        {
            var guid = await ReadOnboardProfileGuidAsync(connection, id, cancellationToken).ConfigureAwait(false);
            if (IsUsableProfilePointerGuid(guid))
            {
                profiles.Add((id, guid));
            }
        }

        var map = new OnboardProfilePointerMap(DateTimeOffset.UtcNow, pointerGuid, profiles);
        _onboardProfilePointerMaps[connection.InstanceId] = map;
        return map;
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

        var ids = await GetOnboardProfileIdsAsync(connection, cancellationToken).ConfigureAwait(false) ?? [];
        var slots = ids.Where(id => id >= 2).Distinct().OrderBy(id => id).ToArray();
        if (!slots.Contains(profileId))
        {
            throw new InvalidOperationException(
                $"Onboard profile {profileId} is not present on this device.");
        }

        var profiles = new List<(byte Slot, Guid Guid)>();
        foreach (var slot in slots)
        {
            var guid = await ReadOnboardProfileGuidAsync(connection, slot, cancellationToken).ConfigureAwait(false);
            if (IsUsableProfilePointerGuid(guid))
            {
                profiles.Add((slot, guid));
            }
        }

        var target = profiles.Where(item => item.Slot == profileId).ToArray();
        if (target.Length != 1)
        {
            throw new InvalidOperationException(
                $"Onboard profile {profileId} has no usable profile identity.");
        }
        var targetGuid = target[0].Guid;
        if (profiles.Count(item => item.Guid == targetGuid) != 1)
        {
            throw new InvalidOperationException(
                $"Onboard profile {profileId} shares its identity with another onboard profile.");
        }

        var snapshot = await ReadOnboardProfileStructureAsync(
                connection, 1, requireComplete: true, cancellationToken)
            .ConfigureAwait(false);
        var previousGuid = RazerOnboardProfileProtocol.DecodeProfileGuid(snapshot);
        if (previousGuid == targetGuid)
        {
            _onboardProfilePointerMaps[connection.InstanceId] =
                new OnboardProfilePointerMap(DateTimeOffset.UtcNow, targetGuid, profiles);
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
                cancellationToken).ConfigureAwait(false);
            createCompleted = true;
            await WriteOnboardProfileStructureAsync(connection, 1, pointerStructure, cancellationToken)
                .ConfigureAwait(false);
            await VerifyOnboardProfilePointerAsync(connection, targetGuid, cancellationToken).ConfigureAwait(false);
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
            if (restoreNeeded)
            {
                try
                {
                    await WriteOnboardProfileStructureAsync(
                        connection, 1, snapshot, CancellationToken.None).ConfigureAwait(false);
                    await VerifyOnboardProfilePointerAsync(
                        connection, previousGuid, CancellationToken.None).ConfigureAwait(false);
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

        _onboardProfilePointerMaps[connection.InstanceId] =
            new OnboardProfilePointerMap(DateTimeOffset.UtcNow, targetGuid, profiles);
    }

    private async Task WriteOnboardProfileStructureAsync(
        RazerHidDeviceConnection connection, byte profileId, byte[] structure, CancellationToken cancellationToken)
    {
        for (var offset = 0; offset < structure.Length; offset += RazerOnboardProfileProtocol.ProfileNameChunkSize)
        {
            var size = Math.Min(RazerOnboardProfileProtocol.ProfileNameChunkSize, structure.Length - offset);
            var request = RazerOnboardProfileProtocol.CreateSetProfileNameRequest(
                MiddlewareTransactionId, profileId, offset, structure.Length, structure.AsSpan(offset, size));
            await ExecuteWithoutResultAsync(connection,
                new RazerHidRequest("razer_onboard_set_profile_name", request), cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private async Task VerifyOnboardProfilePointerAsync(
        RazerHidDeviceConnection connection, Guid expected, CancellationToken cancellationToken)
    {
        Exception? lastFailure = null;
        for (var attempt = 0; attempt < OnboardProfilePointerReadbackAttempts; attempt++)
        {
            if (attempt > 0)
            {
                await Task.Delay(OnboardProfilePointerReadbackDelay, cancellationToken).ConfigureAwait(false);
            }
            try
            {
                var actual = await ReadOnboardProfileGuidAsync(connection, 1, cancellationToken).ConfigureAwait(false);
                if (actual == expected)
                {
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
