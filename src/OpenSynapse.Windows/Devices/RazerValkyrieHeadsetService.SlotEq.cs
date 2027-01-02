using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;
using Wire = OpenSynapse.Windows.Protocols.BlackSharkWire;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerValkyrieHeadsetService
{
    private bool UsesEqSlots => RazerHeadsetEqCatalog.UsesPositionSlots(_productId);

    private async Task<RazerHeadsetEqualizerState?> ProbeSlotEqAsync(
        List<string> errors, CancellationToken token, bool bypassBackoff)
    {
        if (!UsesEqSlots || (!bypassBackoff && _backoff?.IsCoolingDown == true)) return null;
        try { return await ReadSlotEqualizerAsync(true, token).ConfigureAwait(false); }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"EQ slots: {exception.Message}");
            return null;
        }
    }

    private async Task<byte[]> QuerySlotAsync(string command, byte[] arguments, CancellationToken token)
    {
        // AudioValkyrie shares the Pro's position/order envelope, not its admission or THX route.
        var reply = await new BlackSharkHeadsetTransport(_transport).SendAsync(
            Wire.Encode(command, _direction != 0, arguments), token).ConfigureAwait(false);
        return reply?.Arguments ?? throw new IOException($"EQ slot command {command} returned no matching response.");
    }

    private async Task<byte[][]> ReadSlotOrdersAsync(CancellationToken token)
    {
        var slots = new List<byte[]>();
        for (byte position = 0; position < BlackSharkEqualizerSettings.SlotCount; position++)
        {
            var order = await QuerySlotAsync("eq-order", [position], token).ConfigureAwait(false);
            if (order[Wire.Position] == Wire.Empty) continue;
            if (order[Wire.Position] != position || order[Wire.Enabled] > 1 ||
                order[Wire.Active] > 1 || order[Wire.Custom] > 1)
                throw new InvalidDataException($"Invalid EQ order at slot {position + 1}.");
            slots.Add(order);
        }
        if (slots.Count(order => order[Wire.Active] == 1 && order[Wire.Enabled] == 1) != 1 ||
            slots.Count(order => order[Wire.Active] == 1) != 1)
            throw new InvalidDataException("The headset did not report one enabled, active EQ slot.");
        return slots.ToArray();
    }

    private async Task<byte[]> ReadSlotBandsAsync(byte position, CancellationToken token)
    {
        var reply = await QuerySlotAsync("eq-bands-with-profile", [position], token).ConfigureAwait(false);
        var bands = reply[Wire.CurveStart..];
        ValidateSlotBands(bands);
        return bands;
    }

    private static void ValidateSlotBands(byte[] bands)
    {
        if (bands.Length != BlackSharkEqualizerSettings.BandCount || bands.Any(value =>
            Math.Abs((int)RazerValkyrieHeadsetProtocol.DecodeEqBandLevel(value)) > BlackSharkEqualizerSettings.MaxGain))
            throw new InvalidDataException("EQ slots require ten bands between -6 and +6 dB.");
    }

    private async Task<RazerHeadsetEqualizerState> ReadSlotEqualizerAsync(bool includeBands, CancellationToken token)
    {
        var slots = await ReadSlotOrdersAsync(token).ConfigureAwait(false);
        var active = slots.Single(order => order[Wire.Active] == 1)[Wire.Position];
        var bands = includeBands ? await ReadSlotBandsAsync(active, token).ConfigureAwait(false) : null;
        return new(active, bands)
        {
            Slots = slots.Select(order => new RazerHeadsetEqSlot(
                order[Wire.Position], order[Wire.CloudPreset], order[Wire.Custom] == 1)).ToArray(),
        };
    }

    private async Task<RazerHeadsetEqSnapshot> EditSlotEqAsync(byte position, byte[]? bands, CancellationToken token)
    {
        if (position >= BlackSharkEqualizerSettings.SlotCount) throw new ArgumentOutOfRangeException(nameof(position));
        if (bands is not null) ValidateSlotBands(bands);
        var before = await ReadSlotOrdersAsync(token).ConfigureAwait(false);
        if (!before.Any(order => order[Wire.Position] == position))
            throw new InvalidDataException($"EQ slot {position + 1} is not populated on this headset.");
        var previous = before.Single(order => order[Wire.Active] == 1)[Wire.Position];
        var oldBands = bands is null ? [] : await ReadSlotBandsAsync(position, token).ConfigureAwait(false);
        var after = before.Select(order =>
        {
            var edited = order.ToArray();
            edited[Wire.Active] = (byte)(edited[Wire.Position] == position ? 1 : 0);
            if (edited[Wire.Position] == position)
            {
                edited[Wire.Enabled] = 1;
                if (bands is not null) edited[Wire.Custom] = 1;
            }
            return edited;
        }).ToArray();
        if (bands is null && before.Zip(after).All(pair => pair.First.SequenceEqual(pair.Second)))
            return new(previous, position, oldBands) { SlotOrders = before };
        try
        {
            await WriteSlotEqAsync(after, position, bands, token).ConfigureAwait(false);
            _diagnostic?.Invoke($"Valkyrie EQ slot verified: pid={_productId:X4} active={position} curve={bands is not null}");
        }
        catch (Exception original)
        {
            try { await WriteSlotEqAsync(before, position, bands is null ? null : oldBands, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error)
            {
                throw new InvalidOperationException($"EQ slot edit failed: {original.Message}. Restore failed: {error.Message}", original);
            }
            throw;
        }
        return new(previous, position, oldBands) { SlotOrders = before };
    }

    private async Task WriteSlotEqAsync(byte[][] orders, byte position, byte[]? bands, CancellationToken token)
    {
        try
        {
            await QuerySlotAsync("eq-batch", [Wire.BatchBegin], token).ConfigureAwait(false);
            if (bands is not null)
                await QuerySlotAsync("set-eq-bands-with-profile", [position, .. bands], token).ConfigureAwait(false);
            foreach (var order in orders)
                await QuerySlotAsync("set-eq-order", order, token).ConfigureAwait(false);
        }
        finally { await QuerySlotAsync("eq-batch", [Wire.BatchEnd], CancellationToken.None).ConfigureAwait(false); }
        for (var attempt = 0; ; attempt++)
        {
            var actual = await ReadSlotOrdersAsync(token).ConfigureAwait(false);
            var actualBands = bands is null ? null : await ReadSlotBandsAsync(position, token).ConfigureAwait(false);
            if (actual.Length == orders.Length && orders.Zip(actual).All(pair => pair.First.SequenceEqual(pair.Second)) &&
                (bands is null || bands.SequenceEqual(actualBands!))) return;
            if (attempt == 2) throw new IOException($"EQ slot {position + 1} readback did not match the requested selection or curve.");
            await Task.Delay(120, token).ConfigureAwait(false);
        }
    }

    public async Task<RazerHeadsetEqSnapshot> SelectSlotEqAsync(byte position, CancellationToken token = default)
    {
        if (!UsesEqSlots) throw new NotSupportedException("This headset has no position-based EQ slots.");
        await _eqGate.WaitAsync(token).ConfigureAwait(false);
        try { return await EditSlotEqAsync(position, null, token).ConfigureAwait(false); }
        finally { _eqGate.Release(); }
    }

    public Task RestoreSlotEqAsync(RazerHeadsetEqSnapshot snapshot, CancellationToken token = default) =>
        ExecuteEqAsync(ct => UsesEqSlots && snapshot.SlotOrders is { } orders
            ? WriteSlotEqAsync(orders, snapshot.EditedPreset, snapshot.EditedBands.Length == 0 ? null : snapshot.EditedBands, ct)
            : Task.FromException(new InvalidOperationException("No physical EQ slot snapshot is available.")), token);
}
