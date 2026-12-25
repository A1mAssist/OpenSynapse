using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private long _analogReadRevision;
    private AnalogTriggerPoll _analogLive = new();

    internal async Task RefreshLiveAnalogKeysAsync(Func<bool> visible, CancellationToken cancellationToken)
    {
        if (_analogKeyProfileId is not { } profile || _analogKeyLayout is null || !CanReadAnalogSnapTap ||
            _wirelessIdle || IsOnboardProfileBusy || _mapping?.IsBusy == true || !visible()) return;

        var revision = ++_analogReadRevision;
        var selection = _analogSelectionRevision;
        var active = ActiveOnboardProfileId;
        var pid = Connection.Definition.ProductId;
        // On pointer keyboards slot 1 is the working copy, not the preset to edit.
        var mirror = profile > 1 && RazerHidDeviceService.UsesOnboardProfilePointer(pid);
        var source = mirror ? (byte)1 : profile;
        bool Current() => _disposed == 0 && !cancellationToken.IsCancellationRequested &&
            revision == _analogReadRevision && _analogKeyProfileId == profile && ActiveOnboardProfileId == active &&
            CanReadAnalogSnapTap && !_wirelessIdle && !IsOnboardProfileBusy && _mapping?.IsBusy != true &&
            (!_activeOnboardProfileKnown || ActiveOnboardProfileId == profile) && visible();
        bool CleanSelection() => selection == _analogSelectionRevision &&
            (_analogSelectionBaseline is null || _analogSelectionBaseline == AnalogSelectionDraft);
        bool CleanGlobal() => (_confirmedAnalogContinuous ?? false) == AnalogKeyContinuousRapidTrigger &&
            _confirmedAnalogDeadZone == _analogKeyBottomDeadZone;

        try
        {
            await _service.RunExclusiveAsync(Connection, async token =>
            {
                if (!Current()) return;
                var continuous = CleanGlobal() ? await _analogLive.ReadAsync("continuous RT",
                    () => _service.GetAnalogKeyContinuousRapidTriggerAsync(Connection, source, token), _log) : default;

                // Keypad per-key reads can switch driver mode and OBM keymap. Never do that on a tick.
                AnalogKeyKeyViewModel[] keys = [];
                RazerAnalogKeyRapidTriggerTable? rapid = null;
                RazerAnalogKeyActuationTable? bands = null;
                if (!IsAnalogKeypad && Current() && CleanSelection())
                {
                    keys = _analogLive.NextBatch(pid, _analogKeyKeys);
                    var ids = keys.Select(key => key.KeyId).ToArray();
                    rapid = await _analogLive.ReadAsync("RT", () => _service.GetAnalogKeyRapidTriggersAsync(
                        Connection, AnalogKeyDataType, source, ids, token), _log);
                    if (Current() && CleanSelection())
                        bands = await _analogLive.ReadAsync("actuation", () => _service.GetAnalogKeyActuationPointsAsync(
                            Connection, AnalogKeyDataType, source, ids, token), _log);
                }
                if (!Current() || continuous.ClassId != source && rapid is null && bands is null) return;
                if (mirror) await _service.ConfirmMirrorSlotAsync(Connection, profile, token);
                if (!Current()) return;

                if (continuous.ClassId == source && CleanGlobal() && continuous.Enabled != _confirmedAnalogContinuous)
                {
                    _confirmedAnalogContinuous = AnalogKeyContinuousRapidTrigger = continuous.Enabled;
                    if (AnalogKeyLayoutStatusText == _lastAnalogAppliedSummary) AnalogKeyLayoutStatusText = string.Empty;
                }
                if (!CleanSelection() || rapid is null && bands is null) return;
                var canApply = CanApplyAnalogKeySelection;
                var loaded = _analogKeyLayoutLoaded;
                PublishAnalogKeyReadback(keys, bands?.Points, rapid?.Entries);
                if (_analogKeyKeys.FirstOrDefault(key => key.IsSelected) is { } first && first.Values != _analogSelectionBaseline)
                    ShowAnalogSelection(first);
                if (canApply != CanApplyAnalogKeySelection) OnPropertyChanged(nameof(CanApplyAnalogKeySelection));
                if (!loaded && _analogKeyLayoutLoaded)
                    AnalogKeyLayoutStatusText = AppStrings.FormatText("AnalogKeyReadCount", _analogKeyKeys.Count);
            }, cancellationToken);
        }
        catch (Exception error) when (KeyboardAnalogViewModel.IsExpected(error))
        {
            _log?.Invoke($"Live RT read failed: {error.Message}");
        }
    }
}
