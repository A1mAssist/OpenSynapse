using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;
using Wire = OpenSynapse.Windows.Protocols.BlackSharkWire;
using static OpenSynapse.Windows.Protocols.BlackSharkV3ProProtocol;

namespace OpenSynapse.Windows.Devices;

internal sealed record BlackSharkEqSlot(byte[] Order, int[] Levels)
{
    internal byte Position => Order[Wire.Position];
    internal bool Active => Order[Wire.Active] == 1;
    internal byte CloudPresetId => Order[Wire.CloudPreset];
    internal bool Custom => Order[Wire.Custom] == 1;
}

internal sealed record BlackSharkSpeakerOutput(BlackSharkEqSlot[] Slots, bool FirmwareEqEnabled, ThxAudioStatus? Thx);

public sealed partial class BlackSharkHeadsetService
{
    // Page edits and profile replay open separate sessions on the same headset.
    private static readonly SemaphoreSlim SpeakerEqGate = new(1, 1);

    internal async Task<BlackSharkEqSlot[]> ReadSpeakerEqAsync(CancellationToken token)
    {
        await SpeakerEqGate.WaitAsync(token).ConfigureAwait(false);
        try { return await ReadSlotsAsync(token).ConfigureAwait(false); }
        finally { SpeakerEqGate.Release(); }
    }

    private async Task<BlackSharkEqSlot[]> ReadSlotsAsync(CancellationToken token)
    {
        if (!SupportsSpeakerEq(_connection.ProductId)) throw new NotSupportedException("Unknown BlackShark EQ layout.");
        var slots = new List<BlackSharkEqSlot>();
        for (byte position = 0; position < BlackSharkEqualizerSettings.SlotCount; position++)
        {
            var order = await ReadEqDataAsync("eq-order", position, token).ConfigureAwait(false);
            if (order[Wire.Position] == Wire.Empty) continue; // The firmware marks unpopulated positions with FF.
            if (order[Wire.Enabled] > 1 || order[Wire.Active] > 1 || order[Wire.Custom] > 1)
                throw new InvalidDataException($"Invalid EQ order flags at slot {position + 1}.");
            var reply = await ReadEqDataAsync("eq-bands-with-profile", position, token).ConfigureAwait(false);
            var levels = reply[Wire.CurveStart..].Select(value => (int)RazerValkyrieHeadsetProtocol.DecodeEqBandLevel(value)).ToArray();
            if (levels.Any(value => Math.Abs(value) > BlackSharkEqualizerSettings.MaxGain))
                throw new InvalidDataException($"Invalid EQ gain at slot {position + 1}.");
            slots.Add(new(order, levels));
        }
        if (slots.Count == 0) throw new InvalidDataException("The headset returned no populated EQ slots.");
        return slots.ToArray();
    }

    private async Task<byte[]> ReadEqDataAsync(string command, byte position, CancellationToken token)
    {
        var reply = await _transport.SendAsync(Wire.Encode(command, _connection.Wireless, [position]), token).ConfigureAwait(false);
        return reply?.Arguments ?? throw new IOException($"EQ slot {position + 1}, command 0x{Wire.Opcode(command):X2}: no reply.");
    }

    internal async Task<BlackSharkSpeakerOutput> ApplySpeakerEqAsync(BlackSharkEqualizerSettings settings,
        CancellationToken token, Func<BlackSharkSpeakerOutput, CancellationToken, Task>? saveVerified = null,
        bool? spatialEnabled = null)
    {
        settings.Validate();
        await SpeakerEqGate.WaitAsync(token);
        try
        {
            var before = await ReadSlotsAsync(token);
            if (settings.ActiveSlot is byte active && !before.Any(slot => slot.Position == active) ||
                settings.Curves.Keys.Any(position => !before.Any(slot => slot.Position == position)))
                throw new InvalidDataException("The selected EQ slot is not populated on this headset.");
            var playing = settings.ActiveSlot is byte target ? before.Single(slot => slot.Position == target) : ActiveSlot(before);
            var firmware = await ReadFirmwareEqEnabledAsync(token);
            var thx = _speakerThx is null ? null : await _speakerThx.ReadAsync(ThxAudioEndpoint.Headphones, token);
            if (thx?.State is null && (spatialEnabled.HasValue || (thx is not null &&
                thx.Error is not ("ThxNativeMissing" or "ThxRebootRequired" or "ThxServiceMissing") &&
                !(firmware && thx.Availability == ThxAudioAvailability.ComponentsUnavailable))))
                throw new IOException(thx?.Error ?? "Cannot read the THX playback endpoint.");

            var edits = new List<(BlackSharkEqSlot Before, BlackSharkEqSlot After, bool CurveChanged)>();
            foreach (var slot in before)
            {
                var order = slot.Order.ToArray();
                if (settings.ActiveSlot is byte selected)
                {
                    order[Wire.Active] = (byte)(slot.Position == selected ? 1 : 0);
                    if (slot.Position == selected) order[Wire.Enabled] = 1;
                }
                var curve = settings.Curves.GetValueOrDefault(slot.Position);
                var levels = curve?.Levels ?? slot.Levels;
                if (curve is not null) order[Wire.Custom] = curve.Custom ? (byte)1 : (byte)0;
                var curveChanged = !levels.SequenceEqual(slot.Levels);
                if (curveChanged || !order.SequenceEqual(slot.Order))
                    edits.Add((slot, new(order, levels), curveChanged));
            }

            // Both the 0576 and 101C bundles leave spatial mode for cloud IDs above the four native presets.
            var previousRender = thx?.State;
            var spatial = playing.CloudPresetId <= 3 && (spatialEnabled ?? previousRender?.SpatialEnabled) == true;
            string? preset = null;
            double[]? gains = null;
            if (spatial && previousRender is not null)
            {
                if (HasRenderCurve(previousRender))
                {
                    preset = GetRenderPreset(previousRender, playing.CloudPresetId);
                    gains = Array.ConvertAll(settings.Curves.GetValueOrDefault(playing.Position)?.Levels ?? playing.Levels,
                        db => (double)db);
                }
                else
                {
                    // THX V4 can report both switches without a restorable curve. An explicit toggle
                    // can leave that curve untouched if the headset EQ is unchanged.
                    if (spatialEnabled is not true || edits.Count != 0)
                        throw new InvalidDataException("Cannot read the current THX preset and curve.");
                    _diagnostic?.Invoke($"BlackShark THX switches only: presetKnown={previousRender.SelectedPresetId is not null} " +
                        $"bands={previousRender.EqualizerBands.Count}");
                }
            }
            var changeRender = previousRender is not null && !RenderMatches(previousRender, spatial, spatial, preset, gains);

            var undo = new Stack<Func<Task>>();
            try
            {
                var actual = before;
                var routeChanged = edits.Count > 0 || firmware == spatial || changeRender;
                if (routeChanged)
                {
                    // Restore the firmware switch last: a native spatial change can also affect the route.
                    undo.Push(async () =>
                    {
                        if (await ReadFirmwareEqEnabledAsync(CancellationToken.None) != firmware)
                            await SetFirmwareEqEnabledAsync(firmware, CancellationToken.None);
                    });
                }
                if (edits.Count > 0)
                {
                    undo.Push(() => WriteAndVerifyAsync(edits, true, CancellationToken.None));
                    actual = await WriteAndVerifyAsync(edits, false, token);
                }
                var activeSlot = ActiveSlot(actual);
                if (activeSlot.Position != playing.Position || activeSlot.CloudPresetId != playing.CloudPresetId ||
                    (gains is not null && !activeSlot.Levels.Select(db => (double)db).SequenceEqual(gains)))
                    throw new IOException("The active EQ slot changed during playback routing.");
                if (firmware == spatial)
                {
                    await SetFirmwareEqEnabledAsync(!spatial, token);
                }
                if (changeRender)
                {
                    undo.Push(() => RestoreRenderAsync(previousRender!));
                    thx = await SetRenderAsync(thx!, spatial, spatial, preset, gains, token);
                }
                var actualFirmware = routeChanged ? await ReadFirmwareEqEnabledAsync(token) : firmware;
                if (actualFirmware == spatial) throw new IOException("Firmware EQ does not match the final playback route.");
                if (routeChanged && previousRender is not null && !changeRender)
                {
                    thx = await _speakerThx!.ReadAsync(ThxAudioEndpoint.Headphones, token);
                    if (thx.State is not { } current || !RenderMatches(current, spatial, spatial, preset, gains))
                    {
                        undo.Push(() => RestoreRenderAsync(previousRender));
                        throw new IOException(thx.Error ?? "THX playback route readback failed.");
                    }
                }
                var output = new BlackSharkSpeakerOutput(actual, actualFirmware, thx);
                if (saveVerified is not null) await saveVerified(output, token);
                return output;
            }
            catch (Exception original) when (undo.Count > 0)
            {
                var failures = new List<string>();
                foreach (var restore in undo)
                {
                    try { await restore(); }
                    catch (Exception error) { failures.Add(error.Message); }
                }
                if (failures.Count > 0) throw new IOException($"{original.Message} EQ restore failed: {string.Join("; ", failures)}", original);
                throw;
            }
        }
        finally { SpeakerEqGate.Release(); }
    }

    private static BlackSharkEqSlot ActiveSlot(BlackSharkEqSlot[] slots)
    {
        if (slots.Count(slot => slot.Active) != 1)
            throw new InvalidDataException("The headset must report exactly one active EQ slot to route playback.");
        return slots.First(slot => slot.Active);
    }

    private static string GetRenderPreset(ThxAudioState state, byte cloudPresetId)
    {
        var preset = cloudPresetId switch { 1 => "game", 2 => "music", 3 => "movie", _ => "custom" };
        return state.Presets.FirstOrDefault(p => string.Equals(p.Id, preset, StringComparison.OrdinalIgnoreCase))?.Id
            ?? throw new InvalidDataException($"THX playback preset '{preset}' is unavailable.");
    }

    private async Task<bool> ReadFirmwareEqEnabledAsync(CancellationToken token)
    {
        var result = await _transport.SendAsync(Wire.Encode("hardware-eq", _connection.Wireless), token);
        return result?.Arguments[0] switch { 0 => false, 1 => true, _ => throw new IOException("Cannot read the firmware EQ switch.") };
    }

    private async Task SetFirmwareEqEnabledAsync(bool enabled, CancellationToken token)
    {
        await WriteEqDataAsync("set-hardware-eq", [enabled ? (byte)1 : (byte)0], token);
        if (await ReadFirmwareEqEnabledAsync(token) != enabled) throw new IOException("Firmware EQ switch readback failed.");
    }

    private static bool HasRenderCurve(ThxAudioState state) =>
        state.SelectedPresetId is not null && state.EqualizerBands.Count == BlackSharkEqualizerSettings.BandCount;

    private async Task RestoreRenderAsync(ThxAudioState previous)
    {
        var actual = await _speakerThx!.ReadAsync(ThxAudioEndpoint.Headphones, CancellationToken.None);
        var restoreCurve = HasRenderCurve(previous);
        await SetRenderAsync(actual, previous.SpatialEnabled, previous.EqualizerEnabled,
            restoreCurve ? previous.SelectedPresetId : null,
            restoreCurve ? previous.EqualizerBands.Select(band => band.GainDb).ToArray() : null, CancellationToken.None);
    }

    private async Task<ThxAudioStatus> SetRenderAsync(ThxAudioStatus actual, bool spatial, bool eqEnabled,
        string? preset, double[]? gains, CancellationToken token)
    {
        const ThxAudioEndpoint endpoint = ThxAudioEndpoint.Headphones;
        if (State().SpatialEnabled != spatial)
            actual = await SetSpatialVerifiedAsync(_speakerThx!, spatial, token);
        if (State().EqualizerEnabled != eqEnabled)
        {
            actual = await _speakerThx!.SetEqualizerAsync(endpoint, eqEnabled, token);
            if (State().EqualizerEnabled != eqEnabled) throw new IOException("THX EQ switch readback failed.");
        }
        if (preset is not null && !RenderCurveMatches(State(), preset, gains!))
            actual = await _speakerThx!.SelectPresetAsync(endpoint, preset, gains!, token);
        if (!RenderMatches(State(), spatial, eqEnabled, preset, gains)) throw new IOException("THX playback route readback failed.");
        return actual;

        ThxAudioState State() => actual.IsAvailable && actual.State is { } state ? state :
            throw new IOException(actual.Error ?? "Cannot read the THX playback endpoint.");
    }

    private static bool RenderMatches(ThxAudioState state, bool spatial, bool eqEnabled, string? preset, double[]? gains) =>
        state.SpatialEnabled == spatial && state.EqualizerEnabled == eqEnabled &&
        (preset is null || RenderCurveMatches(state, preset, gains!));

    private static bool RenderCurveMatches(ThxAudioState state, string preset, double[] gains) =>
        state.SelectedPresetId == preset && state.EqualizerBands.Select(band => band.GainDb).SequenceEqual(gains);

    private async Task<BlackSharkEqSlot[]> WriteAndVerifyAsync(
        List<(BlackSharkEqSlot Before, BlackSharkEqSlot After, bool CurveChanged)> edits, bool restoring, CancellationToken token)
    {
        try
        {
            await WriteEqDataAsync("eq-batch", [Wire.BatchBegin], token).ConfigureAwait(false);
            foreach (var edit in edits)
            {
                var slot = restoring ? edit.Before : edit.After;
                if (edit.CurveChanged)
                    await WriteEqDataAsync("set-eq-bands-with-profile", [slot.Position, .. slot.Levels.Select(value =>
                        RazerValkyrieHeadsetProtocol.EncodeEqBandLevel(checked((sbyte)value)))], token).ConfigureAwait(false);
                await WriteEqDataAsync("set-eq-order", slot.Order, token).ConfigureAwait(false);
            }
        }
        finally { await WriteEqDataAsync("eq-batch", [Wire.BatchEnd], CancellationToken.None).ConfigureAwait(false); }

        for (var attempt = 0; ; attempt++)
        {
            var actual = await ReadSlotsAsync(token).ConfigureAwait(false);
            if (edits.All(edit =>
                {
                    var expected = restoring ? edit.Before : edit.After;
                    return actual.Any(slot => slot.Order.SequenceEqual(expected.Order) &&
                        (!edit.CurveChanged || slot.Levels.SequenceEqual(expected.Levels)));
                })) return actual;
            if (attempt == 2) throw new IOException("BlackShark EQ readback did not match the requested slot or curve.");
            await Task.Delay(120, token).ConfigureAwait(false);
        }
    }

    private Task WriteEqDataAsync(string command, byte[] data, CancellationToken token) =>
        _transport.WriteAsync(Wire.Encode(command, _connection.Wireless, data), token);
}
