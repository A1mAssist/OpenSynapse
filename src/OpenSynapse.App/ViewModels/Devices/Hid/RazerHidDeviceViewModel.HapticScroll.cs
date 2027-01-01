using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// One of the six Hapticore types (129–134); active stage is a position in the enabled list.
/// </summary>
public sealed class RazerHidHapticScrollStageRowViewModel(byte id, string name, bool isActive)
    : INotifyPropertyChanged
{
    private bool _isActive = isActive;

    public event PropertyChangedEventHandler? PropertyChanged;

    public byte Id { get; } = id;
    public string Name { get; } = name;

    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value) return;
            _isActive = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }
}

public sealed partial class RazerHidDeviceViewModel
{
    private bool _isHapticScrollBusy;
    private byte _selectedHapticScrollStageType = RazerHidHapticScrollStageIds.Standard;
    private HapticScrollProfile? _confirmedHapticScroll;
    private byte? _confirmedHapticScrollProfileId;
    private bool _hapticCurveEdited;
    private bool _hapticCurvesLinked;
    private bool _loadingHapticCurve;

    public HapticScrollDirectionViewModel? HapticCurveUp { get; private set; }
    public HapticScrollDirectionViewModel? HapticCurveDown { get; private set; }
    public bool HapticCurvesLinked
    {
        get => _hapticCurvesLinked;
        set
        {
            if (_hapticCurvesLinked == value) return;
            SetField(ref _hapticCurvesLinked, value);
            if (!_loadingHapticCurve) _hapticCurveEdited = true;
            OnPropertyChanged(nameof(HapticCurveDownVisibility));
        }
    }
    public Visibility HapticCurveDownVisibility => VisibleWhen(!HapticCurvesLinked);
    public Visibility HapticCurveEditorVisibility => VisibleWhen(HapticCurveUp is not null);
    public bool CanCreateHapticCurve => CanApplyHapticScroll && _confirmedHapticScroll?.Custom is not null;
    public bool CanRestoreHapticCurve => CanApplyHapticScroll && ReadProfile(s => s.Viper.HapticScroll) is not null;

    public Visibility HapticScrollVisibility => VisibleWhen(RazerHidDeviceService.SupportsHapticCurve(Connection.Definition.ProductId) && HasAny(
        RazerHidBackendCapability.HapticScrollRead, RazerHidBackendCapability.HapticScrollWrite));
    public Visibility HapticScrollWriteVisibility =>
        VisibleWhen(Has(RazerHidBackendCapability.HapticScrollWrite));

    public ObservableCollection<RazerHidHapticScrollStageRowViewModel> HapticScrollStages { get; } =
        new(StageDefinitions());

    public IReadOnlyList<string> HapticScrollStageNames => HapticScrollStages.Where(stage => stage.IsActive).Select(stage => stage.Name).ToArray();

    public int SelectedHapticScrollStageIndex
    {
        get => HapticScrollStages.Where(stage => stage.IsActive).ToList().FindIndex(stage => stage.Id == _selectedHapticScrollStageType);
        set
        {
            var active = HapticScrollStages.Where(stage => stage.IsActive).ToArray();
            if (value < 0 || value >= active.Length) return;
            SetField(ref _selectedHapticScrollStageType, active[value].Id, nameof(SelectedHapticScrollStageIndex));
        }
    }

    public bool IsHapticScrollBusy
    {
        get => _isHapticScrollBusy;
        private set
        {
            SetBusy(ref _isHapticScrollBusy, value, nameof(CanEditHapticScroll), nameof(CanApplyHapticScroll));
            OnPropertyChanged(nameof(CanCreateHapticCurve));
            OnPropertyChanged(nameof(CanRestoreHapticCurve));
        }
    }

    public bool CanEditHapticScroll => CanApplyHapticScroll && _confirmedHapticScroll is not null;
    public bool CanApplyHapticScroll =>
        CanUse(RazerHidBackendCapability.HapticScrollWrite) && !IsHapticScrollBusy;

    public async Task LoadHapticScrollAsync(CancellationToken cancellationToken = default)
    {
        if (!CanUse(RazerHidBackendCapability.HapticScrollRead) || IsHapticScrollBusy)
        {
            return;
        }

        IsHapticScrollBusy = true;
        try
        {
            var connection = Connection;
            var snapshot = await _service.RunExclusiveAsync(connection, async token =>
            {
                var profileId = await _service.ResolveActiveProfileIdAsync(connection, allowFallback: false, cancellationToken: token);
                var state = await _service.ReadHapticScrollProfileAsync(connection, profileId, cancellationToken: token);
                return (ProfileId: profileId, State: state);
            }, cancellationToken);
            if (cancellationToken.IsCancellationRequested || _disposed != 0 || !ReferenceEquals(connection, Connection)) return;
            ApplyHapticProfileState(snapshot.State, snapshot.ProfileId);
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!RazerHidDeviceService.IsDeferredOptionalReadFailure(exception))
            {
                ErrorText = exception.Message;
            }
        }
        finally
        {
            IsHapticScrollBusy = false;
        }
    }

    [ProfileSetting("mouse.haptic-scroll-level", DeviceCategory.Mouse, powerScoped: true)]
    public Task ApplyHapticScrollAsync(CancellationToken cancellationToken = default) =>
        ApplyHapticScrollDraftAsync(null, cancellationToken);

    [NotProfileScoped]
    private Task ApplyHapticScrollDraftAsync(HapticScrollProfile? captured, CancellationToken cancellationToken,
        byte? expectedProfileId = null)
    {
        expectedProfileId ??= _confirmedHapticScrollProfileId;
        return RunHapticWriteAsync(
            async (operation, token) =>
            {
                if (expectedProfileId != operation.ProfileId)
                    throw new InvalidOperationException(AppStrings.Text("HapticCurveReadFirst"));
                var draft = captured ?? CaptureHapticProfile();
                var applied = await _service.ApplyHapticScrollProfileAsync(operation.Connection, draft, operation.ProfileId,
                    (state, ct) => PersistHapticProfileAsync(operation, state, ct), token);
                ApplyHapticProfileState(applied, operation.ProfileId);
            }, cancellationToken);
    }

    private HapticScrollProfile CaptureHapticProfile()
    {
        if (_confirmedHapticScroll is null || _confirmedHapticScrollProfileId is not { } profileId)
            throw new InvalidOperationException(AppStrings.Text("HapticCurveReadFirst"));
        var draft = new HapticScrollProfile
        {
            ActiveStage = (byte)(SelectedHapticScrollStageIndex + 1),
            StageTypes = HapticScrollStages.Where(stage => stage.IsActive).Select(stage => stage.Id).ToList(),
            Custom = _confirmedHapticScroll.Custom?.Clone(),
        };
        if (_hapticCurveEdited && HapticCurveUp is not null && HapticCurveDown is not null)
            draft.Custom = new HapticScrollCurve { Linked = HapticCurvesLinked, Up = HapticCurveUp.Capture(),
                Down = HapticCurvesLinked ? HapticCurveUp.Capture() : HapticCurveDown.Capture() }.Generate(profileId);
        draft.Validate();
        return draft;
    }

    private void ApplyHapticProfileState(HapticScrollProfile state, byte profileId)
    {
        _confirmedHapticScroll = state.Clone();
        _confirmedHapticScrollProfileId = profileId;
        var definitions = StageDefinitions();
        HapticScrollStages.Clear();
        foreach (var id in state.StageTypes.Concat(definitions.Select(s => s.Id).Except(state.StageTypes)))
        {
            var row = definitions.Single(s => s.Id == id);
            row.IsActive = state.StageTypes.Contains(id);
            row.PropertyChanged += (_, _) =>
            {
                if (!HapticScrollStages.Any(s => s.IsActive && s.Id == _selectedHapticScrollStageType))
                    _selectedHapticScrollStageType = HapticScrollStages.FirstOrDefault(s => s.IsActive)?.Id ?? 0;
                OnPropertyChanged(nameof(HapticScrollStageNames));
                OnPropertyChanged(nameof(SelectedHapticScrollStageIndex));
            };
            HapticScrollStages.Add(row);
        }
        OnPropertyChanged(nameof(HapticScrollStageNames));
        SelectedHapticScrollStageIndex = state.ActiveStage - 1;
        OnPropertyChanged(nameof(SelectedHapticScrollStageIndex));
        HapticScrollCurve? curve = null;
        if (state.Custom is { } custom)
            try { curve = HapticScrollCurve.FromMetadata(custom.Metadata); } catch (InvalidDataException) { }
        SetHapticCurve(curve);
        _hapticCurveEdited = false;
    }

    private void SetHapticCurve(HapticScrollCurve? curve)
    {
        _loadingHapticCurve = true;
        HapticCurveUp = curve is null ? null : new(AppStrings.Text("HapticCurveUp"), curve.Up);
        HapticCurveDown = curve is null ? null : new(AppStrings.Text("HapticCurveDown"), curve.Down);
        HapticCurvesLinked = curve?.Linked ?? true;
        if (HapticCurveUp is not null) HapticCurveUp.PropertyChanged += (_, _) => _hapticCurveEdited = true;
        if (HapticCurveDown is not null) HapticCurveDown.PropertyChanged += (_, _) => _hapticCurveEdited = true;
        _loadingHapticCurve = false;
        OnPropertyChanged(nameof(HapticCurveUp));
        OnPropertyChanged(nameof(HapticCurveDown));
        OnPropertyChanged(nameof(HapticCurveEditorVisibility));
        OnPropertyChanged(nameof(CanEditHapticScroll));
        OnPropertyChanged(nameof(CanCreateHapticCurve));
        OnPropertyChanged(nameof(CanRestoreHapticCurve));
    }

    public void CreateDefaultHapticCurve()
    {
        if (!CanCreateHapticCurve) return;
        SetHapticCurve(new HapticScrollCurve());
        _hapticCurveEdited = true;
        HapticScrollStages.Single(stage => stage.Id == RazerHidHapticScrollStageIds.Custom).IsActive = true;
        SelectedHapticScrollStageIndex = HapticScrollStages.Where(s => s.IsActive).ToList().FindIndex(s => s.Id == RazerHidHapticScrollStageIds.Custom);
    }

    public Task RestoreSavedHapticCurveAsync(CancellationToken token = default) =>
        RunHapticWriteAsync(async (operation, ct) =>
            {
                var key = ProfileResolver.GetDeviceKey(operation.Connection.ToDescriptor());
                if (operation.Profile?.Devices.GetValueOrDefault(key)?.Viper.HapticScroll?.Clone() is not { } saved) return;
                var applied = await _service.ApplyHapticScrollProfileAsync(operation.Connection, saved, operation.ProfileId,
                    persist: (_, _) =>
                    {
                        RequireHapticContext(operation);
                        return Task.CompletedTask;
                    }, cancellationToken: ct);
                ApplyHapticProfileState(applied, operation.ProfileId);
            }, token);

    private sealed record HapticScrollOperation(RazerHidDeviceConnection Connection, byte ProfileId,
        ProfileDefinition? Profile, Func<bool> IsCurrent);

    private static void RequireHapticContext(HapticScrollOperation operation)
    {
        if (!operation.IsCurrent())
            throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
    }

    private async Task RunHapticWriteAsync(
        Func<HapticScrollOperation, CancellationToken, Task> action, CancellationToken token)
    {
        if (!CanApplyHapticScroll) return;
        var connection = Connection;
        var profile = _getActiveProfile?.Invoke();
        var document = _getAutoApplyProfileDocument?.Invoke();
        var profileName = document?.ActiveProfileName;
        var powerSource = _powerStateProvider?.Invoke();
        bool IsCurrent() => _disposed == 0 && ReferenceEquals(connection, Connection) &&
            ReferenceEquals(profile, _getActiveProfile?.Invoke()) &&
            ReferenceEquals(document, _getAutoApplyProfileDocument?.Invoke()) &&
            profileName == document?.ActiveProfileName && powerSource == _powerStateProvider?.Invoke();
        IsHapticScrollBusy = true;
        _operationSucceeded = false;
        _operationStatusOverride = null;
        try
        {
            // Keep profile replay's lock order through the hardware write, save and rollback.
            if (_profileOperationGate is not null) await _profileOperationGate.WaitAsync(token);
            try
            {
                await _service.RunExclusiveAsync(connection, async ct =>
                {
                    if (!IsCurrent()) throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
                    var profileId = await _service.ResolveActiveProfileIdAsync(connection, allowFallback: false, cancellationToken: ct);
                    var operation = new HapticScrollOperation(connection, profileId, profile, IsCurrent);
                    RequireHapticContext(operation);
                    await action(operation, ct);
                }, token);
            }
            finally { _profileOperationGate?.Release(); }
            ErrorText = string.Empty;
            _operationSucceeded = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { ErrorText = error.Message; }
        finally
        {
            IsHapticScrollBusy = false;
            OnPropertyChanged(nameof(OperationStatusText));
        }
    }

    internal Func<Task<string?>>? PrepareHapticAutoApply(CancellationToken token)
    {
        if (!CanEditHapticScroll) return null;
        var profileId = _confirmedHapticScrollProfileId;
        HapticScrollProfile draft;
        try { draft = CaptureHapticProfile(); }
        catch (Exception exception) when (exception is InvalidDataException or InvalidOperationException)
        { return () => Task.FromResult<string?>(exception.Message); }
        if (_confirmedHapticScroll!.ContentEquals(draft)) return null;
        return CaptureMouseApply(() => CanApplyHapticScroll, () => { }, ct => ApplyHapticScrollDraftAsync(draft, ct, profileId), token);
    }

    private async Task PersistHapticProfileAsync(HapticScrollOperation operation, HapticScrollProfile state, CancellationToken token)
    {
        RequireHapticContext(operation);
        if (operation.Profile is not { } profile || _saveProfileAsync is null) return;
        var key = ProfileResolver.GetDeviceKey(operation.Connection.ToDescriptor());
        if (ProfileDeviceBindings.IsExcluded(profile, key)) return;
        var created = !profile.Devices.TryGetValue(key, out var settings);
        if (created) profile.Devices[key] = settings = new DeviceProfileSettings();
        var previous = settings!.Viper.HapticScroll;
        var previousLevel = settings.Viper.HapticScrollLevel;
        settings.Viper.HapticScroll = state.Clone();
        settings.Viper.HapticScroll.Custom ??= previous?.Custom?.Clone();
        if (settings.Viper.HapticScroll.Custom is { } custom) custom.Metadata[0] = operation.ProfileId;
        settings.Viper.HapticScrollLevel = state.ActiveStage;
        try
        {
            if (!await _saveProfileAsync(token)) throw new IOException(AppStrings.Text("ViperSettingAppliedProfileSaveFailed"));
            RequireHapticContext(operation);
        }
        catch
        {
            settings.Viper.HapticScroll = previous;
            settings.Viper.HapticScrollLevel = previousLevel;
            if (created) profile.Devices.Remove(key);
            throw;
        }
    }

    private static RazerHidHapticScrollStageRowViewModel[] StageDefinitions() =>
    [
        new(RazerHidHapticScrollStageIds.Standard, AppStrings.Text("RazerHidHapticScrollStandard"), true),
        new(RazerHidHapticScrollStageIds.Distinct, AppStrings.Text("RazerHidHapticScrollDistinct"), true),
        new(RazerHidHapticScrollStageIds.UltraFine, AppStrings.Text("RazerHidHapticScrollUltraFine"), true),
        new(RazerHidHapticScrollStageIds.Adaptive, AppStrings.Text("RazerHidHapticScrollAdaptive"), true),
        new(RazerHidHapticScrollStageIds.SmoothScroll, AppStrings.Text("RazerHidHapticScrollSmooth"), true),
        new(RazerHidHapticScrollStageIds.Custom, AppStrings.Text("RazerHidHapticScrollCustom"), false),
    ];
}
