using Microsoft.UI.Xaml;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// CPU package wall editor. Numeric input is only intent; the hardware is
/// written from <see cref="ApplyCpuPowerLimitAsync"/> after an explicit Apply.
/// </summary>
public sealed class CpuPowerLimitWorkspace : INotifyPropertyChanged, ICpuPowerLimitEditorTarget
{
    private CpuPowerLimitReport? _cpuPowerLimitReport;
    private double _pl1Watts;
    private double _pl2Watts;
    private bool _isAuto = true;
    private readonly Func<bool> _isBusy;
    private readonly Func<ushort> _getProductId;
    private bool _installing;
    private Task<RazerDriverInstallResult>? _driverInstallation;
    private ushort _driverInstallProductId;
    private ComponentKind _installationKind;
    private event Action<RazerDriverInstallProgress>? DriverInstallProgress;
    private string _installStatus = string.Empty;
    private Task _refresh = Task.CompletedTask;
    private (ushort ProductId, BladePerformanceMode? Mode, bool Capture) _requestedRead;
    private int _refreshVersion;
    private readonly Func<BladePerformanceMode?> _getPerformanceMode;
    private readonly Func<string, Func<Task>, CancellationToken, Action?, Task> _runOperation;
    private readonly Func<BladeProfileSettings> _getProfileSettings;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly BladeWorkspace _blade;

    internal CpuPowerLimitWorkspace(BladeWorkspace blade, Func<bool> isBusy,
        Func<string, Func<Task>, CancellationToken, Action?, Task> runOperation,
        Func<CancellationToken, Task<bool>> saveProfileAsync, bool liteMode)
    {
        _blade = blade;
        _isBusy = isBusy;
        _getProductId = () => blade.BladeProductId;
        _getPerformanceMode = () => blade.ConfirmedPerformanceMode;
        _runOperation = runOperation;
        _getProfileSettings = () => blade.EditablePlatformProfile;
        _saveProfileAsync = saveProfileAsync;
        if (liteMode) return;
        blade.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(BladeWorkspace.BladeProductId))
            {
                _cpuPowerLimitReport = null;
                _installStatus = string.Empty;
                Xtu = new();
                NotifyStateChanged();
                if (IntelXtuPlatform.For(_getProductId()) is not null || _getPerformanceMode() is not null)
                    _ = RefreshCpuPowerLimitSafelyAsync();
            }
            else if (args.PropertyName is null or nameof(BladeWorkspace.PerformanceModeIndex))
                NotifyModeChanged();
        };
        // The EC restores its own limits on a mode switch.
        blade.PerformanceModeChangedByUser += mode => { _ = ReplayCpuPowerLimitAsync(); };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public double Pl1Watts
    {
        get => IsAuto && _cpuPowerLimitReport is { Availability: CpuPowerLimitAvailability.Available } report
            ? report.Pl1Watts : _pl1Watts;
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
        get => IsAuto && _cpuPowerLimitReport is { Availability: CpuPowerLimitAvailability.Available } report
            ? report.Pl2Watts : _pl2Watts;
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

    public string ReadbackText => _cpuPowerLimitReport switch
    {
        null => "--",
        { Availability: CpuPowerLimitAvailability.Available } report =>
            AppStrings.FormatText("CpuPowerLimitValue", report.Pl1Watts, report.Pl2Watts) +
            VoltageOffsetSuffix(report.VoltageOffsetMillivolts),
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
        _ => AppStrings.Text("CpuPowerLimitUnavailable"),
    };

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

            if (Xtu.MissingBackend) return AppStrings.Text("CpuXtuUnavailable") + " " + report.Detail;
            if (report is { Availability: CpuPowerLimitAvailability.PawnIoMissing, CanInstallXtu: true })
                return string.Empty;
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
                report.Xtu is { } state ? IntelXtuEditor.Describe(state) :
                    AppStrings.FormatText("CpuPowerLimitCeiling", report.MaximumWatts),
            };
            if (report.BladeProductId != 0 && report.Xtu is null)
                parts.Add(report.Detail ?? "PawnIO · Intel RAPL");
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

    public string StatusText => _installStatus;
    internal bool IsInstalling => _installing;
    public IntelXtuEditor Xtu { get; private set; } = new();
    public Visibility XtuInstallVisibility => _cpuPowerLimitReport?.CanInstallXtu == true
        ? Visibility.Visible : Visibility.Collapsed;
    public bool CanInstallXtu => !_isBusy() && !_installing && _cpuPowerLimitReport?.CanInstallXtu == true;
    public bool CanInstallAmd => !_isBusy() && !_installing &&
        _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.AmdDriverMissing &&
        RazerAmdOverClockInstaller.Package(_getProductId()) is not null;

    public async Task InstallXtuAsync(CancellationToken cancellationToken)
    {
        if (!CanInstallXtu || _cpuPowerLimitReport?.BladeProductId != _getProductId()) return;
        try { await InstallXtuComponentsAsync(_getProductId(), null, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async Task InstallAmdAsync(CancellationToken cancellationToken)
    {
        if (!CanInstallAmd) return;
        try { await InstallAmdComponentsAsync(_getProductId(), null, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    public async Task InstallPawnIoAsync(CancellationToken cancellationToken)
    {
        if (!CanInstallPawnIo) return;
        try { await InstallPawnIoComponentsAsync(_getProductId(), null, cancellationToken); }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }

    internal Task<RazerDriverInstallResult> InstallXtuComponentsAsync(ushort productId,
        IProgress<RazerDriverInstallProgress>? observer, CancellationToken token) =>
        InstallComponentsAsync(productId, ComponentKind.Xtu, observer, token);

    internal Task<RazerDriverInstallResult> InstallAmdComponentsAsync(ushort productId,
        IProgress<RazerDriverInstallProgress>? observer, CancellationToken token) =>
        InstallComponentsAsync(productId, ComponentKind.Amd, observer, token);

    internal Task<RazerDriverInstallResult> InstallPawnIoComponentsAsync(ushort productId,
        IProgress<RazerDriverInstallProgress>? observer, CancellationToken token) =>
        InstallComponentsAsync(productId, ComponentKind.PawnIo, observer, token);

    private async Task<RazerDriverInstallResult> InstallComponentsAsync(ushort productId, ComponentKind kind,
        IProgress<RazerDriverInstallProgress>? observer, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (productId != _getProductId() || _installing &&
            (productId != _driverInstallProductId || kind != _installationKind))
            return new(false, RazerDriverInstallFailure.InvalidPackage);
        if (!_installing)
        {
            _driverInstallProductId = productId;
            _installationKind = kind;
            _driverInstallation = InstallComponentsCoreAsync(productId, kind);
        }
        Action<RazerDriverInstallProgress>? report = observer is null ? null : observer.Report;
        DriverInstallProgress += report;
        try { return await _driverInstallation!.WaitAsync(token); }
        finally { DriverInstallProgress -= report; }
    }

    private async Task<RazerDriverInstallResult> InstallComponentsCoreAsync(ushort productId, ComponentKind kind)
    {
        _installing = true;
        _installStatus = AppStrings.Text("RazerDriverChecking");
        // Publish the shared task before notifications can synchronously re-enter.
        await Task.Yield();
        var operation = _driverInstallation;
        NotifyStateChanged();
        try
        {
            var progress = new Progress<RazerDriverInstallProgress>(p =>
            {
                if (!_installing || !ReferenceEquals(operation, _driverInstallation)) return;
                if (_getProductId() == productId)
                {
                    _installStatus = AppStrings.FormatText(p.Stage == RazerDriverInstallStage.Downloading
                        ? "RazerDriverDownloading" : "RazerDriverInstalling", p.PackageName);
                    OnPropertyChanged(nameof(StatusText));
                }
                DriverInstallProgress?.Invoke(p);
            });
            // Observers may leave; only the owner controls the installation lifetime.
            var result = await Task.Run(() => kind switch
            {
                ComponentKind.Amd => RazerAmdOverClockInstaller.InstallAsync(productId, progress, CancellationToken.None),
                ComponentKind.PawnIo => PawnIoInstaller.InstallAsync(productId, progress, CancellationToken.None),
                _ => RazerIntelXtuInstaller.InstallAsync(productId, progress, CancellationToken.None),
            });
            if (_getProductId() == productId)
                _installStatus = !result.Success ? RazerDriverWorkspace.DescribeFailure(result) :
                    result.RequiresRestart ? AppStrings.Text("RazerDriverRestartRequired") : string.Empty;
            return result;
        }
        catch (OperationCanceledException)
        {
            if (_getProductId() == productId) _installStatus = AppStrings.Text("RazerDriverInstallTimeout");
            return new(false, RazerDriverInstallFailure.Timeout);
        }
        catch (Exception error)
        {
            if (_getProductId() == productId) _installStatus = AppStrings.FormatText("RazerDriverInstallFailed", error.Message);
            return new(false, RazerDriverInstallFailure.StartFailed, Error: error.Message);
        }
        finally
        {
            await RefreshCpuPowerLimitSafelyAsync();
            _installing = false;
            NotifyStateChanged();
        }
    }

    public Visibility AmdInstallVisibility =>
        _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.AmdDriverMissing &&
        RazerAmdOverClockInstaller.Package(_getProductId()) is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility PawnIoInstallVisibility =>
        _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.PawnIoMissing
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool CanInstallPawnIo =>
        !_isBusy() && !_installing && PawnIoInstaller.Supports(_getProductId()) &&
        (!PawnIoInstaller.IsInstalled || _cpuPowerLimitReport?.Availability == CpuPowerLimitAvailability.PawnIoMissing);

    public bool CanSetCpuPowerLimit =>
        !_isBusy() && !_installing && !Xtu.MissingBackend &&
        CpuPowerLimit.SupportsPerformanceMode(_getPerformanceMode()) &&
        _cpuPowerLimitReport is
        {
            Availability: CpuPowerLimitAvailability.Available,
            IsLocked: false,
        };

    public bool CanEditNumbers => CanSetCpuPowerLimit && !IsAuto;

    public bool CanEditPl2 =>
        CanEditNumbers && _cpuPowerLimitReport?.SupportsSeparateLimits == true &&
        _cpuPowerLimitReport.Xtu?.CanSetPl2 != false;

    public bool CanApply => CanSetCpuPowerLimit;

    public double MinimumWatts =>
        _cpuPowerLimitReport?.MinimumWatts ?? CpuPowerLimit.MinimumWatts;

    public double MaximumWatts => IsAuto ? CpuPowerLimit.MaximumRestoreWatts :
        _cpuPowerLimitReport?.ManualPl2Maximum() ?? CpuPowerLimit.MaximumWatts;
    public double MaximumPl1Watts => IsAuto ? CpuPowerLimit.MaximumRestoreWatts :
        _cpuPowerLimitReport?.ManualPl1Maximum() ?? CpuPowerLimit.MaximumWatts;
    public double MinimumPl2Watts => _cpuPowerLimitReport?.Xtu is { } x ? (double)x.MinPl2 : MinimumWatts;

    public double StepWatts =>
        _cpuPowerLimitReport?.StepWatts is > 0 and var step ? step : 0.1;

    public CpuPowerLimitReport? CurrentReport => _cpuPowerLimitReport;

    // Device discovery and mode notifications can arrive together. Keep only the
    // latest pending read outside the hardware gate so profile writes get a turn.
    internal async Task RefreshCpuPowerLimitSafelyAsync()
    {
        try
        {
            var next = (_getProductId(), _getPerformanceMode(),
                CpuPowerLimitProfile.Read(_getProfileSettings()) is null or { IsAuto: true });
            if (next != _requestedRead) _refreshVersion++;
            _requestedRead = next;
            if (_refresh.IsCompleted) _refresh = RefreshCpuPowerLimitAsync();
            await _refresh;
        }
        catch (Exception exception)
        {
            PublishCpuPowerLimit(CpuPowerLimitReport.Unavailable(CpuPowerLimitAvailability.Failed, exception.Message));
        }
    }

    private async Task RefreshCpuPowerLimitAsync()
    {
        while (true)
        {
            var version = _refreshVersion;
            var request = _requestedRead;
            CpuPowerLimitReport report;
            try
            {
                report = await CpuPowerLimitApplication.ReadAsync(request.ProductId, request.Mode, request.Capture);
            }
            catch (Exception exception)
            {
                report = CpuPowerLimitReport.Unavailable(CpuPowerLimitAvailability.Failed, exception.Message);
            }

            if (version != _refreshVersion) continue;
            if (request.ProductId == _getProductId() && request.Mode == _getPerformanceMode())
                PublishCpuPowerLimit(report);
            return;
        }
    }

    [ProfileSetting("blade.cpu-power-limit", DeviceCategory.Laptop, powerScoped: true)]
    public async Task ApplyCpuPowerLimitAsync(CancellationToken cancellationToken = default)
    {
        var mode = _getPerformanceMode();
        if (!CanApply)
        {
            return;
        }

        var target = _getProfileSettings();
        var previousIntent = CpuPowerLimitProfile.Read(target);
        var previousReport = _cpuPowerLimitReport;
        var productId = _getProductId();
        var editor = Xtu;
        var (auto, pl1, pl2) = (IsAuto, Pl1Watts, Pl2Watts);
        await _runOperation(
            AppStrings.Text("CpuPowerLimitTitle"),
            async () =>
            {
                if (mode != _getPerformanceMode() || productId != _getProductId())
                {
                    throw new InvalidOperationException(
                        AppStrings.Text("CpuPowerLimitUnavailable"));
                }

                var requested = editor.Intent(auto, pl1, pl2);
                var result = await ApplyIntentAsync(requested, mode, cancellationToken);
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
    /// resumes. Auto retains the EC's new wall and restores only XTU extras.
    /// </summary>
    internal async Task ReplayCpuPowerLimitAsync(
        CancellationToken cancellationToken = default)
    {
        var intent = CpuPowerLimitProfile.Read(_blade.EffectiveCpuPowerProfile);
        var mode = _getPerformanceMode();
        var productId = _getProductId();
        if (intent is null || !CpuPowerLimit.SupportsPerformanceMode(mode))
        {
            return;
        }

        try
        {
            var result = await _blade.ApplyCpuPowerIntentAsync(intent.Value, mode, cancellationToken,
                replay: true, firmwareReset: true);
            if (mode == _getPerformanceMode() && productId == _getProductId())
            {
                PublishCpuPowerLimit(result.Applied);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            LocalDiagnosticLog.Default.TryWrite("cpu-power", $"replay pid={productId:X4} mode={mode}: {error.Message}");
        }
    }

    internal Task<CpuPowerLimitApplyResult> ApplyIntentAsync(CpuPowerLimitProfileIntent intent,
        BladePerformanceMode? mode, CancellationToken token) => _blade.ApplyCpuPowerIntentAsync(intent, mode, token);

    internal void AcceptAppliedReport(CpuPowerLimitReport report) => PublishCpuPowerLimit(report);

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
        Xtu = new(report, intent?.Xtu);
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
        OnPropertyChanged(nameof(CanInstallXtu));
        OnPropertyChanged(nameof(CanInstallAmd));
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
