using Microsoft.UI.Xaml;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// CPU package wall editor. Numeric input is only intent; the hardware is
/// written from <see cref="ApplyCpuPowerLimitAsync"/> after an explicit Apply.
/// </summary>
public sealed class CpuPowerLimitWorkspace : INotifyPropertyChanged, ICpuPowerLimitEditorTarget
{
    /// <summary>The component Razer ships with Synapse for AMD PPT control.</summary>
    internal const string AmdOverClockDownloadUri =
        "https://app-assets.razer.com/files/synapse/devices/common/blades/RazerAMDOverClockSetup-v1.0.4.0.exe";

    internal const string PawnIoDownloadUri =
        "https://github.com/namazso/PawnIo.Setup/releases/latest";

    private CpuPowerLimitReport? _cpuPowerLimitReport;
    private double _pl1Watts;
    private double _pl2Watts;
    private bool _isAuto = true;
    private readonly Func<bool> _isBusy;
    private readonly Func<BladePerformanceMode?> _getPerformanceMode;
    private readonly Func<string, Func<Task>, CancellationToken, Action?, Task> _runOperation;
    private readonly Func<BladeProfileSettings> _getProfileSettings;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;

    internal CpuPowerLimitWorkspace(Func<bool> isBusy,
        Func<BladePerformanceMode?> getPerformanceMode,
        Func<string, Func<Task>, CancellationToken, Action?, Task> runOperation,
        Func<BladeProfileSettings> getProfileSettings,
        Func<CancellationToken, Task<bool>> saveProfileAsync)
    {
        _isBusy = isBusy;
        _getPerformanceMode = getPerformanceMode;
        _runOperation = runOperation;
        _getProfileSettings = getProfileSettings;
        _saveProfileAsync = saveProfileAsync;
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

            if (_cpuPowerLimitReport?.SupportsSeparateLimits == false)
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
            if (!SetField(ref _isAuto, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanEditNumbers));
            OnPropertyChanged(nameof(CanEditPl2));
        }
    }

    public string ReadbackText => _cpuPowerLimitReport switch
    {
        null => "--",
        { Availability: CpuPowerLimitAvailability.Available } report =>
            AppStrings.FormatText("CpuPowerLimitValue", report.Pl1Watts, report.Pl2Watts) +
            VoltageOffsetSuffix(report.VoltageOffsetMillivolts),
        { Availability: CpuPowerLimitAvailability.PawnIoMissing } =>
            AppStrings.Text("CpuPowerLimitPawnIoMissing"),
        { Availability: CpuPowerLimitAvailability.ModuleMissing } =>
            AppStrings.Text("CpuPowerLimitModuleMissing"),
        { Availability: CpuPowerLimitAvailability.AccessDenied } =>
            AppStrings.Text("CpuPowerLimitAccessDenied"),
        { Availability: CpuPowerLimitAvailability.AmdDriverMissing } =>
            AppStrings.Text("CpuPowerLimitAmdDriverMissing"),
        _ => AppStrings.Text("CpuPowerLimitUnavailable"),
    };

    // Numeric plus unit reads the same in every locale we ship, so it stays out of the
    // nine resource files until a write path exists and the wording matters.
    private static string VoltageOffsetSuffix(int? millivolts) =>
        millivolts is { } value
            ? $" · {(value >= 0 ? "+" : "-")}{Math.Abs(value)} mV"
            : string.Empty;

    public string DetailText
    {
        get
        {
            if (_cpuPowerLimitReport is not { } report)
            {
                return AppStrings.Text("CpuPowerLimitChecking");
            }

            if (report.IsLocked)
            {
                return AppStrings.Text("CpuPowerLimitLocked");
            }

            if (report.Availability != CpuPowerLimitAvailability.Available)
            {
                return report.Detail ?? string.Empty;
            }

            var parts = new List<string>
            {
                AppStrings.FormatText("CpuPowerLimitCeiling", report.MaximumWatts),
            };
            if (!report.SupportsSeparateLimits)
            {
                parts.Add(AppStrings.Text("CpuPowerLimitSinglePpt"));
            }

            if (report.UsesDirectSmu)
            {
                parts.Add(AppStrings.Text("CpuPowerLimitDirectSmu"));
            }

            return string.Join(" · ", parts);
        }
    }

    public string StatusText => string.Empty;

    public Visibility AmdDownloadVisibility =>
        _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.AmdDriverMissing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PawnIoInstallVisibility =>
        _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.PawnIoMissing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanInstallPawnIo =>
        !_isBusy() && _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.PawnIoMissing;

    public bool CanSetCpuPowerLimit =>
        !_isBusy() &&
        CpuPowerLimit.SupportsPerformanceMode(_getPerformanceMode()) &&
        _cpuPowerLimitReport is
        {
            Availability: CpuPowerLimitAvailability.Available,
            IsLocked: false,
        };

    public bool CanEditNumbers => CanSetCpuPowerLimit && !IsAuto;

    public bool CanEditPl2 =>
        CanEditNumbers && _cpuPowerLimitReport?.SupportsSeparateLimits == true;

    public bool CanApply => CanSetCpuPowerLimit;

    public double MinimumWatts =>
        _cpuPowerLimitReport?.MinimumWatts ?? CpuPowerLimit.MinimumWatts;

    public double MaximumWatts =>
        _cpuPowerLimitReport?.MaximumWatts ?? CpuPowerLimit.MaximumWatts;

    public double StepWatts =>
        _cpuPowerLimitReport?.StepWatts is > 0 and var step ? step : 0.1;

    public CpuPowerLimitReport? CurrentReport => _cpuPowerLimitReport;

    private async Task RefreshCpuPowerLimitAsync(CancellationToken cancellationToken = default)
    {
        var mode = _getPerformanceMode();
        var configured = CpuPowerLimitProfile.Read(_getProfileSettings());
        CpuPowerLimitReport report;
        try
        {
            report = await CpuPowerLimitApplication.ReadAsync(
                mode,
                captureBaseline: configured is null or { IsAuto: true },
                cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception)
        {
            report = CpuPowerLimitReport.Unavailable(
                CpuPowerLimitAvailability.Failed,
                exception.Message);
        }

        if (mode == _getPerformanceMode())
        {
            PublishCpuPowerLimit(report);
        }
    }

    /// <summary>Startup path: a failed read must explain itself, not fault the window.</summary>
    internal async Task RefreshCpuPowerLimitSafelyAsync()
    {
        try
        {
            await RefreshCpuPowerLimitAsync();
        }
        catch (Exception exception)
        {
            PublishCpuPowerLimit(CpuPowerLimitReport.Unavailable(
                CpuPowerLimitAvailability.Failed,
                exception.Message));
        }
    }

    [ProfileSetting("blade.cpu-power-limit", DeviceCategory.Laptop, powerScoped: true)]
    public async Task ApplyCpuPowerLimitAsync(CancellationToken cancellationToken = default)
    {
        var mode = _getPerformanceMode();
        if (!CpuPowerLimit.SupportsPerformanceMode(mode) ||
            _cpuPowerLimitReport is not
            {
                Availability: CpuPowerLimitAvailability.Available,
                IsLocked: false,
            })
        {
            return;
        }

        var target = _getProfileSettings();
        var previousIntent = CpuPowerLimitProfile.Read(target);
        var previousReport = _cpuPowerLimitReport;
        var requested = IsAuto
            ? new CpuPowerLimitProfileIntent(true, 0, 0)
            : new CpuPowerLimitProfileIntent(false, Pl1Watts, Pl2Watts);
        await _runOperation(
            AppStrings.Text("CpuPowerLimitTitle"),
            async () =>
            {
                if (mode != _getPerformanceMode())
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("CpuPowerLimitUnavailable"));
                }

                var result = await CpuPowerLimitApplication.ApplyAsync(
                    mode,
                    requested,
                    cancellationToken);
                CpuPowerLimitProfile.Write(target, requested);
                try
                {
                    if (!await _saveProfileAsync(cancellationToken))
                    {
                        throw new InvalidOperationException(
                            AppStrings.Text("CpuPowerLimitUnavailable"));
                    }
                }
                catch
                {
                    CpuPowerLimitProfile.Restore(target, previousIntent);
                    await CpuPowerLimitApplication.RestoreReportBestEffortAsync(
                        result.Previous,
                        cancellationToken);
                    throw;
                }

                PublishCpuPowerLimit(result.Applied);
            },
            cancellationToken,
            () => PublishEditorState(previousIntent, previousReport));

        // The report is published while RunDeviceOperationAsync still holds IsBusy, so the
        // editor would stay disabled. Re-raise the derived flags now that it has cleared.
        NotifyBusyChanged();
    }

    /// <summary>
    /// Firmware resets the wall when the performance preset changes or the machine
    /// resumes. Reapply the profile intent, or restore that mode's saved wall for Auto.
    /// </summary>
    internal async Task ReplayCpuPowerLimitAsync(
        CancellationToken cancellationToken = default)
    {
        var intent = CpuPowerLimitProfile.Read(_getProfileSettings());
        var mode = _getPerformanceMode();
        if (intent is null || !CpuPowerLimit.SupportsPerformanceMode(mode))
        {
            return;
        }

        try
        {
            var result = await CpuPowerLimitApplication.ApplyAsync(
                mode,
                intent.Value,
                cancellationToken);
            if (mode == _getPerformanceMode())
            {
                PublishCpuPowerLimit(result.Applied);
            }
        }
        catch (Exception)
        {
            // A mode switch or resume must not fault the window; the detail row still explains
            // the last successful read and the next explicit Apply retries.
        }
    }

    private void PublishCpuPowerLimit(CpuPowerLimitReport report)
    {
        _cpuPowerLimitReport = report;
        var intent = CpuPowerLimitProfile.Read(_getProfileSettings());
        PublishEditorState(intent, report);
    }

    private void PublishEditorState(
        CpuPowerLimitProfileIntent? intent,
        CpuPowerLimitReport? report)
    {
        if (report?.Availability == CpuPowerLimitAvailability.Available)
        {
            IsAuto = intent?.IsAuto ?? true;
            var pl1 = intent is { IsAuto: false } configured
                ? configured.Pl1Watts
                : report.Pl1Watts;
            var pl2 = intent is { IsAuto: false } configured2
                ? configured2.Pl2Watts
                : report.Pl2Watts;
            Pl1Watts = pl1;
            Pl2Watts = report.SupportsSeparateLimits ? pl2 : pl1;
        }

        NotifyStateChanged();
    }

    internal void NotifyBusyChanged()
    {
        OnPropertyChanged(nameof(CanSetCpuPowerLimit));
        OnPropertyChanged(nameof(CanInstallPawnIo));
        OnPropertyChanged(nameof(CanEditNumbers));
        OnPropertyChanged(nameof(CanEditPl2));
        OnPropertyChanged(nameof(CanApply));
    }

    internal void NotifyModeChanged()
    {
        NotifyBusyChanged();
        if (_getPerformanceMode() is not null)
        {
            // The startup read can happen before the performance mode is known.
            _ = RefreshCpuPowerLimitSafelyAsync();
        }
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
