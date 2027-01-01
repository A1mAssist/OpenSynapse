using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BlackSharkHeadsetViewModel
{
    private BlackSharkEqSlot[] _eqSlots = [];
    private int _eqSlotIndex = -1;
    internal bool HasSpeakerEq => BlackSharkV3ProProtocol.SupportsSpeakerEq(_connection.ProductId);
    public Visibility SpeakerEqVisibility => HasSpeakerEq ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SpeakerEqCurveVisibility => _eqSlotIndex >= 0 ? Visibility.Visible : Visibility.Collapsed;
    public bool CanSelectSpeakerEq => !IsBusy && _eqSlots.Length > 0;
    public bool CanEditSpeakerEq => !IsBusy && _eqSlotIndex >= 0;
    public IReadOnlyList<string> SpeakerEqSlots { get; private set; } = [];
    public IReadOnlyList<RazerHeadsetEqBandViewModel> SpeakerEqBands { get; private set; } = [];
    public int SpeakerEqSlotIndex
    {
        get => _eqSlotIndex;
        set
        {
            if (value < 0 || value >= _eqSlots.Length || value == _eqSlotIndex) return;
            _eqSlotIndex = value;
            ShowSelectedCurve();
        }
    }

    private void ShowSelectedCurve()
    {
        SpeakerEqBands = _eqSlotIndex < 0 ? [] : _eqSlots[_eqSlotIndex].Levels.Select((db, band) =>
            new RazerHeadsetEqBandViewModel(RazerHeadsetAudioProtocol.TenBandFrequencies[band],
                -BlackSharkEqualizerSettings.MaxGain, BlackSharkEqualizerSettings.MaxGain, 1, true) { Level = db }).ToArray();
        OnPropertyChanged(nameof(SpeakerEqSlotIndex));
        OnPropertyChanged(nameof(SpeakerEqBands));
        OnPropertyChanged(nameof(SpeakerEqCurveVisibility));
        OnPropertyChanged(nameof(CanEditSpeakerEq));
    }

    private void ShowEqSlots(BlackSharkEqSlot[] slots)
    {
        _eqSlots = slots;
        SpeakerEqSlots = slots.Select(EqSlotLabel).ToArray();
        OnPropertyChanged(nameof(SpeakerEqSlots));
        _eqSlotIndex = slots.Count(slot => slot.Active) == 1 ? Array.FindIndex(slots, slot => slot.Active) : -1;
        ShowSelectedCurve();
        OnPropertyChanged(nameof(CanSelectSpeakerEq));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
    }

    private static string EqSlotLabel(BlackSharkEqSlot slot)
    {
        var label = (slot.Position + 1).ToString();
        var preset = slot.Custom ? "RazerHeadsetPresetCustom" : slot.CloudPresetId switch
        {
            0 => "RazerHeadsetPresetDefault", 1 => "RazerHeadsetPresetGame",
            2 => "RazerHeadsetPresetMusic", 3 => "RazerHeadsetPresetMovie", _ => null,
        };
        if (preset is not null) label += " · " + AppStrings.Text(preset);
        return slot.Active ? AppStrings.FormatText("BlackSharkEqActiveSlot", label) : label;
    }

    private async Task ReadPlaybackIntoUiAsync(BlackSharkHeadsetService service, bool readSlots, CancellationToken token)
    {
        if (HasSpeakerEq && readSlots)
        {
            try { ShowEqSlots(await service.ReadSpeakerEqAsync(token)); }
            catch (Exception error) when (IsExpectedException(error))
            {
                ShowEqSlots([]);
                AddReadError(AppStrings.Text("BlackSharkEqReadFailed"));
                _diagnostic?.Invoke($"BlackShark speaker EQ: {error.Message}");
            }
        }
        try { ShowThxPlayback(await service.ReadThxAsync(token)); }
        catch (Exception error) when (IsExpectedException(error))
        {
            ShowThxPlayback(null);
            AddReadError(error.Message);
        }
    }

    [ProfileSetting("headset.speaker-eq", DeviceCategory.Headset, powerScoped: true)]
    public async Task ApplySpeakerEqAsync(CancellationToken token = default)
    {
        if (!CanEditSpeakerEq) return;
        var slot = _eqSlots[_eqSlotIndex];
        var levels = SpeakerEqBands.Select(band => checked((int)Math.Round(band.Level))).ToArray();
        var change = new BlackSharkEqualizerSettings { ActiveSlot = slot.Position };
        if (!levels.SequenceEqual(slot.Levels)) change.Curves[slot.Position] = new(levels, Custom: true);
        await ApplySpeakerChangeAsync(change, null, (headset, output) =>
        {
            var saved = output.Slots.Single(item => item.Active);
            var eq = headset.BlackSharkEq ??= new();
            eq.ActiveSlot = saved.Position;
            eq.Curves[saved.Position] = new(saved.Levels.ToArray(), saved.Custom);
            if (saved.CloudPresetId > 3 && output.Thx?.State is { } thx) headset.ThxEnabled = thx.SpatialEnabled;
        }, token);
    }

    private async Task ApplySpeakerChangeAsync(BlackSharkEqualizerSettings change, bool? spatial,
        Action<HeadsetProfileSettings, BlackSharkSpeakerOutput> save, CancellationToken token)
    {
        var document = _getProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        await RunWriteAsync(async (service, ct) =>
        {
            BlackSharkSpeakerOutput verified;
            try
            {
                verified = await service.ApplySpeakerEqAsync(change, ct, async (actual, saveToken) =>
                {
                    if (spatial.HasValue && actual.Thx?.State?.SpatialEnabled != spatial) return;
                    if (!ReferenceEquals(document, _getProfile?.Invoke()) || document?.ActiveProfileName != profileName ||
                        !await PersistHeadsetAsync(headset => save(headset, actual), saveToken))
                        throw new InvalidOperationException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                }, spatial);
            }
            catch
            {
                await ReadPlaybackIntoUiAsync(service, true, CancellationToken.None);
                throw;
            }
            ShowEqSlots(verified.Slots);
            ShowThxPlayback(verified.Thx);
            if (spatial.HasValue && verified.Thx?.State?.SpatialEnabled != spatial)
                throw new InvalidOperationException(BlackSharkHeadsetService.CloudPresetStereoOnly);
        }, token);
    }
}
