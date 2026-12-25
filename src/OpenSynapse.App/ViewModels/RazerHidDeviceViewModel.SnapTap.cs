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
    private bool IsSnapTapOnly => AnalogKeyboardLayouts.IsSnapTapOnly(Connection.Definition.ProductId);
    public Visibility AnalogSnapTapVisibility => VisibleWhen(_analogKeyLayout is not null || IsSnapTapOnly);
    public bool CanApplyAnalogSnapTap => _analogSnapTapAvailable && !IsAnalogKeyBusy && CanWrite &&
        (IsSnapTapOnly || Has(RazerHidBackendCapability.AnalogKeyWrite));
    internal int AnalogSnapTapPairLimit => _service.GetAnalogSnapTapPairLimit(Connection);
    public bool CanAddAnalogSnapTapPair => CanApplyAnalogSnapTap && _analogSnapTapPairs.Count < AnalogSnapTapPairLimit;
    public string AnalogSnapTapPairHelp => AppStrings.FormatText("AnalogKeyPairHelp", AnalogSnapTapPairLimit);
    public bool CanReadAnalogSnapTap => !IsAnalogKeyBusy && CanWrite &&
        (IsSnapTapOnly || Has(RazerHidBackendCapability.AnalogKeyRead));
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

        _analogSnapTapPairs.Add(CreateSnapTapPair(default));
        OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
        AnalogSnapTapStatusText = AppStrings.Text("SnapTapNeedTwoKeys");
    }

    public void RemoveAnalogSnapTapPair(AnalogSnapTapPairViewModel pair)
    {
        if (CanApplyAnalogSnapTap && _analogSnapTapPairs.Remove(pair))
        {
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
                if (_confirmedAnalogSnapTap is not { } previous) return;
                var (previousEnabled, previousPairs) = previous;
                var previousProfile = ReadProfile(settings => settings.Keyboard.SnapTapEnabled);
                if (AnalogSnapTapPairViewModel.ReadPairs(_analogSnapTapPairs, AnalogSnapTapPairLimit,
                    AnalogSnapTapEnabled, out var pairs) is { } error)
                {
                    AnalogSnapTapStatusText = error;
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
                    () => SetAnalogSnapTapState(new(profileId, previousEnabled, previousPairs)),
                    token => _service.SetAnalogSnapTapAsync(
                        Connection, profileId, previousEnabled, previousPairs, token,
                        mirrorActiveSlot: true),
                    cancellationToken);
                AnalogSnapTapStatusText =
                    AppStrings.FormatText("SnapTapAppliedCount", pairs.Length);
            }, cancellationToken);

    private async Task RefreshAnalogSnapTapAsync(CancellationToken cancellationToken)
    {
        if (_analogKeyLayout is null && !IsSnapTapOnly) return;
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
        var pairs = state.Pairs.Select(CreateSnapTapPair).ToArray();
        if (pairs.Any(pair => pair.Key1 is null || pair.Key2 is null))
            throw new InvalidDataException("Unknown Snap Tap key.");
        AnalogSnapTapEnabled = state.Enabled;
        _analogSnapTapPairs.Clear();
        foreach (var pair in pairs) _analogSnapTapPairs.Add(pair);
        _analogSnapTapAvailable = true;
        _analogSnapTapProfileId = state.ProfileId;
        _confirmedAnalogSnapTap = (state.Enabled, state.Pairs.ToArray());
        OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
    }

    private AnalogSnapTapPairViewModel CreateSnapTapPair(RazerAnalogSnapTapPair pair) =>
        new(_analogSnapTapKeyChoices,
            _analogSnapTapKeyChoices.FirstOrDefault(key => key.KeyId == pair.KeyId1),
            _analogSnapTapKeyChoices.FirstOrDefault(key => key.KeyId == pair.KeyId2), pair.Mode)
        { SupportsCompareLevel = !IsSnapTapOnly, SupportsModeSelection = AnalogSnapTapPairLimit > 1 };

    private void BuildAnalogSnapTapChoices()
    {
        if (_analogSnapTapKeyChoices.Count > 0)
        {
            return;
        }

        var layout = _analogKeyLayout;
        if (layout is null && !AnalogKeyboardLayouts.TryGetSnapTap(Connection.Definition.ProductId, out layout)) return;
        foreach (var key in layout.SnapTapKeys.Where(key => layout.CanSnapTap(key.KeyId)))
            _analogSnapTapKeyChoices.Add(new(key.KeyId, layout.ProductId == 0x02EB ? key.Label :
                AnalogKeyKeyViewModel.KeyLabel(key), 44));
    }
}
