using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerAwBleHeadsetViewModel
{
    private readonly List<string> _controlReadErrors = [];
    private bool _hasVolume, _hasSidetone, _hasGameMode, _hasEqPreset, _hasAutoPowerOff, _hasDnd;
    private bool _hasChromaBrightness, _hasChromaEffect, _hasBass, _hasHaptics;
    private bool _hasMicEq, _hasMicCustomEq, _hasCustomEq;

    public bool CanEditVolume => CanEdit && _hasVolume;
    public bool CanEditSidetone => CanEdit && _hasSidetone;
    public bool CanEditGameMode => CanEdit && _hasGameMode;
    public bool CanEditAutoPowerOff => CanEdit && _hasAutoPowerOff;
    public bool CanEditDnd => CanEdit && _hasDnd;
    public bool CanEditChromaBrightness => CanEdit && _hasChromaBrightness;
    public bool CanEditBass => CanEdit && _hasBass;
    public bool CanEditHaptics => CanEdit && _hasHaptics;
    public bool CanApplyMicEq => CanEdit && _hasMicEq && SelectedMicEqPresetIndex >= 0;
    public bool CanApplyMicCustomEq => CanApplyMicEq && _hasMicCustomEq &&
        MicCustomEqBands.Count == RazerAwBleProtocol.CustomEqBandCount;

    private async Task LoadControlsAsync(CancellationToken cancellationToken)
    {
        if (_service is null)
        {
            return;
        }

        var any = false;
        ClearControlReadback();
        _controlReadErrors.Clear();

        var volume = await TryReadAsync(() => _service.ReadVolumeAsync(cancellationToken))
            ;
        VolumeVisibility = ReadVisibility(_hasVolume = volume is not null, VolumeVisibility, false, "AwBleHeadsetVolumeLabel", ref any);
        if (volume is { } volumeValue)
        {
            Volume = volumeValue;
        }

        var sidetone = await TryReadAsync(() => _service.ReadSidetoneAsync(cancellationToken))
            ;
        SidetoneVisibility = ReadVisibility(_hasSidetone = sidetone is not null, SidetoneVisibility, false, "AwBleHeadsetSidetoneLabel", ref any);
        if (sidetone is { } sidetoneValue)
        {
            Sidetone = sidetoneValue;
        }

        var gameMode = await TryReadAsync(() => _service.ReadGameModeAsync(cancellationToken))
            ;
        GameModeVisibility = ReadVisibility(_hasGameMode = gameMode is not null, GameModeVisibility, true, "AwBleHeadsetGameModeLabel", ref any);
        if (gameMode is { } gameModeValue)
        {
            GameMode = gameModeValue;
        }

        var eqPreset = await TryReadAsync(() => _service.ReadEqPresetAsync(cancellationToken))
            ;
        var eqIndex = eqPreset is { } preset ? IndexOfPreset(preset) : -1;
        EqPresetVisibility = ReadVisibility(_hasEqPreset = eqIndex >= 0, EqPresetVisibility, true, "AwBleHeadsetEqPresetLabel/Header", ref any);
        if (eqIndex >= 0)
        {
            SelectedEqPresetIndex = eqIndex;
        }

        if (eqPreset is { } currentEqPreset)
        {
            CustomEqEnabled = RazerAwBleProtocol.IsCustomEqPreset(currentEqPreset);
        }

        var autoPowerOff = await TryReadAsync(
            () => _service.ReadAutoPowerOffMinutesAsync(cancellationToken));
        var autoPowerOffIndex = autoPowerOff is { } minutes
            ? Array.IndexOf(RazerAwBleProtocol.AutoPowerOffMinuteOptions, minutes)
            : -1;
        AutoPowerOffVisibility = ReadVisibility(_hasAutoPowerOff = autoPowerOffIndex >= 0, AutoPowerOffVisibility, true, "AwBleHeadsetAutoPowerOffLabel/Header", ref any);
        if (autoPowerOffIndex >= 0)
        {
            SelectedAutoPowerOffIndex = autoPowerOffIndex;
        }

        var dnd = await TryReadAsync(() => _service.ReadDndAsync(cancellationToken));
        DndVisibility = ReadVisibility(_hasDnd = dnd.HasValue, DndVisibility, true,
            "ApBleHeadsetDnd", ref any);
        if (dnd is { } dndValue)
        {
            Dnd = dndValue;
        }

        var chromaBrightness = await TryReadAsync(
            () => _service.ReadChromaBrightnessAsync(cancellationToken));
        ChromaBrightnessVisibility = ReadVisibility(_hasChromaBrightness = chromaBrightness is not null, ChromaBrightnessVisibility, true, "AwBleHeadsetChromaBrightnessLabel", ref any);
        if (chromaBrightness is { } chromaValue)
        {
            ChromaBrightness = chromaValue;
        }

        var chromaEffect = await TryReadAsync(
            () => _service.ReadChromaEffectAsync(cancellationToken));
        _hasChromaEffect = chromaEffect is not null;
        if (chromaEffect is { } chromaState)
        {
            ApplyChromaState(chromaState);
            any |= ChromaEffectVisibility == Visibility.Visible;
        }
        else
        {
            ChromaEffectVisibility = ReadVisibility(false, ChromaEffectVisibility, true, "AwBleHeadsetChromaEffectLabel/Header", ref any);
        }

        var bass = await TryReadAsync(() => _service.ReadBassAsync(cancellationToken))
            ;
        BassVisibility = ReadVisibility(_hasBass = bass is not null, BassVisibility, false, "AwBleHeadsetBassLabel", ref any);
        if (bass is { } bassValue)
        {
            BassLevel = bassValue;
        }

        var haptics = await TryReadAsync(() => _service.ReadHapticsAsync(cancellationToken))
            ;
        HapticsVisibility = ReadVisibility(_hasHaptics = haptics is not null, HapticsVisibility, false, "AwBleHeadsetHapticsLabel", ref any);
        if (haptics is { } hapticsValue)
        {
            HapticsLevel = hapticsValue;
        }

        var micEq = await TryReadAsync(
            () => _service.ReadMicEqPresetAsync(cancellationToken));
        var micIndex = micEq is { } micPreset ? IndexOfMicPreset(micPreset) : -1;
        MicEqVisibility = ReadVisibility(_hasMicEq = micIndex >= 0, MicEqVisibility, false, "AwBleHeadsetMicEqLabel/Header", ref any);
        if (micIndex >= 0)
        {
            SelectedMicEqPresetIndex = micIndex;
        }

        if (micEq is { } currentMicPreset)
        {
            MicCustomEqEnabled = currentMicPreset == RazerAwBleProtocol.CustomEqPreset;
        }

        var micCustomEq = await TryReadReferenceAsync(
            () => _service.ReadMicCustomEqBandsAsync(cancellationToken));
        MicCustomEqVisibility = ReadVisibility(_hasMicCustomEq = micCustomEq is { Count: 10 }, MicCustomEqVisibility, false, "AwBleHeadsetMicEqLabel/Header", ref any);
        if (micCustomEq is { Count: 10 } micCustomLevels)
        {
            ApplyMicCustomEqBands(micCustomLevels);
        }

        var customEq = await TryReadReferenceAsync(
            () => _service.ReadCustomEqBandsAsync(cancellationToken));
        CustomEqVisibility = ReadVisibility(_hasCustomEq = customEq is { Count: 10 }, CustomEqVisibility, true, "AwBleHeadsetEqPresetLabel/Header", ref any);
        if (customEq is { Count: 10 } customLevels)
        {
            ApplyCustomEqBands(customLevels);
        }

        ControlsVisibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (_controlReadErrors.Count > 0)
            SetError(string.Join("\n", new[] { ErrorText, AppStrings.FormatText(
                "RazerHeadsetReadFailedDetail", string.Join(", ", _controlReadErrors.Distinct())) }
                .Where(text => !string.IsNullOrEmpty(text))));
        AcceptEqReadback();
        NotifyBusy();
    }

    private void HideControls()
    {
        ClearControlReadback();
        ControlsVisibility = Visibility.Collapsed;
        VolumeVisibility = Visibility.Collapsed;
        SidetoneVisibility = Visibility.Collapsed;
        GameModeVisibility = Visibility.Collapsed;
        EqPresetVisibility = Visibility.Collapsed;
        AutoPowerOffVisibility = Visibility.Collapsed;
        DndVisibility = Visibility.Collapsed;
        ChromaBrightnessVisibility = Visibility.Collapsed;
        ChromaEffectVisibility = Visibility.Collapsed;
        ChromaPrimaryColorVisibility = Visibility.Collapsed;
        ChromaSecondaryColorVisibility = Visibility.Collapsed;
        BassVisibility = Visibility.Collapsed;
        HapticsVisibility = Visibility.Collapsed;
        MicEqVisibility = Visibility.Collapsed;
        MicCustomEqVisibility = Visibility.Collapsed;
        CustomEqVisibility = Visibility.Collapsed;
        FirmwareVisibility = Visibility.Collapsed;
        SerialVisibility = Visibility.Collapsed;
        ConnectionVisibility = Visibility.Collapsed;
        ChargingVisibility = Visibility.Collapsed;
        ShowKnownControls();
    }

    private void ClearControlReadback()
    {
        _hasVolume = _hasSidetone = _hasGameMode = _hasEqPreset = _hasAutoPowerOff = _hasDnd = false;
        _hasChromaBrightness = _hasChromaEffect = _hasBass = _hasHaptics = false;
        _hasMicEq = _hasMicCustomEq = _hasCustomEq = false;
    }

    private void ShowKnownControls()
    {
        ControlsVisibility = Visibility.Visible;
        GameModeVisibility = Visibility.Visible;
        EqPresetVisibility = Visibility.Visible;
        CustomEqVisibility = Visibility.Visible;
        AutoPowerOffVisibility = Visibility.Visible;
        DndVisibility = Visibility.Visible;
        ChromaBrightnessVisibility = Visibility.Visible;
        ChromaEffectVisibility = Visibility.Visible;
    }

    private static int IndexOfPreset(byte preset)
    {
        for (var index = 0; index < EqPresets.Length; index++)
        {
            if (EqPresets[index].Value == preset)
            {
                return index;
            }
        }

        return -1;
    }

    private static int IndexOfMicPreset(byte preset)
    {
        for (var index = 0; index < MicEqPresets.Length; index++)
        {
            if (MicEqPresets[index].Value == preset)
            {
                return index;
            }
        }

        return -1;
    }

    private void ApplyCustomEqBands(IReadOnlyList<sbyte> levels)
    {
        if (levels.Count != RazerAwBleProtocol.CustomEqBandCount)
        {
            return;
        }

        // A successful band read proves the custom-EQ card exists, even when the
        // first load lost that read to a transient timeout.
        _hasCustomEq = true;
        CustomEqVisibility = Visibility.Visible;
        OnPropertyChanged(nameof(CanApplyCustomEq));

        if (CustomEqBands.Count != levels.Count)
        {
            CustomEqBands.Clear();
            for (var index = 0; index < levels.Count; index++)
            {
                CustomEqBands.Add(new RazerAwBleEqBandViewModel(
                    CustomEqFrequencies[index], levels[index]));
            }

            OnPropertyChanged(nameof(CanApplyCustomEq));
            return;
        }

        for (var index = 0; index < levels.Count; index++)
        {
            CustomEqBands[index].Level = levels[index];
        }
    }

    private void ApplyMicCustomEqBands(IReadOnlyList<sbyte> levels)
    {
        if (levels.Count != RazerAwBleProtocol.CustomEqBandCount)
        {
            return;
        }

        if (MicCustomEqBands.Count != levels.Count)
        {
            MicCustomEqBands.Clear();
            for (var index = 0; index < levels.Count; index++)
            {
                MicCustomEqBands.Add(new RazerAwBleEqBandViewModel(
                    MicCustomEqFrequencies[index], levels[index]));
            }

            return;
        }

        for (var index = 0; index < levels.Count; index++)
        {
            MicCustomEqBands[index].Level = levels[index];
        }
    }

    private Visibility SetVisibility(bool visible, ref bool any)
    {
        if (!visible)
        {
            return Visibility.Collapsed;
        }

        any = true;
        ControlsVisibility = Visibility.Visible;
        return Visibility.Visible;
    }

    private Visibility ReadVisibility(bool success, Visibility previous, bool known, string label, ref bool any)
    {
        var visible = known || previous == Visibility.Visible;
        if (!success && visible) _controlReadErrors.Add(AppStrings.Text(label.Contains('/') ? label : label + "/Text"));
        return SetVisibility(success || visible, ref any);
    }

    private static async Task<T?> TryReadAsync<T>(Func<Task<T>> read) where T : struct
    {
        try
        {
            return await read();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return null;
        }
    }

    private static async Task<T?> TryReadReferenceAsync<T>(Func<Task<T>> read) where T : class
    {
        try
        {
            return await read();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return null;
        }
    }
}
