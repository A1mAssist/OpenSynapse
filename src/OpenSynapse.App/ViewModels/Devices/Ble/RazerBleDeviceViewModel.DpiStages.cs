using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    private RazerBleDpiStages? _rememberedMouseDpiStages;
    private ProfileDocument? _dpiStagesProfileDocument;
    private string? _dpiStagesProfileName;
    private byte? _dpiStagesOnboardProfileId;
    private bool _dpiRequiresRescan;

    internal bool DpiRequiresRescan
    {
        get => _dpiRequiresRescan;
        private set
        {
            if (!SetField(ref _dpiRequiresRescan, value)) return;
            if (value) _service?.InvalidateDpiAcknowledgement();
            NotifyDpiStageModeChanged();
        }
    }

    private long? _dpiConnection;
    private bool _syncingDpi;
    private bool SameDpiTarget => _service is { } service && _dpiConnection is not null &&
        service.DpiConnection == _dpiConnection && _confirmedMouseDpiProfileId == service.DpiProfileId &&
        ReferenceEquals(_dpiStagesProfileDocument, _getProfile?.Invoke()) &&
        _dpiStagesProfileName == _getProfile?.Invoke().ActiveProfileName;
    private bool HasDpiTarget => CanEdit && !DpiRequiresRescan && !_syncingDpi && _confirmedMouseDpi is not null && SameDpiTarget;
    public bool CanWriteDpi => HasDpiTarget && !_service!.DpiWriteUnsupported &&
        (_confirmedMouseDpiStages is not { Stages.Count: 1 } || CanEditDpiStages);
    public bool CanEditDpiStages => HasDpiTarget && _confirmedMouseDpiStages is not null &&
        _dpiStagesOnboardProfileId == _confirmedMouseDpiProfileId && !_service!.DpiStagesWriteUnsupported;
    public bool CanToggleDpiStages => CanWriteDpi && CanEditDpiStages && ValidStageDraft;
    private bool ValidStageDraft =>
        DpiStages.Count is >= 1 and <= 5 && ActiveDpiStage >= 1 && ActiveDpiStage <= DpiStages.Count &&
        DpiStages.All(row => ValidMouseNumber(row.X, 1, 65535) && ValidMouseNumber(row.Y, 1, 65535)) &&
        !DpiStages.Where((row, index) => row.Index != index + 1).Any();
    public bool CanAddDpiStage => CanToggleDpiStages && DpiStages.Count < 5;
    public bool CanRemoveDpiStage => CanToggleDpiStages && DpiStages.Count > 1;
    public Visibility DpiStageRowsVisibility => DpiStagesEnabled || _service?.DpiWriteUnsupported == true ||
        _service?.DpiStagesWriteUnsupported == true ? Visibility.Visible : Visibility.Collapsed;

    public bool DpiStagesEnabled
    {
        get => DpiStages.Count > 1;
        set
        {
            if (value == DpiStagesEnabled || !CanToggleDpiStages) return;
            var actual = _confirmedMouseDpi!.Value;
            var current = new RazerBleDpiStage(1, actual.X, actual.Y, DpiStages[ActiveDpiStage - 1].Z);
            if (!value)
            {
                _rememberedMouseDpiStages = CaptureMouseDpiStages();
                ApplyDpiStages(new(1, [current]), confirm: false);
                return;
            }

            var remembered = _rememberedMouseDpiStages;
            var stages = remembered?.Stages.ToArray() ?? new[] { 400, 800, 1600, 3200, 6400 }
                .Select((dpi, index) => new RazerBleDpiStage((byte)(index + 1), dpi, dpi, 0)).ToArray();
            var active = remembered is null ? 0 : remembered.ActiveStage - 1;
            if (stages[active].X != current.X || stages[active].Y != current.Y)
            {
                var matching = Array.FindIndex(stages, stage => stage.X == current.X && stage.Y == current.Y);
                if (matching >= 0) active = matching;
            }
            stages[active] = current with { Index = stages[active].Index, Z = stages[active].Z };
            ApplyDpiStages(new((byte)(active + 1), stages), confirm: false);
        }
    }

    internal bool AddDpiStage()
    {
        if (!CanAddDpiStage) return false;
        var stages = CaptureMouseDpiStages().Stages.ToList();
        var actual = _confirmedMouseDpi!.Value;
        stages.Add(new((byte)(stages.Count + 1), actual.X, actual.Y, stages[ActiveDpiStage - 1].Z));
        ApplyDpiStages(new((byte)ActiveDpiStage, stages), confirm: false);
        return true;
    }

    internal bool RemoveDpiStage(RazerBleDpiStageRowViewModel row)
    {
        if (!CanRemoveDpiStage || !DpiStages.Contains(row)) return false;
        var removed = DpiStages.IndexOf(row);
        var active = ActiveDpiStage - 1;
        if (removed <= active) active = Math.Max(0, active - 1);
        var stages = CaptureMouseDpiStages().Stages.Where((_, index) => index != removed)
            .Select((stage, index) => stage with { Index = (byte)(index + 1) }).ToArray();
        ApplyDpiStages(new((byte)(active + 1), stages), confirm: false);
        return true;
    }

    private RazerBleDpiStages? ReadRememberedDpiStages()
    {
        if (_getProfile?.Invoke()?.Devices.GetValueOrDefault(ProfileDeviceKey)?.Viper.DpiStages is not { } profile ||
            profile.RememberedStages is not { Count: >= 2 and <= 5 } stages ||
            profile.RememberedActiveStage < 1 || profile.RememberedActiveStage > stages.Count ||
            stages.Where((stage, index) => stage.Number != index + 1 || stage.X is < 1 or > 65535 ||
                stage.Y is < 1 or > 65535 || stage.Z is < 0 or > 65535).Any()) return null;
        return new(profile.RememberedActiveStage,
            stages.Select(stage => new RazerBleDpiStage(stage.Number, stage.X, stage.Y, stage.Z)).ToArray());
    }

    private void NotifyDpiStageModeChanged()
    {
        OnPropertyChanged(nameof(CanWriteDpi));
        OnPropertyChanged(nameof(CanEditDpiStages));
        OnPropertyChanged(nameof(DpiStagesStatusText));
        OnPropertyChanged(nameof(DpiStagesEnabled));
        OnPropertyChanged(nameof(DpiStageRowsVisibility));
        OnPropertyChanged(nameof(CanToggleDpiStages));
        OnPropertyChanged(nameof(CanAddDpiStage));
        OnPropertyChanged(nameof(CanRemoveDpiStage));
        var canRemove = CanRemoveDpiStage;
        foreach (var row in DpiStages) row.SetState(row.Index == ActiveDpiStage, canRemove);
    }

    private Task<bool> ApplyDpiStagesAsync(RazerBleDpiStages draft, RazerBleDpiStages? remembered,
        CancellationToken cancellationToken) =>
        _lifetime.RunAsync(token =>
        {
            if (!CanEditDpiStages || draft.ActiveStage < 1 || draft.ActiveStage > draft.Stages.Count ||
                _confirmedMouseDpiStages is not { } previous)
                return Task.FromResult(false);
            if (!CanWriteDpi && (draft.ActiveStage != previous.ActiveStage || draft.Stages.Count != previous.Stages.Count))
            {
                ApplyDpiStages(previous);
                return Task.FromResult(false);
            }
            var active = draft.Stages[draft.ActiveStage - 1];
            return WriteDpiAsync(draft, draft.Stages.Count > 1 ? draft : remembered,
                CanWriteDpi ? (active.X, active.Y) : null, token);
        }, cancellationToken);

    private async Task<bool> WriteDpiAsync(RazerBleDpiStages? draft, RazerBleDpiStages? memory,
        (int X, int Y)? dpi, CancellationToken token)
    {
        if (_service is not { } service) return false;
        var connection = _dpiConnection;
        var profileId = service.DpiProfileId;
        var document = _getProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        if (ProfileOperationGate is not null) await ProfileOperationGate.WaitAsync(token);
        try
        {
            if (!TargetMatches() || draft is not null && !CanEditDpiStages || dpi.HasValue && !CanWriteDpi ||
                !BeginOperation()) return false;
            try
            {
                var result = await service.ApplyDpiSettingsAsync(profileId, draft, dpi,
                    draft is null ? "ui-dpi" : "ui-stage", SaveAsync, token, targetMatches: TargetMatches);
                if (!TargetMatches()) throw new OperationCanceledException();
                var previous = _confirmedMouseDpiStages;
                if (draft is not null)
                {
                    ApplyDpiStages(draft);
                    _rememberedMouseDpiStages = memory;
                }
                if (dpi is { } value) ConfirmDpi(value, profileId, connection);
                else if (draft is not null && service.DpiReadUnsupported && previous is not null &&
                    previous.Stages[previous.ActiveStage - 1] is { } prior && _confirmedMouseDpi == (prior.X, prior.Y))
                {
                    var row = draft.Stages[draft.ActiveStage - 1];
                    ConfirmDpi((row.X, row.Y), profileId, connection);
                }
                DpiStagesStatusText = OperationStatusText = AppStrings.Text(!result.WroteLive || result.LiveVerified
                    ? "BlackSharkSaved" : "RazerHidSmartTrackingReadbackUnavailable");
                return true;
            }
            catch (Exception error) when (IsExpectedException(error))
            {
                if (TargetMatches())
                {
                    ErrorText = error is OperationCanceledException ? AppStrings.Text("SettingAutoApplyCancelled") : error.Message;
                    if (_confirmedMouseDpiStages is { } confirmed) ApplyDpiStages(confirmed);
                    if (_confirmedMouseDpi is { } actual) (DpiX, DpiY) = actual;
                    if (error is IOException { InnerException: AggregateException } || token.IsCancellationRequested)
                    {
                        DpiRequiresRescan = true;
                        _retryDpiRead = true;
                        _nextDpiRefresh = 0;
                    }
                    DpiStagesStatusText = DpiRequiresRescan ? ErrorText : string.Empty;
                    OperationStatusText = string.Empty;
                }
                return false;
            }
            finally { EndOperation(); }
        }
        finally { ProfileOperationGate?.Release(); }

        bool TargetMatches() => !IsDisposed && ReferenceEquals(service, _service) && connection == service.DpiConnection &&
            ReferenceEquals(document, _getProfile?.Invoke()) && profileName == document?.ActiveProfileName &&
            profileId == service.DpiProfileId;

        async Task SaveAsync(CancellationToken ct)
        {
            if (!await PersistMouseAsync(mouse =>
            {
                if (draft is not null) ApplyDpiStagesToProfile(mouse, draft, memory, dpi.HasValue);
                else if (dpi is { } value)
                {
                    (mouse.DpiX, mouse.DpiY) = value;
                    if (mouse.DpiStages is { } table) table.SynchronizeActiveDpi = false;
                }
            }, ct)) throw new IOException(AppStrings.Text("ViperSettingAppliedProfileSaveFailed"));
        }
    }
}
