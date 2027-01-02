using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel : IMouseDpiStageEditor
{
    private RazerHidDpiStages? _rememberedMouseDpiStages;
    private readonly CancellationTokenSource _dpiLifetime = new();
    private enum DpiSource { Device, Stage, Acknowledged }
    private readonly record struct CurrentDpi(int X, int Y, DpiSource Source);
    private CurrentDpi? _currentDpi;
    private bool _freshDeviceDpi;
    private bool _dpiRecoveryRequired;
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
    private HidDpiAccess DpiAccess => new(Connection.EffectiveCapabilities, _unsupported);
    public bool CanWriteDpi => !_dpiRecoveryRequired && CanWrite && DpiAccess.CanSetCurrent && DpiIdle;
    public bool CanWriteDpiY => CanWriteDpi && Connection.Definition.SupportsIndependentDpi;
    private bool CanEditDpi => CanWriteDpi && DpiX >= 100 && DpiY >= 100 && DpiX <= MaximumDpi && DpiY <= MaximumDpi;
    internal bool CanSwitchDpiStage => CanWriteDpiStages && CanWriteDpi && CanEditDpiStages;
    public bool CanToggleDpiStages => CanSwitchDpiStage && _currentDpi is not null;
    public Visibility DpiSwitchUnavailableVisibility => VisibleWhen(!RequiresRescan && _confirmedMouseDpiStages is not null &&
        DpiAccess.Missing(table: true, live: true) is not null);

    private void SetCurrentDpi(CurrentDpi? dpi)
    {
        _currentDpi = dpi;
        (DpiX, DpiY) = (dpi?.X ?? 0, dpi?.Y ?? 0);
        OnPropertyChanged(nameof(DpiText));
        NotifyDpiStageModeChanged();
    }

    private void AcceptDpiStages(RazerHidDpiStages state)
    {
        var active = state.Active;
        // An independent sensitivity can legitimately differ from the active row.
        var old = _confirmedMouseDpiStages?.Active;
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
            ReplaceDpiStages(RazerDpiTable.Toggle(this, dpi.X, dpi.Y, value, ref _rememberedMouseDpiStages), confirm: false);
        }
    }

    bool IMouseDpiStageEditor.SelectDpiStage(MouseDpiStageRowViewModel row)
    {
        if (!CanSwitchDpiStage || row is not RazerHidDpiStageRowViewModel hid || !DpiStages.Contains(hid)) return false;
        ActiveDpiStage = row.Number;
        return true;
    }

    bool IMouseDpiStageEditor.AddDpiStage()
    {
        if (!CanAddDpiStage || _currentDpi is not { } dpi) return false;
        ReplaceDpiStages(RazerDpiTable.Add(this, dpi.X, dpi.Y), confirm: false);
        return true;
    }

    bool IMouseDpiStageEditor.RemoveDpiStage(MouseDpiStageRowViewModel row)
    {
        if (!CanRemoveDpiStage || row is not RazerHidDpiStageRowViewModel hid || !DpiStages.Contains(hid)) return false;
        ReplaceDpiStages(RazerDpiTable.Remove(this, hid), confirm: false);
        return true;
    }

    private RazerHidDpiStages? ReadRememberedDpiStages()
    {
        var active = _getActiveProfile?.Invoke();
        var profile = ReadProfile(settings => settings.Viper.DpiStages, active,
            active is null ? null : Connection.DpiFallbackKey(active));
        return RazerDpiTable.Remembered(profile, MaximumDpi);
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

    private static async Task<CurrentDpi?> WriteDpiStagesAndDpiAsync(HidDpiWriter writer,
        RazerHidDpiStages state, (int X, int Y)? target, CancellationToken token)
    {
        await writer.WriteTableAsync(state, token);
        if (target is not { } live) return null;
        var dpi = await writer.WriteLiveAsync(live, token);
        return new(dpi.X, dpi.Y, dpi.Verified ? DpiSource.Device : DpiSource.Stage);
    }
}
