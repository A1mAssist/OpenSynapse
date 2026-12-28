using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private RazerHidDpiStages? _rememberedMouseDpiStages;
    private readonly CancellationTokenSource _dpiLifetime = new();
    private enum DpiSource { Device, Stage, Acknowledged }
    private readonly record struct CurrentDpi(int X, int Y, DpiSource Source);
    private CurrentDpi? _currentDpi;
    private bool _freshDeviceDpi;
    private (byte Slot, byte? Active, int? Count, CurrentDpi? Value, bool? DriverMode)? _lastDpiLog;

    private void LogDpiState(string? error = null)
    {
        var table = _confirmedMouseDpiStages;
        var state = (ActiveOnboardProfileId, table?.ActiveStage, table?.Stages.Count, _currentDpi, _basicState?.SoftwareMode);
        if (error is null && _lastDpiLog == state) return;
        _service.LogDpi(Connection, _lastDpiLog is null ? "connect" : "hardware", ActiveOnboardProfileId,
            table?.ActiveStage, table?.Stages.Count, _currentDpi is { } dpi ? (dpi.X, dpi.Y) : null,
            $"via={_currentDpi?.Source} driverMode={_basicState?.SoftwareMode}" + (error is null ? "" : $" failed={error}"));
        if (error is null) _lastDpiLog = state;
    }

    private void LogDpiEdit(byte slot, (int X, int Y) target, RazerHidDpiStages? draft, bool sync, long generation)
    {
        var table = draft ?? _confirmedMouseDpiStages;
        var outcome = !SameDpiLink(generation) ? "failed=connection-changed" :
            !_operationSucceeded ? $"failed={(!string.IsNullOrEmpty(ErrorText) ? ErrorText : "cancelled")}" :
            _currentDpi is { } value && sync && (value.X, value.Y) != target ? $"failed=mismatch actual={value.X}x{value.Y}" :
            (draft is null ? "" : "table=verified ") +
            (!sync ? "live=unchanged" : _currentDpi?.Source == DpiSource.Device ? "live=verified" : "live=acknowledged");
        _service.LogDpi(Connection, draft is null ? "ui-dpi" : "ui-stage", slot, table?.ActiveStage,
            table?.Stages.Count, target, $"{outcome} driverMode={_basicState?.SoftwareMode}");
        if (_operationSucceeded)
            _lastDpiLog = (slot, table?.ActiveStage, table?.Stages.Count, _currentDpi, _basicState?.SoftwareMode);
    }

    public double DpiInputX => DpiX > 0 ? DpiX : double.NaN;
    public double DpiInputY => DpiY > 0 ? DpiY : double.NaN;
    public string DpiText => _currentDpi is { } dpi
        ? $"{dpi.X} x {dpi.Y} DPI" + (dpi.Source == DpiSource.Acknowledged
            ? $" · {AppStrings.Text("RazerHidSmartTrackingReadbackUnavailable")}" : string.Empty)
        : AppStrings.Text("DiagnosticProtocolUnavailable");

    private bool DpiIdle => _disposed == 0 && !Connection.IsDisconnected && !IsDpiBusy && !IsDpiStagesBusy &&
        !IsDpiStagesLoading && !IsOnboardProfileBusy && CardReady(RazerHidBackendCapability.OnboardProfileRead);
    private bool SameDpiLink(long generation) => _disposed == 0 && !Connection.IsDisconnected &&
        !_service.IsCalibrationLinkDown(Connection) && _service.GetCalibrationConnectionGeneration(Connection) == generation;
    private (int X, int Y)? AcknowledgedDpi => Connection.GetAcknowledgedDpi(ActiveOnboardProfileId == 0 ? (byte)1 : ActiveOnboardProfileId);
    public bool CanWriteDpi => CanUse(RazerHidBackendCapability.DpiWrite) && DpiIdle;
    public bool CanWriteDpiY => CanWriteDpi && Connection.Definition.SupportsIndependentDpi;
    private bool CanEditDpi => CanWriteDpi && DpiX >= 100 && DpiY >= 100 && DpiX <= MaximumDpi && DpiY <= MaximumDpi;
    internal bool CanSwitchDpiStage => CanWriteDpiStages && CanWriteDpi && CanEditDpiStages;
    public bool CanToggleDpiStages => CanSwitchDpiStage && _currentDpi is not null;
    public Visibility DpiSwitchUnavailableVisibility => VisibleWhen(!RequiresRescan && _confirmedMouseDpiStages is not null &&
        (!Has(RazerHidBackendCapability.DpiStagesWrite) || !Has(RazerHidBackendCapability.DpiWrite)));

    private void SetCurrentDpi(CurrentDpi? dpi)
    {
        _currentDpi = dpi;
        (DpiX, DpiY) = (dpi?.X ?? 0, dpi?.Y ?? 0);
        OnPropertyChanged(nameof(DpiText));
        NotifyDpiStageModeChanged();
    }

    private void AcceptDpiStages(RazerHidDpiStages state)
    {
        var active = state.Stages[state.ActiveStage - 1];
        // An independent sensitivity can legitimately differ from the active row.
        var old = _confirmedMouseDpiStages is { } previous ? previous.Stages[previous.ActiveStage - 1] : null;
        var changed = old is not null && (old.Number, old.X, old.Y) != (active.Number, active.X, active.Y);
        if (!_freshDeviceDpi && AcknowledgedDpi is { } ack && (active.X, active.Y) != ack)
            SetCurrentDpi(new(ack.X, ack.Y, DpiSource.Acknowledged));
        else if (!_freshDeviceDpi && (changed || _currentDpi is null || _currentDpi.Value.Source == DpiSource.Acknowledged))
            SetCurrentDpi(new(active.X, active.Y, DpiSource.Stage));
        _freshDeviceDpi = false;
        if (_confirmedMouseDpiStages is { } table && table.Stages.SequenceEqual(state.Stages) &&
            DpiStages.Count == state.Stages.Count)
        {
            _confirmedMouseDpiStages = state;
            ActiveDpiStage = state.ActiveStage;
            if (state.Stages.Count > 1) _rememberedMouseDpiStages = state;
        }
        else ReplaceDpiStages(state);
        LogDpiState();
    }

    public bool CanAddDpiStage => CanToggleDpiStages && DpiStages.Count < 5;
    public bool CanRemoveDpiStage => CanToggleDpiStages && DpiStages.Count > 1;
    public Visibility DpiStageRowsVisibility => VisibleWhen(DpiStagesEnabled ||
        !Connection.Capabilities.Contains(RazerHidBackendCapability.DpiStagesWrite) ||
        !Connection.Capabilities.Contains(RazerHidBackendCapability.DpiWrite));

    public bool DpiStagesEnabled
    {
        get => DpiStages.Count > 1;
        set
        {
            if (value == DpiStagesEnabled || !CanToggleDpiStages || _currentDpi is not { } dpi) return;
            var current = new RazerHidDpiStage(1, dpi.X, dpi.Y,
                DpiStages[ActiveDpiStage - 1].Z);
            if (!value)
            {
                _rememberedMouseDpiStages = new(ActiveDpiStage,
                    DpiStages.Select(row => new RazerHidDpiStage(row.Number, row.X, row.Y, row.Z)).ToArray());
                ReplaceDpiStages(new(1, [current]), confirm: false);
                return;
            }

            var remembered = _rememberedMouseDpiStages;
            var stages = remembered?.Stages.ToArray() ?? new[] { 400, 800, 1600, 3200, 6400 }
                .Select((dpi, index) => new RazerHidDpiStage((byte)(index + 1),
                    Math.Min(dpi, MaximumDpi), Math.Min(dpi, MaximumDpi))).ToArray();
            var active = remembered is null ? 0 : remembered.ActiveStage - 1;
            if (stages[active].X != current.X || stages[active].Y != current.Y)
            {
                var matching = Array.FindIndex(stages, stage => stage.X == current.X && stage.Y == current.Y);
                if (matching >= 0) active = matching;
            }
            // Enabling stages must not change the pointer's current sensitivity.
            stages[active] = current with { Number = (byte)(active + 1), Z = stages[active].Z };
            ReplaceDpiStages(new((byte)(active + 1), stages), confirm: false);
        }
    }

    internal bool AddDpiStage()
    {
        if (!CanAddDpiStage || _currentDpi is not { } dpi) return false;
        var stages = DpiStages.Select(row => new RazerHidDpiStage(row.Number, row.X, row.Y, row.Z)).ToList();
        stages.Add(new((byte)(stages.Count + 1), dpi.X, dpi.Y,
            stages[ActiveDpiStage - 1].Z));
        ReplaceDpiStages(new(ActiveDpiStage, stages), confirm: false);
        return true;
    }

    internal bool RemoveDpiStage(RazerHidDpiStageRowViewModel row)
    {
        if (!CanRemoveDpiStage || !DpiStages.Contains(row)) return false;
        var removed = DpiStages.IndexOf(row);
        var active = ActiveDpiStage - 1;
        if (removed <= active) active = Math.Max(0, active - 1);
        var stages = DpiStages.Where(candidate => !ReferenceEquals(candidate, row))
            .Select((candidate, index) => new RazerHidDpiStage((byte)(index + 1), candidate.X, candidate.Y, candidate.Z)).ToArray();
        ReplaceDpiStages(new((byte)(active + 1), stages), confirm: false);
        return true;
    }

    private RazerHidDpiStages? ReadRememberedDpiStages()
    {
        var active = _getActiveProfile?.Invoke();
        var profile = ReadProfile(settings => settings.Viper.DpiStages, active,
            active is null ? null : Connection.DpiFallbackKey(active));
        if (profile?.RememberedStages is not { Count: >= 2 and <= 5 } stages ||
            profile.RememberedActiveStage < 1 || profile.RememberedActiveStage > stages.Count ||
            stages.Where((stage, index) => stage.Number != index + 1 ||
                stage.X < 100 || stage.Y < 100 || stage.X > MaximumDpi || stage.Y > MaximumDpi).Any()) return null;
        return new(profile.RememberedActiveStage,
            stages.Select(stage => new RazerHidDpiStage(stage.Number, stage.X, stage.Y, stage.Z)).ToArray());
    }

    private void NotifyDpiStageModeChanged()
    {
        OnPropertyChanged(nameof(CanWriteDpi));
        OnPropertyChanged(nameof(CanWriteDpiY));
        OnPropertyChanged(nameof(CanWriteDpiStages));
        OnPropertyChanged(nameof(CanSwitchDpiStage));
        OnPropertyChanged(nameof(DpiSwitchUnavailableVisibility));
        OnPropertyChanged(nameof(DpiStagesEnabled));
        OnPropertyChanged(nameof(DpiStageRowsVisibility));
        OnPropertyChanged(nameof(CanToggleDpiStages));
        OnPropertyChanged(nameof(CanAddDpiStage));
        OnPropertyChanged(nameof(CanRemoveDpiStage));
        var canSwitch = CanSwitchDpiStage;
        var canRemove = CanRemoveDpiStage;
        foreach (var row in DpiStages)
        {
            row.SetEditable(CanWriteDpiStages);
            row.SetSelectable(canSwitch);
            row.SetRemovable(canRemove);
        }
    }

    private static List<ViperDpiStageProfile> ToDpiStageProfiles(RazerHidDpiStages? state) =>
        state?.Stages.Select(stage => new ViperDpiStageProfile
            { Number = stage.Number, X = stage.X, Y = stage.Y, Z = stage.Z }).ToList() ?? [];

    private async Task<CurrentDpi?> WriteDpiStagesAndDpiAsync(
        RazerHidDpiStages state, (int X, int Y)? target, byte profileId, long generation, CancellationToken token)
    {
        await CheckTargetAsync();
        await _service.SetDpiStagesAsync(Connection, state, token, profileId);
        token.ThrowIfCancellationRequested();
        if (!SameDpiLink(generation)) throw new RazerReportMismatchException("DPI connection changed.");
        var reported = await _service.GetDpiStagesAsync(Connection, token, profileId: profileId);
        if (!reported.Matches(state))
            throw new RazerReportMismatchException("DPI stage readback differs from the requested table.");

        // The table alone does not move the pointer on every model.
        if (target is not { } live) return null;
        await CheckTargetAsync();
        var (x, y) = (live.X, Connection.Definition.SupportsIndependentDpi ? live.Y : live.X);
        var dpi = await _service.SetDpiAsync(Connection, x, y, token, profileId);
        // null means the firmware refuses the legacy current-DPI read-back. The stage
        // table above already confirmed the write, so an unreadable DPI is not a mismatch.
        if (dpi is { } value && value != (x, y))
            throw new RazerReportMismatchException("Active DPI readback differs from the requested sensitivity.");
        return new(x, y, dpi is null ? DpiSource.Stage : DpiSource.Device);

        async Task CheckTargetAsync()
        {
            token.ThrowIfCancellationRequested();
            if (!SameDpiLink(generation) || !await IsOnboardEditCurrentAsync(profileId, token) || !SameDpiLink(generation))
                throw new RazerReportMismatchException("DPI edit target changed.");
        }
    }
}
