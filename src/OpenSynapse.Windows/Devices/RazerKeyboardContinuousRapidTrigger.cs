using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal static class RazerKeyboardContinuousRapidTrigger
{
    // The caller holds the HID transaction and has committed any mapping slot switch.
    internal static async Task<bool> ApplyAsync(RazerHidDeviceService service, RazerHidDeviceConnection connection,
        byte slot, bool enabled, CancellationToken token)
    {
        // Unlike Mod Tap, RT writes the preset first. The live copy can differ from it.
        var mirror = RazerHidDeviceService.UsesOnboardProfilePointer(connection.Definition.ProductId);
        if (mirror && slot <= 1) throw new RazerReportMismatchException("Continuous RT requires an active preset.");
        byte[] slots = mirror ? [slot, 1] : [slot];
        var changes = new List<RazerAnalogKeyContinuousRapidTrigger>(2);
        foreach (var id in slots)
        {
            var state = await service.GetAnalogKeyContinuousRapidTriggerAsync(connection, id, token).ConfigureAwait(false);
            if (state.ClassId != id) throw new InvalidDataException("Unexpected Continuous Rapid Trigger profile.");
            if (state.Enabled != enabled) changes.Add(state);
        }

        var attempted = 0;
        try
        {
            if (changes.Count != 0)
            {
                await service.RunMappingModeSessionAsync(connection, async ct =>
                {
                    for (var i = 0; i < changes.Count; i++)
                    {
                        await service.WriteContinuousRapidTriggerAsync(connection, changes[i].ClassId, enabled, ct,
                            beforeAttempt: async () =>
                            {
                                await ConfirmSlotAsync(ct).ConfigureAwait(false);
                                attempted = i + 1; // A busy retry is still the same copy.
                            }).ConfigureAwait(false);
                    }
                }, token, forWrite: true).ConfigureAwait(false);
                foreach (var id in slots) await VerifyAsync(new(id, enabled), token).ConfigureAwait(false);
            }
            await ConfirmSlotAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return attempted != 0;
        }
        catch (Exception failure) when (attempted != 0)
        {
            var errors = new List<Exception> { failure };
            foreach (var original in changes.Take(attempted))
            {
                using var restore = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try
                {
                    await service.RunMappingModeSessionAsync(connection, async ct =>
                    {
                        // Only slot 1 changes ownership when a different preset is selected.
                        await service.WriteContinuousRapidTriggerAsync(connection, original.ClassId, original.Enabled, ct,
                            beforeAttempt: mirror && original.ClassId == 1 ? () => ConfirmSlotAsync(ct) : null).ConfigureAwait(false);
                    }, restore.Token, forWrite: true).ConfigureAwait(false);
                    await VerifyAsync(original, restore.Token).ConfigureAwait(false);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 1) throw new AggregateException("Continuous Rapid Trigger apply and restore failed.", errors);
            if (failure is NotSupportedException)
                throw new IOException("The keyboard rejected the Continuous Rapid Trigger update.", failure);
            throw;
        }

        async Task ConfirmSlotAsync(CancellationToken ct)
        {
            if (mirror) await service.ConfirmMirrorSlotAsync(connection, slot, ct).ConfigureAwait(false);
            else if (await service.GetActiveOnboardProfileIdAsync(connection, ct).ConfigureAwait(false) != slot)
                throw new InvalidDataException("The active profile changed during Continuous Rapid Trigger replay.");
        }

        async Task VerifyAsync(RazerAnalogKeyContinuousRapidTrigger expected, CancellationToken ct)
        {
            var actual = await service.GetAnalogKeyContinuousRapidTriggerAsync(connection, expected.ClassId, ct)
                .ConfigureAwait(false);
            if (actual != expected)
                throw new InvalidDataException($"Continuous Rapid Trigger did not match on profile {expected.ClassId}.");
        }
    }
}
