using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed record StudioOnboardKeyboard(
    Func<CancellationToken, Task<byte?>> Read,
    Func<byte, CancellationToken, Task> Write,
    Func<CancellationToken, Task<StudioOnboardSlotInfo?>> ReadNames);

/// <summary>Owns slot verification and rollback independently of the Studio editor.</summary>
internal sealed class StudioOnboardDeviceAccess(
    Func<RazerHidDeviceService?> service,
    Func<IReadOnlyList<RazerHidDeviceConnection>> connections,
    Func<string, ushort, StudioOnboardKeyboard?> keyboard)
{
    private readonly Func<RazerHidDeviceService?> _service = service;
    private readonly Func<IReadOnlyList<RazerHidDeviceConnection>> _connections = connections;
    private readonly Func<string, ushort, StudioOnboardKeyboard?> _keyboard = keyboard;

    internal async Task<byte?> ReadAsync(
        string instanceId,
        ushort productId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_service() is { } service)
            {
                var hidConnection = _connections().FirstOrDefault(item =>
                    StudioLedSelection.SameInstance(item.InstanceId, instanceId));
                if (hidConnection is not null)
                {
                    if (hidConnection.Definition.ProductId != productId ||
                        !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead))
                    {
                        return null;
                    }
                    byte? active = null;
                    await service.RunExclusiveAsync(hidConnection, async token =>
                    {
                        var read = await service.GetActiveOnboardProfileIdAsync(hidConnection, token)
                            .ConfigureAwait(false);
                        active = read > 0 ? read : null;
                    }, cancellationToken).ConfigureAwait(false);
                    return active;
                }
            }

            if (_keyboard(instanceId, productId) is { } keyboard)
                return await keyboard.Read(cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            return null;
        }
    }

    /// <summary>Selects the physical keyboard slot so Studio and the device stay on the same profile.</summary>
    internal async Task WriteAsync(
        string instanceId,
        ushort productId,
        byte slot,
        CancellationToken cancellationToken)
    {
        if (slot == 0) throw new ArgumentOutOfRangeException(nameof(slot));
        if (_service() is { } service)
        {
            var hidConnection = _connections().FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.InstanceId, instanceId));
            if (hidConnection is not null)
            {
                if (hidConnection.Definition.ProductId != productId ||
                    !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead) ||
                    !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite))
                {
                    throw new NotSupportedException(
                        "The selected device cannot read and switch its onboard profile.");
                }
                await service.RunExclusiveAsync(hidConnection, async token =>
                {
                    var previous = await service.GetActiveOnboardProfileIdAsync(hidConnection, token)
                        .ConfigureAwait(false);
                    if (previous == 0)
                        throw new InvalidDataException("The current onboard profile is unavailable.");
                    if (previous == slot) return;
                    try
                    {
                        await service.SetActiveOnboardProfileIdAsync(hidConnection, slot, token)
                            .ConfigureAwait(false);
                        var actual = await service.GetActiveOnboardProfileIdAsync(hidConnection, token)
                            .ConfigureAwait(false);
                        if (actual != slot)
                        {
                            throw new InvalidOperationException(
                                $"The device kept onboard profile {actual} instead of {slot}.");
                        }
                    }
                    catch (Exception failure)
                    {
                        try
                        {
                            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                            await service.SetActiveOnboardProfileIdAsync(hidConnection, previous, cleanup.Token)
                                .ConfigureAwait(false);
                            var restored = await service.GetActiveOnboardProfileIdAsync(hidConnection, cleanup.Token)
                                .ConfigureAwait(false);
                            if (restored != previous)
                            {
                                throw new InvalidOperationException(
                                    $"The device kept onboard profile {restored} instead of {previous}.");
                            }
                        }
                        catch (Exception recovery)
                        {
                            throw new IOException(
                                "The onboard profile switch failed and the previous slot could not be restored.",
                                new AggregateException(failure, recovery));
                        }
                        throw;
                    }
                }, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        if (_keyboard(instanceId, productId) is { } keyboard)
        {
            await keyboard.Write(slot, cancellationToken).ConfigureAwait(false);
            return;
        }
        throw new InvalidOperationException("The selected keyboard is no longer connected.");
    }

    /// <summary>
    /// Actual onboard slot ids and stored names for the studio selector. Pointer
    /// keyboards keep a last-used pointer in slot 1, so only their real presets
    /// (2..N) are offered. Slot 1 on other keyboards is the default profile and
    /// has no stored name.
    /// </summary>
    internal async Task<StudioOnboardSlotInfo?> ReadNamesAsync(
        string instanceId,
        ushort productId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_service() is { } service)
            {
                var hidConnection = _connections().FirstOrDefault(item =>
                    StudioLedSelection.SameInstance(item.InstanceId, instanceId));
                if (hidConnection is not null)
                {
                    if (hidConnection.Definition.ProductId != productId ||
                        !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead))
                    {
                        return null;
                    }

                    return await service.RunExclusiveAsync(hidConnection, async token =>
                    {
                        var names = new Dictionary<byte, string>();
                        IReadOnlyList<byte>? ids = null;
                        try
                        {
                            ids = await service.GetOnboardProfileIdsAsync(hidConnection, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                        {
                            // Without 0x81 the fallback range below is the best we have.
                        }

                        var pointerSlots = RazerHidDeviceService.UsesOnboardProfilePointer(productId);
                        var slots = ids is { Count: > 0 }
                            ? (pointerSlots ? ids.Where(id => id >= 2) : ids)
                                .Distinct().OrderBy(id => id).ToArray()
                            : [];
                        if (slots.Length == 0)
                        {
                            var first = pointerSlots ? 2 : 1;
                            slots = Enumerable.Range(first, 6 - first).Select(id => (byte)id).ToArray();
                        }

                        // Try every real slot; pointer keyboards already filtered slot 1,
                        // while non-pointer models may store a user-visible preset name.
                        foreach (var slot in slots)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                var name = await service.GetOnboardProfileNameAsync(hidConnection, slot, token)
                                    .ConfigureAwait(false);
                                if (!string.IsNullOrWhiteSpace(name)) names[slot] = name.Trim();
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                            {
                                // Names are optional: keep the generic label for this
                                // slot and still try the rest instead of dropping names.
                            }
                        }

                        return new StudioOnboardSlotInfo(slots, names);
                    }, cancellationToken).ConfigureAwait(false);
                }
            }

            if (_keyboard(instanceId, productId) is { } keyboard)
                return await keyboard.ReadNames(cancellationToken).ConfigureAwait(false);

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            return null;
        }
    }

}
