using System.Collections.ObjectModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private readonly ObservableCollection<AnalogSnapTapPairViewModel> _analogSnapTapPairs = [];
    private readonly List<AnalogKeyKeyViewModel> _analogSnapTapKeyChoices = [];
    private bool _analogSnapTapAvailable;
    private byte? _analogSnapTapProfileId;
    private bool _analogSnapTapEnabled;
    private string _analogSnapTapStatusText = AppStrings.Text("SnapTapReading");

    public IReadOnlyList<AnalogSnapTapPairViewModel> AnalogSnapTapPairs => _analogSnapTapPairs;
    public Visibility AnalogSnapTapVisibility => VisibleWhen(_analogKeyLayout is not null);
    public bool CanApplyAnalogSnapTap => CanEditAnalogKey && _analogSnapTapAvailable;
    public int AnalogSnapTapPairLimit => _service.GetAnalogSnapTapPairLimit(Connection);
    public bool CanAddAnalogSnapTapPair => CanApplyAnalogSnapTap && _analogSnapTapPairs.Count < AnalogSnapTapPairLimit;
    public string AnalogSnapTapPairHelp => AppStrings.FormatText("AnalogKeyPairHelp", AnalogSnapTapPairLimit);
    public bool CanReadAnalogSnapTap => CanUse(RazerHidBackendCapability.AnalogKeyRead) && !IsAnalogKeyBusy;
    public bool AnalogSnapTapEnabled
    {
        get => _analogSnapTapEnabled;
        set => SetField(ref _analogSnapTapEnabled, value);
    }

    public string AnalogSnapTapStatusText
    {
        get => _analogSnapTapStatusText;
        private set => SetField(ref _analogSnapTapStatusText, value);
    }

    public void AddAnalogSnapTapPair()
    {
        if (!CanAddAnalogSnapTapPair)
        {
            return;
        }

        _analogSnapTapPairs.Add(new AnalogSnapTapPairViewModel(_analogSnapTapKeyChoices));
        OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
        AnalogSnapTapStatusText = AppStrings.Text("SnapTapNeedTwoKeys");
    }

    public void RemoveAnalogSnapTapPair(AnalogSnapTapPairViewModel pair)
    {
        if (pair is not null)
        {
            _analogSnapTapPairs.Remove(pair);
            OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
            if (_analogSnapTapPairs.Count == 0) AnalogSnapTapEnabled = false;
        }
    }

    public async Task LoadAnalogSnapTapAsync(CancellationToken cancellationToken = default)
    {
        if (!CanReadAnalogSnapTap) return;
        IsAnalogKeyBusy = true;
        try
        {
            await _service.RunExclusiveAsync(Connection, RefreshAnalogSnapTapAsync, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            _analogSnapTapAvailable = false;
            AnalogSnapTapStatusText = LocalizeProtocolError(exception);
        }
        finally { IsAnalogKeyBusy = false; }
    }

    [ProfileSetting("keyboard.snap-tap", DeviceCategory.Keyboard, powerScoped: true)]
    public Task ApplyAnalogSnapTapAsync(CancellationToken cancellationToken = default) =>
        RunZoneWriteAsync(() => CanApplyAnalogSnapTap,
            () => IsAnalogKeyBusy, value => IsAnalogKeyBusy = value,
            async () =>
            {
                var previousConfirmed = _confirmedAnalogSnapTap;
                var previousEnabled = previousConfirmed?.Enabled ?? AnalogSnapTapEnabled;
                var previousProfile = ReadProfile(settings => settings.Keyboard.SnapTapEnabled);
                var previousPairs = previousConfirmed?.Pairs ?? _analogSnapTapPairs
                    .Where(pair => pair.Key1 is not null && pair.Key2 is not null)
                    .Select(pair => new RazerAnalogSnapTapPair(
                        pair.Key1!.KeyId, pair.Key2!.KeyId, pair.Mode))
                    .ToArray();
                var pairs = new List<RazerAnalogSnapTapPair>(_analogSnapTapPairs.Count);
                if (_analogSnapTapPairs.Count > AnalogSnapTapPairLimit)
                {
                    AnalogSnapTapStatusText = AnalogSnapTapPairHelp;
                    return;
                }
                var used = new HashSet<byte>();
                foreach (var pair in _analogSnapTapPairs)
                {
                    if (pair.Key1 is null && pair.Key2 is null)
                    {
                        continue;
                    }

                    if (pair.Key1 is null || pair.Key2 is null)
                    {
                        AnalogSnapTapStatusText = AppStrings.Text("SnapTapNeedTwoKeys");
                        return;
                    }

                    if (pair.Key1.KeyId == pair.Key2.KeyId)
                    {
                        AnalogSnapTapStatusText = AppStrings.Text("SnapTapDuplicateInPair");
                        return;
                    }

                    if (!used.Add(pair.Key1.KeyId) || !used.Add(pair.Key2.KeyId))
                    {
                        AnalogSnapTapStatusText = AppStrings.Text("SnapTapDuplicateAcrossPairs");
                        return;
                    }

                    pairs.Add(new RazerAnalogSnapTapPair(pair.Key1.KeyId, pair.Key2.KeyId, pair.Mode));
                }

                if (AnalogSnapTapEnabled && pairs.Count == 0)
                {
                    AnalogSnapTapStatusText = AppStrings.Text("SnapTapNeedPairBeforeEnable");
                    return;
                }

                var profileId = await ResolveAnalogKeyProfileIdAsync(cancellationToken);
                if (_analogSnapTapProfileId != profileId)
                {
                    await RefreshAnalogSnapTapAsync(cancellationToken);
                    throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
                }
                await _service.RunExclusiveAsync(Connection, async token =>
                {
                    try
                    {
                        var enabled = AnalogSnapTapEnabled;
                        await _service.SetAnalogSnapTapAsync(Connection, profileId, enabled, pairs, token,
                            mirrorActiveSlot: true);
                        var applied = await _service.GetAnalogSnapTapAsync(Connection, profileId, token);
                        if (applied.ProfileId != profileId || applied.Enabled != enabled || !applied.Pairs.SequenceEqual(pairs))
                            throw new InvalidOperationException(AppStrings.Text("RazerHidSmartTrackingReadbackMismatch"));
                        SetAnalogSnapTapState(applied);
                    }
                    catch (Exception failure)
                    {
                        try
                        {
                            await _service.SetAnalogSnapTapAsync(Connection, profileId, previousEnabled, previousPairs,
                                CancellationToken.None, mirrorActiveSlot: true);
                            SetAnalogSnapTapState(new(profileId, previousEnabled, previousPairs));
                        }
                        catch (Exception rollback)
                        {
                            _analogSnapTapAvailable = false;
                            _log?.Invoke($"Snap Tap restore failed: {rollback.Message}");
                        }
                        if (failure is InvalidDataException)
                            throw new InvalidOperationException(LocalizeProtocolError(failure), failure);
                        throw;
                    }
                }, cancellationToken);
                await SaveProfileAsync(
                    settings => settings.Keyboard.SnapTapEnabled = AnalogSnapTapEnabled,
                    settings => settings.Keyboard.SnapTapEnabled = previousProfile,
                    () =>
                    {
                        AnalogSnapTapEnabled = previousEnabled;
                        _analogSnapTapPairs.Clear();
                        foreach (var pair in previousPairs)
                            _analogSnapTapPairs.Add(new AnalogSnapTapPairViewModel(_analogSnapTapKeyChoices,
                                _analogKeyKeys.FirstOrDefault(key => key.KeyId == pair.KeyId1),
                                _analogKeyKeys.FirstOrDefault(key => key.KeyId == pair.KeyId2), pair.Mode));
                        _confirmedAnalogSnapTap = previousConfirmed;
                    },
                    token => _service.SetAnalogSnapTapAsync(
                        Connection, profileId, previousEnabled, previousPairs, token,
                        mirrorActiveSlot: true),
                    cancellationToken);
                AnalogSnapTapStatusText =
                    AppStrings.FormatText("SnapTapAppliedCount", pairs.Count);
            }, cancellationToken);

    private async Task RefreshAnalogSnapTapAsync(CancellationToken cancellationToken)
    {
        if (_analogKeyLayout is null)
        {
            return;
        }

        BuildAnalogSnapTapChoices();
        try
        {
            var profileId = await ResolveAnalogKeyProfileIdAsync(cancellationToken);
            var state = await _service.GetAnalogSnapTapAsync(
                Connection, profileId, cancellationToken);
            if (state.ProfileId != profileId)
                throw new InvalidDataException("Snap Tap returned a different onboard profile.");
            SetAnalogSnapTapState(state);
            AnalogSnapTapStatusText = AppStrings.FormatText("SnapTapPairHint", AnalogSnapTapPairLimit);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _analogSnapTapAvailable = false;
            AnalogSnapTapStatusText = LocalizeProtocolError(exception);
            _log?.Invoke($"Snap Tap read failed: {exception.GetType().Name}: {exception.Message}");
        }

        OnPropertyChanged(nameof(AnalogSnapTapVisibility));
        OnPropertyChanged(nameof(CanApplyAnalogSnapTap));
        OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
        OnPropertyChanged(nameof(AnalogSnapTapPairLimit));
        OnPropertyChanged(nameof(AnalogSnapTapPairHelp));
    }

    private void SetAnalogSnapTapState(RazerAnalogSnapTapState state)
    {
        AnalogSnapTapEnabled = state.Enabled;
        _analogSnapTapPairs.Clear();
        foreach (var pair in state.Pairs)
        {
            var key1 = _analogKeyKeys.FirstOrDefault(key => key.KeyId == pair.KeyId1);
            var key2 = _analogKeyKeys.FirstOrDefault(key => key.KeyId == pair.KeyId2);
            _analogSnapTapPairs.Add(new AnalogSnapTapPairViewModel(_analogSnapTapKeyChoices, key1, key2, pair.Mode));
        }
        _analogSnapTapAvailable = true;
        _analogSnapTapProfileId = state.ProfileId;
        _confirmedAnalogSnapTap = (state.Enabled, state.Pairs.ToArray());
        OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
    }

    private void BuildAnalogSnapTapChoices()
    {
        if (_analogSnapTapKeyChoices.Count > 0)
        {
            return;
        }

        foreach (var key in _analogKeyKeys)
        {
            if (key.KeyId is 127 or 129)
            {
                continue;
            }

            _analogSnapTapKeyChoices.Add(key);
        }
    }
}
