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

    public bool DpiRequiresRescan
    {
        get => _dpiRequiresRescan;
        private set
        {
            if (!SetField(ref _dpiRequiresRescan, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            NotifyDpiStageModeChanged();
        }
    }

    public bool CanToggleDpiStages => CanEdit && _confirmedMouseDpiStages is not null &&
        _dpiStagesOnboardProfileId == _service?.DpiProfileId &&
        _confirmedMouseDpiProfileId == _dpiStagesOnboardProfileId &&
        _confirmedMouseDpi is { X: >= 1 and <= 65535, Y: >= 1 and <= 65535 } &&
        DpiStages.Count is >= 1 and <= 5 && ActiveDpiStage >= 1 && ActiveDpiStage <= DpiStages.Count &&
        DpiStages.All(row => ValidMouseNumber(row.X, 1, 65535) && ValidMouseNumber(row.Y, 1, 65535)) &&
        !DpiStages.Where((row, index) => row.Index != index + 1).Any() &&
        ReferenceEquals(_dpiStagesProfileDocument, _getProfile?.Invoke()) &&
        _dpiStagesProfileName == _getProfile?.Invoke().ActiveProfileName;
    public bool CanAddDpiStage => CanToggleDpiStages && DpiStages.Count < 5;
    public bool CanRemoveDpiStage => CanToggleDpiStages && DpiStages.Count > 1;
    public Visibility DpiStageRowsVisibility => DpiStagesEnabled ? Visibility.Visible : Visibility.Collapsed;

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
        OnPropertyChanged(nameof(DpiStagesEnabled));
        OnPropertyChanged(nameof(DpiStageRowsVisibility));
        OnPropertyChanged(nameof(CanToggleDpiStages));
        OnPropertyChanged(nameof(CanAddDpiStage));
        OnPropertyChanged(nameof(CanRemoveDpiStage));
        foreach (var row in DpiStages) row.SetState(row.Index == ActiveDpiStage, CanRemoveDpiStage);
    }

    private Task<bool> ApplyDpiStagesAsync(RazerBleDpiStages draft, RazerBleDpiStages? remembered,
        CancellationToken cancellationToken) =>
        _lifetime.RunAsync(token => ApplyDpiStagesCoreAsync(draft, remembered, token), cancellationToken);

    private async Task<bool> ApplyDpiStagesCoreAsync(RazerBleDpiStages draft, RazerBleDpiStages? remembered,
        CancellationToken token)
    {
        var document = _getProfile?.Invoke();
        var profileName = document?.ActiveProfileName;
        var service = _service;
        var onboard = service?.DpiProfileId;
        if (ProfileOperationGate is not null) await ProfileOperationGate.WaitAsync(token);
        try
        {
            if (!CanEdit || service is null || _dpiStagesOnboardProfileId != onboard ||
                !ReferenceEquals(_dpiStagesProfileDocument, document) || _dpiStagesProfileName != profileName ||
                !TargetMatches() || !BeginOperation()) return false;
            RazerBleDpiStages? previous = null;
            (int X, int Y, int Z) previousDpi = default;
            var previousMemory = ReadRememberedDpiStages();
            var writeStarted = false;
            try
            {
                // Validate before issuing the first write, including wire metadata.
                _ = RazerBleProtocol30.CreateSetDpiStages(0, onboard!.Value, draft);
                if (draft.Stages.Any(stage => stage.X < 1 || stage.Y < 1))
                    throw new ArgumentOutOfRangeException(nameof(draft));
                previous = await service.ReadDpiStagesAsync(onboard.Value, token);
                previousDpi = await service.ReadDpiAsync(onboard.Value, token);
                if (!TargetMatches()) throw new OperationCanceledException();
                writeStarted = true;
                await WriteDpiStagesAndDpiAsync(service, onboard.Value, draft, draft.Stages[draft.ActiveStage - 1].X,
                    draft.Stages[draft.ActiveStage - 1].Y, token);
                if (!TargetMatches()) throw new OperationCanceledException();
                var memory = draft.Stages.Count > 1 ? draft : remembered;
                if (!await PersistMouseAsync(mouse => ApplyDpiStagesToProfile(mouse, draft, memory), token))
                    throw new IOException(AppStrings.Text("ViperSettingAppliedProfileSaveFailed"));
                ApplyDpiStages(draft);
                _rememberedMouseDpiStages = memory;
                var active = draft.Stages[draft.ActiveStage - 1];
                _confirmedMouseDpi = (active.X, active.Y);
                (DpiX, DpiY) = (active.X, active.Y);
                DpiStagesStatusText = OperationStatusText = AppStrings.Text("BlackSharkSaved");
                return true;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                ErrorText = exception is OperationCanceledException ? AppStrings.Text("SettingAutoApplyCancelled") : exception.Message;
                if (!writeStarted && TargetMatches() && _confirmedMouseDpiStages is { } confirmed &&
                    _confirmedMouseDpi is { } confirmedDpi)
                {
                    ApplyDpiStages(confirmed);
                    _rememberedMouseDpiStages = previousMemory;
                    (DpiX, DpiY) = confirmedDpi;
                }
                if (writeStarted && previous is not null)
                {
                    try
                    {
                        await WriteDpiStagesAndDpiAsync(service, onboard!.Value, previous, previousDpi.X, previousDpi.Y, CancellationToken.None);
                        if (TargetMatches())
                        {
                            ApplyDpiStages(previous);
                            _rememberedMouseDpiStages = previousMemory;
                            _confirmedMouseDpi = (previousDpi.X, previousDpi.Y);
                            (DpiX, DpiY) = (previousDpi.X, previousDpi.Y);
                        }
                    }
                    catch (Exception rollbackException) when (IsExpectedException(rollbackException))
                    {
                        _confirmedMouseDpiStages = null;
                        _confirmedMouseDpi = null;
                        DpiRequiresRescan = true;
                        ErrorText = $"{ErrorText} {AppStrings.Text("RazerHidProtocolRescanRequired")}";
                    }
                }
                if (!TargetMatches())
                {
                    _confirmedMouseDpiStages = null;
                    _rememberedMouseDpiStages = null;
                    _confirmedMouseDpi = null;
                    _confirmedMouseDpiProfileId = _dpiStagesOnboardProfileId = null;
                }
                DpiStagesStatusText = OperationStatusText = string.Empty;
                return false;
            }
            finally { EndOperation(); }
        }
        finally { ProfileOperationGate?.Release(); }

        bool TargetMatches() => ReferenceEquals(service, _service) &&
            ReferenceEquals(document, _getProfile?.Invoke()) && profileName == _getProfile?.Invoke().ActiveProfileName &&
            onboard == service?.DpiProfileId;
    }

    private static async Task WriteDpiStagesAndDpiAsync(RazerBleDeviceService service, byte profileId, RazerBleDpiStages stages,
        int x, int y, CancellationToken token)
    {
        var applied = await service.SetDpiStagesAsync(stages, profileId, token);
        if (applied.ActiveStage != stages.ActiveStage || !applied.Stages.SequenceEqual(stages.Stages))
            throw new InvalidOperationException("DPI stage readback differs from the requested table.");
        var dpi = await service.SetDpiAsync(x, y, profileId, token);
        if (dpi.X != x || dpi.Y != y)
            throw new InvalidOperationException("Active DPI readback differs from the requested sensitivity.");
    }
}
