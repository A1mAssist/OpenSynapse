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
        get => _pl1Watts;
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
        get => _pl2Watts;
        set => SetField(ref _pl2Watts, value);
    }

    public bool IsAuto
    {
        get => _isAuto;
        set
        {
            if (!SetField(ref _isAuto, value)) return;
            OnPropertyChanged(nameof(CanEditNumbers));
            OnPropertyChanged(nameof(CanEditPl2));
        }
    }

    public bool CanEditNumbers => !_saving && _getTarget() is not null && !IsAuto;

    public bool CanEditPl2 =>
        CanEditNumbers && _report?.SupportsSeparateLimits != false;

    public bool CanApply =>
        !_saving &&
        _getTarget() is not null &&
        (!_isCurrent() || _report is { Availability: CpuPowerLimitAvailability.Available });

    public double MinimumWatts =>
        _report?.MinimumWatts ?? CpuPowerLimit.MinimumWatts;

    public double MaximumWatts =>
        _report?.MaximumWatts ?? CpuPowerLimit.MaximumWatts;

    public double StepWatts =>
        _report?.StepWatts is > 0 and var step ? step : 0.1;

    public string ReadbackText => _report switch
    {
        { Availability: CpuPowerLimitAvailability.Available } report when _isCurrent() =>
            AppStrings.FormatText("CpuPowerLimitValue", report.Pl1Watts, report.Pl2Watts),
        { Availability: CpuPowerLimitAvailability.Available } =>
            AppStrings.Text("CpuPowerLimitProfileInactive"),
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
            if (_report is not { Availability: CpuPowerLimitAvailability.Available } report)
            {
                return _report?.Detail ?? AppStrings.Text("CpuPowerLimitChecking");
            }

            var parts = new List<string>
            {
                AppStrings.FormatText("CpuPowerLimitCeiling", report.MaximumWatts),
            };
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

    public string StatusText => _statusText;

    public Visibility AmdDownloadVisibility =>
        _report?.Availability == CpuPowerLimitAvailability.AmdDriverMissing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PawnIoInstallVisibility =>
        _report?.Availability == CpuPowerLimitAvailability.PawnIoMissing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanInstallPawnIo =>
        !_saving && _report?.Availability == CpuPowerLimitAvailability.PawnIoMissing;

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

        if (_report?.SupportsSeparateLimits == false)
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
        if (_saving || _getTarget() is not { } target)
        {
            return;
        }

        var previous = CpuPowerLimitProfile.Read(target);
        var requested = IsAuto
            ? new CpuPowerLimitProfileIntent(true, 0, 0)
            : new CpuPowerLimitProfileIntent(false, Pl1Watts, Pl2Watts);
        _saving = true;
        NotifyStateChanged();
        try
        {
            if (_isCurrent() && !_hasHigherOverride())
            {
                var mode = _getPerformanceMode();
                var result = await CpuPowerLimitApplication.ApplyAsync(
                    mode,
                    requested,
                    cancellationToken);
                CpuPowerLimitProfile.Write(target, requested);
                if (!await SaveOrRollbackAsync(target, previous, result.Previous, cancellationToken))
                {
                    return;
                }

                _report = result.Applied;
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
        catch (Exception exception) when (
            exception is InvalidDataException or IOException or UnauthorizedAccessException)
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
