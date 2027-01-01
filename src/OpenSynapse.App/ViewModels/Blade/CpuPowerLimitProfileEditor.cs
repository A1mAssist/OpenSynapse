using Microsoft.UI.Xaml;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Edits the CPU power limit stored in the browsed profile. A non-active profile
/// is saved only; the hardware is touched when that profile is current.
/// </summary>
public sealed class CpuPowerLimitProfileEditor : INotifyPropertyChanged, ICpuPowerLimitEditorTarget
{
    private readonly Func<BladeProfileSettings?> _getTarget;
    private readonly Func<bool> _isCurrent;
    private readonly Func<bool> _hasHigherOverride;
    private readonly Func<BladePerformanceMode?> _getPerformanceMode;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly Action _refreshProfile;
    private Func<CpuPowerLimitReport?> _getReport = () => null;
    private CpuPowerLimitWorkspace? _device;
    private CpuPowerLimitReport? _report;
    private double _pl1Watts;
    private double _pl2Watts;
    private bool _isAuto = true;
    private bool _saving;
    private string _statusText = string.Empty;

    public CpuPowerLimitProfileEditor(
        Func<BladeProfileSettings?> getTarget,
        Func<bool> isCurrent,
        Func<bool> hasHigherOverride,
        Func<BladePerformanceMode?> getPerformanceMode,
        Func<CancellationToken, Task<bool>> saveProfileAsync,
        Action refreshProfile)
    {
        _getTarget = getTarget;
        _isCurrent = isCurrent;
        _hasHigherOverride = hasHigherOverride;
        _getPerformanceMode = getPerformanceMode;
        _saveProfileAsync = saveProfileAsync;
        _refreshProfile = refreshProfile;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double Pl1Watts
    {
        get => IsAuto && _report is { Availability: CpuPowerLimitAvailability.Available } report
            ? report.Pl1Watts : _pl1Watts;
        set
        {
            if (!SetField(ref _pl1Watts, value))
            {
                return;
            }

            if (_report?.SupportsSeparateLimits == false)
            {
                Pl2Watts = value;
            }
        }
    }

    public double Pl2Watts
    {
        get => IsAuto && _report is { Availability: CpuPowerLimitAvailability.Available } report
            ? report.Pl2Watts : _pl2Watts;
        set => SetField(ref _pl2Watts, value);
    }

    public bool IsAuto
    {
        get => _isAuto;
        set
        {
            if (!SetField(ref _isAuto, value)) return;
            OnPropertyChanged(nameof(MaximumPl1Watts));
            OnPropertyChanged(nameof(MaximumWatts));
            if (!IsAuto)
            {
                Pl1Watts = Math.Min(Pl1Watts, MaximumPl1Watts);
                Pl2Watts = Math.Min(Pl2Watts, MaximumWatts);
            }
            OnPropertyChanged(nameof(Pl1Watts));
            OnPropertyChanged(nameof(Pl2Watts));
            OnPropertyChanged(nameof(CanEditNumbers));
            OnPropertyChanged(nameof(CanEditPl2));
        }
    }

    public bool CanEditNumbers => CanApply && !IsAuto;

    public bool CanEditPl2 =>
        CanEditNumbers && _report?.SupportsSeparateLimits != false && _report?.Xtu?.CanSetPl2 != false;

    public bool CanApply =>
        !_saving && !Xtu.MissingBackend && _device?.IsInstalling != true &&
        _getTarget() is not null &&
        (!_isCurrent() || _report is { Availability: CpuPowerLimitAvailability.Available, IsLocked: false });

    public double MinimumWatts =>
        _report?.MinimumWatts ?? CpuPowerLimit.MinimumWatts;

    public double MaximumWatts => IsAuto ? CpuPowerLimit.MaximumRestoreWatts :
        _report?.ManualPl2Maximum() ?? CpuPowerLimit.MaximumWatts;
    public double MaximumPl1Watts => IsAuto ? CpuPowerLimit.MaximumRestoreWatts :
        _report?.ManualPl1Maximum() ?? CpuPowerLimit.MaximumWatts;
    public double MinimumPl2Watts => _report?.Xtu is { } x ? (double)x.MinPl2 : MinimumWatts;
    public IntelXtuEditor Xtu { get; private set; } = new();
    public Visibility XtuInstallVisibility => _device?.XtuInstallVisibility ?? Visibility.Collapsed;
    public bool CanInstallXtu => !_saving && _device?.CanInstallXtu == true;
    public Task InstallXtuAsync(CancellationToken cancellationToken) =>
        _device?.InstallXtuAsync(cancellationToken) ?? Task.CompletedTask;
    public bool CanInstallAmd => !_saving && _device?.CanInstallAmd == true;
    public Task InstallAmdAsync(CancellationToken cancellationToken) =>
        _device?.InstallAmdAsync(cancellationToken) ?? Task.CompletedTask;

    public double StepWatts =>
        _report?.StepWatts is > 0 and var step ? step : 0.1;

    public string ReadbackText => _report switch
    {
        { Availability: CpuPowerLimitAvailability.Available } report when _isCurrent() =>
            AppStrings.FormatText("CpuPowerLimitValue", report.Pl1Watts, report.Pl2Watts),
        { Availability: CpuPowerLimitAvailability.Available } =>
            AppStrings.Text("CpuPowerLimitProfileInactive"),
        { Availability: CpuPowerLimitAvailability.PawnIoMissing, CanInstallXtu: true } =>
            AppStrings.Text("CpuXtuMissing"),
        { Availability: CpuPowerLimitAvailability.PawnIoMissing } =>
            AppStrings.Text("CpuPowerLimitPawnIoMissing"),
        { Availability: CpuPowerLimitAvailability.ModuleMissing } =>
            AppStrings.Text("CpuPowerLimitModuleMissing"),
        { Availability: CpuPowerLimitAvailability.AccessDenied } =>
            AppStrings.Text("CpuPowerLimitAccessDenied"),
        { Availability: CpuPowerLimitAvailability.AmdDriverMissing } =>
            AppStrings.Text("CpuPowerLimitAmdDriverMissing"),
        null => "--",
        _ => AppStrings.Text("CpuPowerLimitUnavailable"),
    };

    public string DetailText
    {
        get
        {
            if (Xtu.MissingBackend) return AppStrings.Text("CpuXtuUnavailable") + " " + _report?.Detail;
            if (_report is { Availability: CpuPowerLimitAvailability.PawnIoMissing, CanInstallXtu: true })
                return string.Empty;
            if (_report is not { Availability: CpuPowerLimitAvailability.Available } report)
            {
                return _report?.Detail ?? AppStrings.Text("CpuPowerLimitChecking");
            }

            var parts = new List<string>
            {
                report.Xtu is { } state ? IntelXtuEditor.Describe(state) :
                    AppStrings.FormatText("CpuPowerLimitCeiling", report.MaximumWatts),
            };
            if (report.BladeProductId != 0 && report.Xtu is null)
                parts.Add(report.Detail ?? "PawnIO · Intel RAPL");
            if (!report.SupportsSeparateLimits)
            {
                parts.Add(AppStrings.Text("CpuPowerLimitSinglePpt"));
            }

            if (_hasHigherOverride())
            {
                parts.Add(AppStrings.Text("CpuPowerLimitProfileOverridePriority"));
            }

            return string.Join(" · ", parts);
        }
    }

    public string StatusText => _device?.StatusText is { Length: > 0 } status ? status : _statusText;

    public Visibility AmdInstallVisibility => _device?.AmdInstallVisibility ?? Visibility.Collapsed;

    public Visibility PawnIoInstallVisibility =>
        _report?.Availability == CpuPowerLimitAvailability.PawnIoMissing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanInstallPawnIo =>
        !_saving && _device?.CanInstallPawnIo == true;
    public Task InstallPawnIoAsync(CancellationToken cancellationToken) =>
        _device?.InstallPawnIoAsync(cancellationToken) ?? Task.CompletedTask;

    internal void AttachDevice(CpuPowerLimitWorkspace device)
    {
        _device = device;
        AttachReportSource(() => device.CurrentReport);
        device.PropertyChanged += (_, args) =>
        {
            if (string.IsNullOrEmpty(args.PropertyName)) ReportChanged();
            else if (args.PropertyName is nameof(StatusText) or nameof(CanInstallXtu) or nameof(CanInstallAmd) or nameof(CanInstallPawnIo))
                OnPropertyChanged(args.PropertyName);
        };
    }

    public void AttachReportSource(Func<CpuPowerLimitReport?> getReport)
    {
        _getReport = getReport;
        ReportChanged();
    }

    public void ReportChanged()
    {
        _report = _getReport();
        Refresh();
    }

    public void Refresh()
    {
        var intent = _getTarget() is { } target ? CpuPowerLimitProfile.Read(target) : null;
        Xtu = new(_report, intent?.Xtu);
        IsAuto = intent?.IsAuto ?? true;
        if (intent is { IsAuto: false } configured)
        {
            Pl1Watts = configured.Pl1Watts;
            Pl2Watts = configured.Pl2Watts;
        }
        else if (_report is { Availability: CpuPowerLimitAvailability.Available } report)
        {
            Pl1Watts = report.Pl1Watts;
            Pl2Watts = report.Pl2Watts;
        }

        if (_report is { Availability: CpuPowerLimitAvailability.Available, SupportsSeparateLimits: false } && !Xtu.MissingBackend)
        {
            Pl2Watts = Pl1Watts;
        }

        _statusText = _isCurrent()
            ? AppStrings.Text("CpuPowerLimitProfileActive")
            : string.Empty;
        NotifyStateChanged();
    }

    [ProfileSetting("blade.cpu-power-limit", DeviceCategory.Laptop, powerScoped: true)]
    public async Task ApplyCpuPowerLimitAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApply || _getTarget() is not { } target)
        {
            return;
        }

        var previous = CpuPowerLimitProfile.Read(target);
        _saving = true;
        NotifyStateChanged();
        try
        {
            var requested = Xtu.Intent(IsAuto, Pl1Watts, Pl2Watts);
            if (!requested.IsAuto && _report?.Xtu is not null)
                CpuPowerLimitApplication.Validate(_report, requested);
            if (_isCurrent() && !_hasHigherOverride())
            {
                var mode = _getPerformanceMode();
                var result = _device is { } device
                    ? await device.ApplyIntentAsync(requested, mode, cancellationToken)
                    : await CpuPowerLimitApplication.ApplyAsync(_report?.BladeProductId ?? 0,
                        mode, requested, cancellationToken);
                CpuPowerLimitProfile.Write(target, requested);
                if (!await SaveOrRollbackAsync(target, previous, result.Previous, cancellationToken))
                {
                    return;
                }

                _report = result.Applied;
                _device?.AcceptAppliedReport(result.Applied);
            }
            else
            {
                CpuPowerLimitProfile.Write(target, requested);
                if (!await SaveOrRollbackAsync(target, previous, null, cancellationToken))
                {
                    return;
                }
            }

            _refreshProfile();
            _statusText = _isCurrent()
                ? _hasHigherOverride()
                    ? AppStrings.Text("CpuPowerLimitProfileOverridePriority")
                    : AppStrings.Text("CpuPowerLimitProfileSaved")
                : AppStrings.Text("CpuPowerLimitProfileInactive");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or InvalidDataException or IOException or
                UnauthorizedAccessException or NotSupportedException or ArgumentOutOfRangeException)
        {
            _statusText = exception.Message;
        }
        finally
        {
            _saving = false;
            NotifyStateChanged();
        }
    }

    private async Task<bool> SaveOrRollbackAsync(
        BladeProfileSettings target,
        CpuPowerLimitProfileIntent? previous,
        CpuPowerLimitReport? previousReport,
        CancellationToken cancellationToken)
    {
        try
        {
            if (await _saveProfileAsync(cancellationToken))
            {
                return true;
            }
        }
        catch (Exception exception)
        {
            _statusText = exception.Message;
        }

        CpuPowerLimitProfile.Restore(target, previous);
        if (previousReport is { } report)
        {
            await CpuPowerLimitApplication.RestoreReportBestEffortAsync(
                report,
                cancellationToken);
        }

        var errorText = string.IsNullOrWhiteSpace(_statusText) ||
            StringComparer.Ordinal.Equals(_statusText, AppStrings.Text("CpuPowerLimitProfileActive"))
                ? AppStrings.Text("CpuPowerLimitUnavailable")
                : _statusText;
        _refreshProfile();
        _statusText = errorText;
        return false;
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private void NotifyStateChanged() => OnPropertyChanged(string.Empty);
}
