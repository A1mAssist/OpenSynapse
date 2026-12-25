using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal static class RazerKeyboardSnapTap
{
    // The caller owns the HID transaction. A later save failure can invoke the returned undo outside it.
    internal static async Task<Func<CancellationToken, Task>?> ApplyAsync(RazerHidDeviceService service,
        RazerHidDeviceConnection connection, byte slot, bool enabled, IReadOnlyList<RazerAnalogSnapTapPair>? pairs,
        CancellationToken token)
    {
        var mirror = RazerHidDeviceService.UsesOnboardProfilePointer(connection.Definition.ProductId);
        if (mirror && slot <= 1) throw new RazerReportMismatchException("Snap Tap requires an active preset.");
        var preset = await service.GetAnalogSnapTapAsync(connection, slot, token).ConfigureAwait(false);
        var legacy = service.UsesLegacySnapTap(connection);
        var live = mirror ? await service.ReadSnapTapAsync(connection, 1, legacy, token).ConfigureAwait(false) : null;
        var target = preset with { Enabled = enabled, Pairs = pairs ?? preset.Pairs };
        var changePreset = !Matches(preset, target);
        if (changePreset || live is not null && !Matches(live, target))
        {
            AnalogKeyboardLayouts.TryGetSnapTap(connection.Definition.ProductId, out var layout);
            RazerAnalogKeyProtocol.ValidateSnapTap(layout, enabled, target.Pairs, legacy);
        }
        var wrotePreset = false;
        var wroteLive = false;
        try
        {
            if (changePreset) await WriteAsync(target, token).ConfigureAwait(false);
            if (live is not null)
            {
                // Some firmware updates the working copy when the preset write leaves driver mode.
                var current = changePreset ? await service.ReadSnapTapAsync(connection, 1, legacy, token).ConfigureAwait(false) : live;
                if (!Matches(current, target))
                {
                    await WriteAsync(target with { ProfileId = 1 }, token).ConfigureAwait(false);
                    await VerifyAsync(target, token).ConfigureAwait(false);
                }
                await service.ConfirmMirrorSlotAsync(connection, slot, token).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            return wrotePreset || wroteLive ? RestoreAsync : null;
        }
        catch (Exception failure) when (wrotePreset || wroteLive)
        {
            try { await RestoreAsync(CancellationToken.None).ConfigureAwait(false); }
            catch (Exception rollback) { throw new AggregateException("Snap Tap apply and restore failed.", failure, rollback); }
            throw;
        }

        static bool Matches(RazerAnalogSnapTapState actual, RazerAnalogSnapTapState expected) =>
            actual.Enabled == expected.Enabled && actual.Pairs.SequenceEqual(expected.Pairs);

        async Task VerifyAsync(RazerAnalogSnapTapState expected, CancellationToken ct)
        {
            var actual = await service.ReadSnapTapAsync(connection, expected.ProfileId, legacy, ct).ConfigureAwait(false);
            if (!Matches(actual, expected))
                throw new InvalidDataException($"Snap Tap readback did not match profile {expected.ProfileId}.");
        }

        async Task WriteAsync(RazerAnalogSnapTapState value, CancellationToken ct, bool restoring = false)
        {
            async Task BeforeAttemptAsync()
            {
                if (mirror && (!restoring || value.ProfileId == 1))
                    await service.ConfirmMirrorSlotAsync(connection, slot, ct).ConfigureAwait(false);
                // An acknowledgement can be lost after the device accepted the write.
                if (value.ProfileId == slot) wrotePreset = true;
                else wroteLive = true;
            }
            await service.WriteSnapTapAsync(connection, value, legacy, ct, beforeAttempt: BeforeAttemptAsync).ConfigureAwait(false);
            await VerifyAsync(value, ct).ConfigureAwait(false);
        }

        async Task RestoreAsync(CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            await service.RunExclusiveAsync(connection, async restore =>
            {
                var failures = new List<Exception>();
                if (wrotePreset)
                {
                    try { await WriteAsync(preset, restore, restoring: true).ConfigureAwait(false); }
                    catch (Exception error) { failures.Add(error); }
                }
                if (live is not null)
                {
                    try
                    {
                        // A preset write may also have changed slot 1 without a separate live write.
                        if (wroteLive || !Matches(await service.ReadSnapTapAsync(connection, 1, legacy, restore).ConfigureAwait(false), live))
                        {
                            await WriteAsync(live, restore, restoring: true).ConfigureAwait(false);
                            await VerifyAsync(preset, restore).ConfigureAwait(false);
                        }
                    }
                    catch (Exception error) { failures.Add(error); }
                }
                if (failures.Count > 0) throw new AggregateException("Snap Tap restore failed.", failures);
            }, timeout.Token).ConfigureAwait(false);
        }
    }
}
