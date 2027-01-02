using OpenSynapse.Core.Audio;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private readonly EqualizerReadback _eqReadback = new();
    private readonly EqualizerReadback _thxReadback = new();
    private const long JolietReadbackHoldMilliseconds = 6_000;
    private long _jolietReadbackHoldUntil;

    private string EqDraftPreset => SelectedEqPresetIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
    private string ThxDraftPreset => SelectedThxPresetIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void AcceptEqReadback()
    {
        _eqReadback.Accept(EqDraftPreset, EqBands.Select(band => band.Level));
        ConfirmAudioSetting(HeadsetAudioSetting.EqPreset, SelectedEqPresetIndex);
        ConfirmAudioSetting(HeadsetAudioSetting.EqBands, EqBands.Select(band => band.Level).ToArray());
    }

    internal async Task PollEqualizerAsync(Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (!isCurrent() || IsBusy) return;
        var backedOff = IsValkyrieReadBackedOff(_connection);
        if (!backedOff && CanEdit && (_hasEqPreset || _hasEqBands) &&
            _eqReadback.Begin(EqDraftPreset, EqBands.Select(band => band.Level)) is { } revision)
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var state = await ReadEqualizerAsync(timeout.Token);
                if (IsStaleJolietReadback(state)) state = state with { Preset = null, Bands = null };
                if (isCurrent() && !IsBusy && _eqReadback.CanApply(
                    revision, EqDraftPreset, EqBands.Select(band => band.Level)))
                {
                    ApplyEqualizerReadback(state);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception exception) when (IsExpectedException(exception) ||
                exception is OperationCanceledException or TimeoutException or NotSupportedException)
            {
                if (!IsValkyrieReadBackedOff(_connection))
                {
                    _diagnostic?.Invoke($"headset EQ poll failed: {exception.Message}");
                }
            }
        }
        if (isCurrent()) await PollThxAsync(isCurrent, cancellationToken);
    }

    private void HoldJolietReadback()
    {
        if (IsJolie)
        {
            _jolietReadbackHoldUntil = Environment.TickCount64 + JolietReadbackHoldMilliseconds;
        }
    }

    private bool IsStaleJolietReadback(RazerHeadsetEqualizerState state)
    {
        if (!IsJolie || Environment.TickCount64 >= _jolietReadbackHoldUntil) return false;
        var presetMatches = state.Preset is not byte preset ||
            (SelectedEqPresetIndex >= 0 &&
             SelectedEqPresetIndex < ActivePresets.Length &&
             ActivePresets[SelectedEqPresetIndex].Value == preset);
        var bandsMatch = state.Bands is not { Count: 10 } bands ||
            bands.Select(FromFirmwareBand).SequenceEqual(EqBands.Select(band => band.Level));
        if (presetMatches && bandsMatch)
        {
            _jolietReadbackHoldUntil = 0;
            return false;
        }
        return true;
    }

    private async Task<RazerHeadsetEqualizerState> ReadEqualizerAsync(CancellationToken token)
    {
        // Odessa's main.js proves ten-band EQ even when the initial band read failed.
        var bandCount = _hasEqBands ? EqBands.Count
            : IsValkyrie && _connection.ProductId is 0x0565 or 0x056E ? 10 : 0;
        if (IsMxic)
        {
            return await Task.Run(async () =>
            {
                await using var service = OpenMxicService();
                return await service.ReadEqualizerAsync(bandCount, token).ConfigureAwait(false);
            }, token);
        }
        if (IsValkyrie)
        {
            await using var service = OpenValkyrieService();
            return await service.ReadEqualizerAsync(bandCount, token);
        }
        return await OpenService().ReadEqualizerAsync(bandCount, token);
    }

    private void ApplyEqualizerReadback(RazerHeadsetEqualizerState state)
    {
        ApplyEqSlotOptions(state.Slots);
        if (state.Preset is { } preset)
        {
            SelectEqReadback(preset);
            if (IsCarol) _carolPreset = preset;
        }
        if (state.Bands is { Count: 5 or 8 or 10 } bands &&
            (!_hasEqBands || !EqBands.Select(band => ToFirmwareBand(band.Level)).SequenceEqual(bands)))
        {
            ApplyEqBands(bands);
        }
        AcceptEqReadback();
    }

    private void ApplyEqSlotOptions(IReadOnlyList<RazerHeadsetEqSlot>? slots)
    {
        if (slots is null) return;
        var presets = slots.Select(slot => (Value: slot.Position, Key: slot.Custom ? "RazerHeadsetPresetCustom" : slot.Preset switch
        {
            0 => "RazerHeadsetPresetDefault", 1 => "RazerHeadsetPresetGame",
            2 => "RazerHeadsetPresetMusic", 3 => "RazerHeadsetPresetMovie",
            _ => $"0x{slot.Preset:X2}",
        })).ToArray();
        if (ActivePresets.SequenceEqual(presets)) return;
        _activeEqPresets = presets;
        OnPropertyChanged(nameof(EqPresetOptions));
    }

    private void SelectEqReadback(byte preset)
    {
        var index = Array.FindIndex(ActivePresets, item => item.Value == preset);
        if (index < 0)
        {
            // A newer firmware preset must not leave an old label and curve on screen.
            index = ActivePresets.Length;
            _activeEqPresets = [.. ActivePresets, (preset, $"0x{preset:X2}")];
            OnPropertyChanged(nameof(EqPresetOptions));
        }
        SelectedEqPresetIndex = index;
    }
}
