using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private readonly Func<ProfileDocument>? _getAutoApplyProfileDocument;
    private bool? _confirmedGameMode;
    private RazerHidKeyswitchOptimization? _confirmedKeyswitch;
    private (byte Brightness, int Language)? _confirmedOled;
    private (RazerKnobStage[] Stages, byte? Selected)? _confirmedKnob;
    private bool? _confirmedAnalogContinuous;
    private byte? _confirmedAnalogDeadZone;
    private (double Actuation, bool RapidTrigger, double DownSensitivity, double UpSensitivity)?
        _analogSelectionBaseline;
    private byte[] _analogSelectionIds = [];
    private long _analogSelectionRevision;
    private (bool Enabled, RazerAnalogSnapTapPair[] Pairs)? _confirmedAnalogSnapTap;

    internal object KeyboardAutoApplyContext => (this, Connection, _getActiveProfile?.Invoke(),
        _getAutoApplyProfileDocument?.Invoke(), _getAutoApplyProfileDocument?.Invoke().ActiveProfileName,
        ActiveOnboardProfileId, _powerStateProvider?.Invoke());

    internal object AnalogKeyAutoApplyContext => (KeyboardAutoApplyContext, _analogKeymap, _analogSelectionRevision);

    internal Func<Task<string?>>? PrepareGameModeAutoApply(CancellationToken token) =>
        PrepareMouseApply(GameModeEnabled, _confirmedGameMode, true, () => CanEditGameMode,
            value => GameModeEnabled = value, ApplyGameModeAsync, token);

    internal Func<Task<string?>>? PrepareModTapAutoApply(CancellationToken token) =>
        PrepareMouseApply(ModTapEnabled, _modTapKnown ? _confirmedModTapEnabled : null, true,
            () => CanEditModTap, value => ModTapEnabled = value, ApplyModTapAsync, token);

    internal Func<Task<string?>>? PrepareKeyswitchAutoApply(CancellationToken token) =>
        PrepareMouseApply(KeyswitchOptimization, _confirmedKeyswitch, Enum.IsDefined(KeyswitchOptimization),
            () => CanWriteKeyswitch && !IsKeyswitchLoading,
            value => KeyswitchOptimization = value, ApplyKeyswitchAsync, token);

    internal Func<Task<string?>>? PrepareProfileDebounceAutoApply(CancellationToken token) =>
        PrepareMouseApply((ProfileDebounceMake, ProfileDebounceMakeMask, ProfileDebounceBreak, ProfileDebounceBreakMask),
            _basicState?.ProfileDebounce is { } value
                ? ((int)value.MakeDebounceTimeMs, (int)value.MakeMaskTimeMs,
                    (int)value.BreakDebounceTimeMs, (int)value.BreakMaskTimeMs) : null,
            CanEditProfileDebounce, () => CanWriteProfileDebounce,
            value => (ProfileDebounceMake, ProfileDebounceMakeMask, ProfileDebounceBreak, ProfileDebounceBreakMask) = value,
            ApplyProfileDebounceAsync, token);

    internal Func<Task<string?>>? PrepareOledAutoApply(CancellationToken token) =>
        PrepareMouseApply((OledBrightness, SelectedOledLanguageIndex), _confirmedOled,
            OledBrightness <= 100 && SelectedOledLanguageIndex >= 0 && SelectedOledLanguageIndex < OledLanguageValues.Length,
            () => CanEditOled, value => (OledBrightness, SelectedOledLanguageIndex) = value, ApplyOledAsync, token);

    internal Func<Task<string?>>? PrepareKnobAutoApply(CancellationToken token)
    {
        if (_confirmedKnob is not { } confirmed || KnobModeTable is not { } table || !CanApplyKnob) return null;
        var stages = KnobStages.Select(row => row.ToStage()).ToArray();
        var selected = SelectedKnobStage?.Stage;
        if (selected == confirmed.Selected && stages.SequenceEqual(confirmed.Stages)) return null;
        return CaptureMouseApply(() => CanApplyKnob, () =>
        {
            KnobStages.Clear();
            foreach (var stage in stages) KnobStages.Add(new RazerHidKnobStageRowViewModel(stage, table));
            SelectedKnobStage = KnobStages.FirstOrDefault(row => row.Stage == selected);
        }, ApplyKnobAsync, token);
    }

    private void ConfirmKnob() =>
        _confirmedKnob = (KnobStages.Select(row => row.ToStage()).ToArray(), SelectedKnobStage?.Stage);

    internal Func<Task<string?>>? PrepareAnalogKeyAutoApply(CancellationToken token)
    {
        var continuous = AnalogKeyContinuousRapidTrigger;
        var deadZone = _analogKeyBottomDeadZone;
        if (_confirmedAnalogContinuous is null ||
            (continuous == _confirmedAnalogContinuous && deadZone == _confirmedAnalogDeadZone)) return null;
        return CaptureMouseApply(() => CanEditAnalogKey, () =>
        {
            AnalogKeyContinuousRapidTrigger = continuous;
            _analogKeyBottomDeadZone = deadZone;
            SetAnalogDeadZone(deadZone);
        }, ApplyAnalogKeyAsync, token);
    }

    private (double Actuation, bool RapidTrigger, double DownSensitivity, double UpSensitivity) AnalogSelectionDraft =>
        (AnalogKeyActuationPointMillimeters, AnalogKeyRapidTriggerEnabled,
            AnalogKeyRapidTriggerDownSensitivityMillimeters, AnalogKeyRapidTriggerUpSensitivityMillimeters);

    internal bool CanAutoApplyAnalogKey(byte id) =>
        Has(RazerHidBackendCapability.AnalogKeyWrite) && _analogKeyKeys.Any(key => key.KeyId == id && key.HasTriggerReadback);

    internal Func<Task<string?>>? PrepareAnalogKeySelectionAutoApply(CancellationToken token)
    {
        var draft = AnalogSelectionDraft;
        var keys = _analogKeyKeys.Where(key => key.IsSelected).ToArray();
        if (_analogSelectionBaseline is not { } baseline || draft == baseline || keys.Length == 0 ||
            !CanApplyAnalogKeySelection ||
            !double.IsFinite(draft.Actuation) || draft.Actuation is < 0.1 or > 4 ||
            !double.IsFinite(draft.DownSensitivity) || draft.DownSensitivity is < 0.1 or > 4 ||
            !double.IsFinite(draft.UpSensitivity) || draft.UpSensitivity is < 0.1 or > 4) return null;
        var revision = _analogSelectionRevision;
        return CaptureMouseApply(() => CanApplyAnalogKeySelection && revision == _analogSelectionRevision,
            () => (AnalogKeyActuationPointMillimeters, AnalogKeyRapidTriggerEnabled,
                AnalogKeyRapidTriggerDownSensitivityMillimeters, AnalogKeyRapidTriggerUpSensitivityMillimeters) = draft,
            async cancellationToken =>
            {
                await ApplyAnalogKeyToKeysAsync(keys, cancellationToken);
                if (_operationSucceeded && revision == _analogSelectionRevision) _analogSelectionBaseline = draft;
            }, token);
    }

    internal Func<Task<string?>>? PrepareAnalogKeyAllApply(CancellationToken token)
    {
        var draft = AnalogSelectionDraft;
        if (!CanEditAnalogKey || _analogKeyKeys.Count == 0 || _analogKeyKeys.Any(key => !key.HasTriggerReadback) ||
            !double.IsFinite(draft.Actuation) || draft.Actuation is < 0.1 or > 4 ||
            !double.IsFinite(draft.DownSensitivity) || draft.DownSensitivity is < 0.1 or > 4 ||
            !double.IsFinite(draft.UpSensitivity) || draft.UpSensitivity is < 0.1 or > 4) return null;
        var keys = _analogKeyKeys.ToArray();
        var revision = _analogSelectionRevision;
        return CaptureMouseApply(() => CanEditAnalogKey && revision == _analogSelectionRevision,
            () => (AnalogKeyActuationPointMillimeters, AnalogKeyRapidTriggerEnabled,
                AnalogKeyRapidTriggerDownSensitivityMillimeters, AnalogKeyRapidTriggerUpSensitivityMillimeters) = draft,
            cancellationToken => ApplyAnalogKeyToKeysAsync(keys, cancellationToken, all: true), token);
    }

    internal Func<Task<string?>>? PrepareAnalogSnapTapAutoApply(CancellationToken token)
    {
        if (_confirmedAnalogSnapTap is not { } confirmed || !CanApplyAnalogSnapTap) return null;
        var enabled = AnalogSnapTapEnabled;
        if (AnalogSnapTapPairViewModel.ReadPairs(_analogSnapTapPairs, AnalogSnapTapPairLimit, enabled, out var draft) is { } error)
        {
            AnalogSnapTapStatusText = error;
            return null;
        }
        if (enabled == confirmed.Enabled && draft.SequenceEqual(confirmed.Pairs)) return null;
        return CaptureMouseApply(() => CanApplyAnalogSnapTap, () =>
        {
            AnalogSnapTapEnabled = enabled;
            _analogSnapTapPairs.Clear();
            foreach (var pair in draft) _analogSnapTapPairs.Add(CreateSnapTapPair(pair));
        }, ApplyAnalogSnapTapAsync, token);
    }
}
