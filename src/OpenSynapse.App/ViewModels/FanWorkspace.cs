using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

public sealed partial class FanWorkspace : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly BladeFanCurveRuntime _bladeFanRuntime;
    private readonly DispatcherQueue? _dispatcherQueue;
    private readonly Func<ProfileDocument> _getProfile;
    private readonly Func<DeviceDescriptor, string>? _getDeviceProfileName;
    private readonly Func<BladeProfileSettings> _editablePerformanceBladeProfile;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly Action _refreshBladePerformanceEditor;
    private readonly Func<IReadOnlyList<DeviceDescriptor>> _deviceDescriptors;
    private readonly Func<PowerSourceKind> _currentPowerSource;
    private readonly Func<bool> _isSelectedPerformancePowerActive;
    private readonly Func<PowerSourceKind> _selectedPerformancePowerState;
    private readonly BladeViewModel _blade;
    private readonly Func<int> _bladePerformanceModeIndex;
    private readonly Func<bool> _canSetBladeFan;
    private readonly Action<BladePerformanceMode> _setBladePerformanceMode;
    private readonly Func<CancellationToken, Task> _disableMaxFanAsync;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly Func<string, Func<Task>, CancellationToken, Action?, Task> _runDeviceOperation;
    private readonly Action _requestDeviceRefresh;
    private readonly Func<CancellationToken, Task>? _waitForPerformanceWrites;
    private BladeFanCurveEditorViewModel? _bladeFanCurveEditor;
    private BladeFanCurve? _bladeFanCurveBaseline;
    private int _bladeFanFixedRpm = BladeFanLimits.MinimumRpm;
    private BladeFanControlMode? _pendingMode;
    private const long BladeFanUiHoldMs = 3000;
    private long _bladeFanEditVersion;
    private long _bladeFanSettledVersion;
    private long _bladeFanHoldUntil;
    private readonly LatestWriteQueue _bladeFanFixedWrites = new();
    private string _bladeFanControlFingerprint = string.Empty;
    private Task? _bladeFanControlCompletion;

    private bool IsBladeFanUiBusy =>
        Volatile.Read(ref _bladeFanEditVersion) != Volatile.Read(ref _bladeFanSettledVersion) ||
        Environment.TickCount64 < Volatile.Read(ref _bladeFanHoldUntil);

    internal FanWorkspace(
        IRazerDeviceTelemetryReader deviceTelemetryReader,
        IPerformanceMonitor performanceMonitor,
        Func<ProfileDocument> getProfile,
        Action<ProfileDocument> setProfile,
        Func<BladeProfileSettings> editablePerformanceBladeProfile,
        Func<CancellationToken, Task<bool>> saveProfileAsync,
        Action refreshBladePerformanceEditor,
        Func<IReadOnlyList<DeviceDescriptor>> deviceDescriptors,
        Func<PowerSourceKind> currentPowerSource,
        Func<bool> isSelectedPerformancePowerActive,
        Func<PowerSourceKind> selectedPerformancePowerState,
        BladeViewModel blade,
        Func<int> bladePerformanceModeIndex,
        Func<bool> canSetBladeFan,
        Action<BladePerformanceMode> setBladePerformanceMode,
        Func<CancellationToken, Task> disableMaxFanAsync,
        LocalDiagnosticLog diagnosticLog,
        Func<string, Func<Task>, CancellationToken, Action?, Task> runDeviceOperation,
        Action requestDeviceRefresh,
        Func<DeviceDescriptor, string>? getDeviceProfileName = null,
        Func<CancellationToken, Task>? waitForPerformanceWrites = null)
    {
        _bladeFanRuntime = new BladeFanCurveRuntime(deviceTelemetryReader, performanceMonitor);
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();
        _getProfile = getProfile;
        _getDeviceProfileName = getDeviceProfileName;
        _editablePerformanceBladeProfile = editablePerformanceBladeProfile;
        _saveProfileAsync = saveProfileAsync;
        _refreshBladePerformanceEditor = refreshBladePerformanceEditor;
        _deviceDescriptors = deviceDescriptors;
        _currentPowerSource = currentPowerSource;
        _isSelectedPerformancePowerActive = isSelectedPerformancePowerActive;
        _selectedPerformancePowerState = selectedPerformancePowerState;
        _blade = blade;
        _bladePerformanceModeIndex = bladePerformanceModeIndex;
        _canSetBladeFan = canSetBladeFan;
        _setBladePerformanceMode = setBladePerformanceMode;
        _disableMaxFanAsync = disableMaxFanAsync;
        _diagnosticLog = diagnosticLog;
        _runDeviceOperation = runDeviceOperation;
        _requestDeviceRefresh = requestDeviceRefresh;
        _waitForPerformanceWrites = waitForPerformanceWrites;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Draggable curve editor. Created lazily so non-Blade sessions pay nothing.</summary>
    public BladeFanCurveEditorViewModel BladeFanCurveEditor =>
        _bladeFanCurveEditor ??= CreateBladeFanCurveEditor(DefaultBladeFanCurve());

    private BladeFanCurveEditorViewModel CreateBladeFanCurveEditor(BladeFanCurve curve)
    {
        var range = CurrentBladeFanCurveRange;

        _bladeFanCurveBaseline = curve;
        return new BladeFanCurveEditorViewModel(
            curve,
            range.MinimumRpm,
            range.MaximumRpm);
    }

    /// <summary>
    /// Which of the three fan control surfaces is showing. Curve mode only exists on models
    /// with audited fan-target evidence, so the picker never offers a mode we cannot drive.
    /// This is a display of the stored profile, not an editable selection: the radio buttons
    /// each own their own commit, so picking one must never silently reinterpret the others.
    /// </summary>
    public int BladeFanControlModeIndex => IsHyperBoostFanControlLocked
        ? (int)BladeFanControlMode.Automatic
        : (_pendingMode ?? StoredBladeFanControlMode) is { } mode ? (int)mode : -1;

    /// <summary>
    /// Fixed-speed target, snapped to the protocol step so the stored value is always one
    /// the device accepts.
    /// </summary>
    public int BladeFanFixedRpm
    {
        // The field starts at the shared floor before the device is known. Clamp on
        // read so a 023A first apply cannot send 2000 RPM below its 3700 RPM floor.
        get => Math.Clamp(_bladeFanFixedRpm, BladeFanFixedMinimumRpm, BladeFanFixedMaximumRpm);
        set
        {
            if (SetField(ref _bladeFanFixedRpm, SnapBladeFanFixedRpm(value)))
            {
                OnPropertyChanged(nameof(BladeFanFixedRpmText));
                OnPropertyChanged(nameof(BladeFanFixedRpmSlider));
            }
        }
    }

    public string BladeFanFixedRpmText => $"{BladeFanFixedRpm:N0} RPM";
    public double BladeFanFixedRpmSlider
    {
        get => BladeFanFixedRpm;
        set => BladeFanFixedRpm = (int)Math.Round(value);
    }
    public int BladeFanFixedStepRpm => BladeFanLimits.StepRpm;

    public int BladeFanFixedMinimumRpm =>
        BladeModelCapabilities.FanTargetRangeFor(_blade._bladeProductId, CurrentBladePerformanceMode).MinimumRpm;

    public int BladeFanFixedMaximumRpm =>
        BladeModelCapabilities.FanTargetRangeFor(_blade._bladeProductId, CurrentBladePerformanceMode).MaximumRpm;

    public IReadOnlyList<string> BladeFanControlModeOptions =>
        _blade.SupportsFanCurve
            ? AppStrings.Texts("BladeFanModeAutomatic", "BladeFanModeFixed", "BladeFanModeCurve")
            : _blade.SupportsFixedFan
                ? AppStrings.Texts("BladeFanModeAutomatic", "BladeFanModeFixed")
                : AppStrings.Texts("BladeFanModeAutomatic");

    public bool BladeFanCurveModeSelected => BladeFanControlModeIndex == (int)BladeFanControlMode.Curve;
    public bool BladeFanFixedModeSelected => BladeFanControlModeIndex == (int)BladeFanControlMode.Fixed;
    public bool BladeFanAutomaticModeSelected => BladeFanControlModeIndex == (int)BladeFanControlMode.Automatic;

    public Visibility BladeFanFixedVisibility =>
        _blade.SupportsFixedFan && _canSetBladeFan() && !IsHyperBoostFanControlLocked
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility BladeFanFixedRpmVisibility =>
        BladeFanFixedVisibility == Visibility.Visible && BladeFanFixedModeSelected
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>Collapses the curve block on models with no audited fan-target protocol.</summary>
    public Visibility BladeFanCurveVisibility =>
        _blade.SupportsFanCurve && _canSetBladeFan() && !IsHyperBoostFanControlLocked
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>Explains why only automatic fan control is exposed under HyperBoost.</summary>
    public Visibility BladeFanHyperBoostHintVisibility =>
        IsHyperBoostFanControlLocked && _canSetBladeFan() ? Visibility.Visible : Visibility.Collapsed;

    public bool CanApplyBladeFanCurve => !IsHyperBoostFanControlLocked;

    /// <summary>The editor itself only shows while curve mode is the selected control.</summary>
    public Visibility BladeFanCurvePanelVisibility =>
        BladeFanCurveVisibility == Visibility.Visible && BladeFanCurveModeSelected
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>True once a curve is applied, so the card can say so instead of showing defaults.</summary>
    public bool BladeFanCurveActive =>
        !IsHyperBoostFanControlLocked && StoredBladeFanControlMode == BladeFanControlMode.Curve;

    public IReadOnlyList<string> BladeFanCurveModeOptions =>
        AppStrings.Texts(
            "BladeFanCurveModeCpu",
            "BladeFanCurveModeGpu",
            "BladeFanCurveModeBoth",
            "BladeFanCurveModeIndependent");

    public int BladeFanCurveModeIndex
    {
        get => (int)BladeFanCurveEditor.TemperatureMode;
        set
        {
            if (!Enum.IsDefined(typeof(BladeFanCurveTemperatureMode), value))
            {
                return;
            }

            BladeFanCurveEditor.TemperatureMode = (BladeFanCurveTemperatureMode)value;
            OnPropertyChanged();
        }
    }

    private BladeFanControlMode? StoredBladeFanControlMode =>
        IsBladeFanUiBusy
            ? EditableFanProfile().ResolvedFanControlMode ?? _pendingMode ?? BladeFanControlMode.Automatic
            : _blade._bladeTelemetryFanMode switch
        {
            // The device is authoritative. A stale profile must not show Manual while
            // the firmware is running the fans automatically (or the reverse).
            BladeFanMode.Automatic => BladeFanControlMode.Automatic,
            BladeFanMode.Manual => EditableFanProfile().ResolvedFanControlMode ==
                BladeFanControlMode.Curve
                ? BladeFanControlMode.Curve
                : BladeFanControlMode.Fixed,
            _ when _blade._bladeTelemetryFanModeRaw.HasValue => null,
            _ => EditableFanProfile().ResolvedFanControlMode ??
                BladeFanControlMode.Automatic,
        };

    /// <summary>
    /// HyperBoost's EC preset drives the fans automatically; fixed speeds and manual
    /// curves are unavailable while it is active. The stored profile is kept so leaving
    /// HyperBoost can restore the user's previous fan setting.
    /// </summary>
    private bool IsHyperBoostFanControlLocked =>
        BladeModelCapabilities.RequiresAutomaticFanControl(
            _blade._bladeProductId, CurrentBladePerformanceMode);

    /// <summary>
    /// Synapse publishes a separate fixed-speed range per performance mode, so the slider
    /// follows the mode the device is currently in instead of one model-wide range.
    /// </summary>
    private BladePerformanceMode CurrentBladePerformanceMode
    {
        get
        {
            var modes = _blade.PerformanceModes;
            var index = _bladePerformanceModeIndex();
            return index >= 0 && index < modes.Count ? modes[index] : BladePerformanceMode.Balanced;
        }
    }

    public async Task ApplyBladeFixedFanAsync(
        BladeFanMode mode,
        int? targetRpm,
        CancellationToken cancellationToken = default) =>
        await ApplyBladeFanFixedAsync(mode, targetRpm, cancellationToken);

    public Task ApplyBladeFanCurveAsync(
        BladeFanCurve curve,
        CancellationToken cancellationToken = default) => ApplyBladeFanCurveCoreAsync(
            () => curve ?? throw new ArgumentNullException(nameof(curve)), cancellationToken);

    private async Task ApplyBladeFanCurveCoreAsync(Func<BladeFanCurve> createCurve, CancellationToken cancellationToken)
    {
        if (_waitForPerformanceWrites is not null)
        {
            await _waitForPerformanceWrites(cancellationToken);
        }
        await _runDeviceOperation(AppStrings.Text("Text_0982EC10"), async () =>
        {
            if (IsHyperBoostFanControlLocked)
            {
                throw new InvalidOperationException(
                    AppStrings.Text("BladeFanUnavailableInHyperBoost"));
            }

            BladeFanCurve curve;
            try { curve = ClampBladeFanCurve(createCurve()); }
            catch (ArgumentException exception) { throw new InvalidOperationException(exception.Message, exception); }
            // The curve lives in the same card as Max Fan, so it follows the performance
            // power profile. Writing the global slot would drop a per-power-source curve.
            var document = _getProfile();
            var profileName = FanProfileName();
            var power = _selectedPerformancePowerState();
            var target = EditableFanProfile();
            var edit = new BladeFanProfileEdit(target);
            await DisableMaxFanForManualControlAsync(target, cancellationToken);
            target.FanControlMode = BladeFanControlMode.Curve;
            target.FanCurve = BladeFanCurveProfile.FromCurve(curve);
            target.FanMode = (byte)BladeFanMode.Manual;
            target.FanTargetRpm = null;

            var blade = _deviceDescriptors().FirstOrDefault(device =>
                DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) && device.Access == DeviceAccessState.Available);
            _diagnosticLog.TryWrite("blade-fan",
                $"Curve apply: mode={curve.TemperatureMode}, points={curve.CpuPoints.Count}/{curve.GpuPoints.Count}, " +
                $"power={_currentPowerSource()}, active={_isSelectedPerformancePowerActive()}, blade={blade?.Id ?? "none"}.");
            await PersistBladeFanEditAsync(edit, blade, document, profileName, power,
                cancellationToken, AppStrings.Text("Text_BA5FB914"));
            _bladeFanCurveBaseline = curve;
            ClearPendingMode();
            _refreshBladePerformanceEditor();
        }, cancellationToken, null);
    }

    public Task StopBladeFanControlAsync() =>
        StopAsync("explicit-stop", restoreAutomatic: IsHyperBoostFanControlLocked);

    /// <summary>Loads the resolved curve into the editor so the UI shows the configured tiers.</summary>
    public void RefreshBladeFanCurveEditor()
    {
        var blade = _deviceDescriptors().FirstOrDefault(device =>
            DeviceProtocolFamilies.IsBlade(device.ProtocolFamily));
        var resolved = blade is null
            ? EditableFanProfile()
            : ProfileResolver.Resolve(SelectedFanDocument(), blade, _selectedPerformancePowerState()).Blade;

        // The editor owns the value until Apply. Seeding it from the stored profile must
        // not override a target the user is currently typing.
        if (!IsBladeFanUiBusy && resolved.FanTargetRpm is int targetRpm)
        {
            _bladeFanFixedRpm = SnapBladeFanFixedRpm(targetRpm);
        }
        else if (!IsBladeFanUiBusy)
        {
            _bladeFanFixedRpm = Math.Max(_bladeFanFixedRpm, BladeFanFixedMinimumRpm);
        }

        OnPropertyChanged(nameof(BladeFanFixedRpm));
        OnPropertyChanged(nameof(BladeFanFixedRpmText));
        OnPropertyChanged(nameof(BladeFanFixedRpmSlider));
        OnPropertyChanged(nameof(BladeFanFixedMinimumRpm));
        OnPropertyChanged(nameof(BladeFanFixedMaximumRpm));

        var resolvedCurve = TryCreateCurve(resolved) ?? DefaultBladeFanCurve();
        var editorCurve = TryBuildCurve(_bladeFanCurveEditor);
        if (_bladeFanCurveEditor is null ||
            _bladeFanCurveBaseline is not { } baseline ||
            editorCurve is null ||
            SameCurve(editorCurve, baseline))
        {
            _bladeFanCurveEditor = CreateBladeFanCurveEditor(resolvedCurve);
            OnPropertyChanged(nameof(BladeFanCurveEditor));
        }
        OnPropertyChanged(nameof(BladeFanCurveModeIndex));
        OnPropertyChanged(nameof(BladeFanCurveActive));
        OnPropertyChanged(nameof(BladeFanCurveVisibility));
        RaiseBladeFanModeSelection();
    }

    public void AddBladeFanCurvePoint() => BladeFanCurveEditor.AddPoint();

    public void RemoveBladeFanCurvePoint() => BladeFanCurveEditor.RemoveSelected();

    public void ResetBladeFanCurveToDefault()
    {
        BladeFanCurveEditor.ResetToDefault();
        OnPropertyChanged(nameof(BladeFanCurveModeIndex));
    }

    /// <summary>
    /// Shows the curve surface. Choosing the mode only reveals the editor; the tiers still
    /// need Apply, so the radio holds a pending selection the profile does not know about yet.
    /// </summary>
    public void ShowBladeFanCurveMode()
    {
        if (BladeFanCurveVisibility != Visibility.Visible)
        {
            return;
        }

        _pendingMode = BladeFanControlMode.Curve;
        RaiseBladeFanModeSelection();
    }

    /// <summary>Shows the fixed-speed surface without committing a speed yet.</summary>
    public void ShowBladeFanFixedMode()
    {
        if (!_blade.SupportsFixedFan || IsHyperBoostFanControlLocked)
        {
            return;
        }

        _pendingMode = BladeFanControlMode.Fixed;
        RaiseBladeFanModeSelection();
    }

    /// <summary>Hands the fans back to firmware automatic control.</summary>
    public async Task SelectBladeFanAutomaticModeAsync(CancellationToken cancellationToken = default)
    {
        if (IsHyperBoostFanControlLocked)
        {
            ClearPendingMode();
            return;
        }

        await ApplyBladeFanFixedAsync(BladeFanMode.Automatic, null, cancellationToken);
    }

    /// <summary>
    /// Commits the target RPM the user typed. Switching into the fixed row without a commit
    /// would leave the device on the previous mode while the radio showed a new one.
    /// </summary>
    public async Task SelectBladeFanFixedModeAsync(CancellationToken cancellationToken = default)
    {
        if (!_blade.SupportsFixedFan || IsHyperBoostFanControlLocked)
        {
            ClearPendingMode();
            return;
        }

        await ApplyBladeFanFixedAsync(BladeFanMode.Manual, BladeFanFixedRpm, cancellationToken);
    }

    /// <summary>Drops a pending radio selection after the stored profile cleared the curve.</summary>
    internal void ClearPendingMode()
    {
        var version = Interlocked.Increment(ref _bladeFanEditVersion);
        Volatile.Write(ref _bladeFanSettledVersion, version);
        Volatile.Write(ref _bladeFanHoldUntil, 0);
        _pendingMode = null;
        RaiseBladeFanModeSelection();
        OnPropertyChanged(nameof(BladeFanCurveActive));
    }

    /// <summary>Re-raises the curve state after a performance-mode change rewrote the profile.</summary>
    internal void RaiseCurveStateChanged()
    {
        OnPropertyChanged(nameof(BladeFanFixedVisibility));
        OnPropertyChanged(nameof(BladeFanCurveVisibility));
        OnPropertyChanged(nameof(BladeFanFixedRpmVisibility));
        OnPropertyChanged(nameof(BladeFanCurvePanelVisibility));
        OnPropertyChanged(nameof(BladeFanHyperBoostHintVisibility));
        OnPropertyChanged(nameof(BladeFanCurveActive));
        OnPropertyChanged(nameof(BladeFanControlModeIndex));
        OnPropertyChanged(nameof(BladeFanAutomaticModeSelected));
        OnPropertyChanged(nameof(BladeFanFixedModeSelected));
        OnPropertyChanged(nameof(BladeFanCurveModeSelected));
        OnPropertyChanged(nameof(CanApplyBladeFanCurve));
    }

    internal void OnPerformanceModeChanged()
    {
        if (IsHyperBoostFanControlLocked)
        {
            _pendingMode = null;
        }

        RaiseCurveStateChanged();
    }

    /// <summary>The fixed-speed range is per mode, so re-clamp the stored target on a switch.</summary>
    internal void ReclampFixedRpm()
    {
        OnPropertyChanged(nameof(BladeFanFixedMinimumRpm));
        OnPropertyChanged(nameof(BladeFanFixedMaximumRpm));
        BladeFanFixedRpm = BladeFanFixedRpm;
    }

    /// <summary>
    /// Restores explicit fan settings on startup and profile or power changes. An unchanged
    /// live owner is reused so discovery refreshes never restart its curve.
    /// </summary>
    internal async Task<BladeFanProfileApplyResult> ApplyProfileAsync(
        DeviceDescriptor? blade,
        PowerSourceKind powerState,
        CancellationToken cancellationToken,
        ProfileDocument? document = null,
        BladePerformanceMode? effectivePerformanceMode = null)
    {
        if (blade is null || blade.Access != DeviceAccessState.Available)
        {
            return new(await StopAsync("device-unavailable"), Changed: true);
        }

        // Most of the 597 family is read-only until its fan and thermal setters are
        // exercised. 0255 has an admitted fixed target and a verified 0D:01/0D:81
        // path, so only the models without that admission stay read-only.
        if (blade.ProtocolFamily == "blade-597" &&
            !BladeModelCapabilities.SupportsFixedFan(blade.ProductId) &&
            !BladeModelCapabilities.SupportsFanCurve(blade.ProductId))
        {
            var controlled = _bladeFanRuntime.IsRunning || _bladeFanControlFingerprint.Length > 0;
            return new(await StopAsync("read-only-device"), Changed: controlled);
        }

        var fanPerformanceMode = effectivePerformanceMode ?? CurrentBladePerformanceMode;
        if (BladeModelCapabilities.RequiresAutomaticFanControl(blade.ProductId, fanPerformanceMode))
        {
            var controlled = _bladeFanRuntime.IsRunning || _bladeFanControlFingerprint.Length > 0;
            return new(await StopAsync("hyperboost", restoreAutomatic: true), Changed: controlled);
        }

        document ??= SelectedFanDocument();
        var profile = ProfileResolver.Resolve(document, blade, powerState).Blade;
        var fingerprint = BladeFanProfileFingerprint.Create(profile, blade.Id, powerState, document.ActiveProfileName);
        var changedOwner = false;
        if ((_bladeFanRuntime.IsRunning || _bladeFanControlFingerprint.Length > 0) &&
            !StringComparer.Ordinal.Equals(_bladeFanControlFingerprint, fingerprint))
        {
            var ownershipError = await StopAsync("profile-ownership-change");
            if (ownershipError is not null) return new(ownershipError, Changed: true);
            changedOwner = true;
        }
        var controlMode = profile.ResolvedFanControlMode;
        BladeFanCurve? curve = null;
        try
        {
            switch (controlMode)
            {
                case BladeFanControlMode.Curve:
                    if (profile.FanCurve is null)
                    {
                        return new(AppStrings.Text("Text_780EB5E5"), Changed: changedOwner);
                    }

                    curve = ClampBladeFanCurve(profile.FanCurve.CreateCurve());
                    break;
                case BladeFanControlMode.Fixed:
                    if (!_blade.SupportsFixedFan)
                    {
                        return new(AppStrings.Text("Text_43154C61"), Changed: changedOwner);
                    }
                    if (profile.FanTargetRpm is null)
                    {
                        return new(AppStrings.Text("Text_F76B82D3"), Changed: changedOwner);
                    }
                    if (profile.FanMode is byte rawMode &&
                        !Enum.IsDefined(typeof(BladeFanMode), rawMode))
                    {
                        return new(AppStrings.FormatText("InvalidBladeFanMode", rawMode), Changed: changedOwner);
                    }
                    break;
                case BladeFanControlMode.Automatic:
                case null:
                    break;
                default:
                    return new(AppStrings.Text("Text_780EB5E5"), Changed: changedOwner);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return new(exception.Message, Changed: changedOwner);
        }

        if (BladeFanProfileFingerprint.MatchesRunning(_bladeFanControlFingerprint, fingerprint,
            _bladeFanControlCompletion is { IsCompleted: false }))
        {
            return new(null, Changed: false);
        }

        var hadControl = changedOwner || _bladeFanRuntime.IsRunning || _bladeFanControlFingerprint.Length > 0;
        var stopError = await StopAsync("profile-change");
        if (stopError is not null)
        {
            return new(stopError, Changed: true);
        }

        if (fingerprint.Length == 0)
        {
            return new(null, Changed: hadControl);
        }

        try
        {
            if (curve is not null)
            {
                await _bladeFanRuntime.StartAndWaitForFirstWriteAsync(
                    _deviceDescriptors(),
                    curve,
                    cancellationToken);
            }
            else
            {
                var mode = controlMode == BladeFanControlMode.Automatic
                    ? BladeFanMode.Automatic
                    : (BladeFanMode)(profile.FanMode ?? (byte)BladeFanMode.Manual);
                await _bladeFanRuntime.StartFixedAsync(
                    _deviceDescriptors(),
                    mode,
                    mode == BladeFanMode.Manual ? profile.FanTargetRpm : null,
                    cancellationToken);
            }

            _bladeFanControlFingerprint = fingerprint;
            _bladeFanControlCompletion = _bladeFanRuntime.Completion;
            SetBladeFanRuntimeError(null);
            _ = ObserveBladeFanControlAsync(_bladeFanControlCompletion);
            return new(null, Changed: true);
        }
        catch (Exception exception) when (IsExpectedFanException(exception))
        {
            _bladeFanControlFingerprint = string.Empty;
            _bladeFanControlCompletion = null;
            _diagnosticLog.TryWrite("blade-fan", $"Fan control startup failed: {exception}");
            return new(DeviceErrorPresenter.FormatBladeModes(RuntimeErrors.Format(exception)), Changed: true);
        }
    }

    internal async Task<string?> StopAsync(string reason, bool restoreAutomatic = false)
    {
        _bladeFanControlCompletion = null;
        _bladeFanControlFingerprint = string.Empty;
        if (!_bladeFanRuntime.IsRunning)
        {
            return null;
        }

        try
        {
            await _bladeFanRuntime.StopAsync(restoreAutomatic).ConfigureAwait(false);
            SetBladeFanRuntimeError(null);
            return null;
        }
        catch (Exception exception) when (IsExpectedFanException(exception))
        {
            _diagnosticLog.TryWrite("blade-fan", $"{reason} restore failed: {exception}");
            return DeviceErrorPresenter.FormatBladeModes(RuntimeErrors.Format(exception));
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _bladeFanRuntime.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpectedFanException(exception))
        {
            _diagnosticLog.TryWrite("blade-fan", $"dispose restore failed: {exception}");
        }
    }

    private async Task ApplyBladeFanFixedAsync(
        BladeFanMode mode,
        int? targetRpm,
        CancellationToken cancellationToken)
    {
        var version = Interlocked.Increment(ref _bladeFanEditVersion);
        _pendingMode = mode == BladeFanMode.Automatic
            ? BladeFanControlMode.Automatic
            : BladeFanControlMode.Fixed;
        Volatile.Write(ref _bladeFanHoldUntil, 0);
        RaiseBladeFanModeSelection();
        OnPropertyChanged(nameof(BladeFanCurveActive));
        var applied = false;
        try
        {
            await _bladeFanFixedWrites.Enqueue(async token =>
            {
                if (_waitForPerformanceWrites is not null)
                {
                    await _waitForPerformanceWrites(token);
                }
                await _runDeviceOperation(AppStrings.Text("Text_B436A1F2"), async () =>
                {
                    if (version != Volatile.Read(ref _bladeFanEditVersion))
                    {
                        return;
                    }
                    if (mode == BladeFanMode.Manual && IsHyperBoostFanControlLocked)
                    {
                        throw new InvalidOperationException(
                            AppStrings.Text("BladeFanUnavailableInHyperBoost"));
                    }

                    var document = _getProfile();
                    var profileName = FanProfileName();
                    var power = _selectedPerformancePowerState();
                    var target = EditableFanProfile();
                    var requiresCustom = mode == BladeFanMode.Manual &&
                        BladeModelCapabilities.FixedFanRequiresCustomMode(_blade._bladeProductId);
                    var edit = new BladeFanProfileEdit(target, restorePerformance: requiresCustom);
                    if (mode == BladeFanMode.Manual)
                    {
                        await DisableMaxFanForManualControlAsync(target, token);
                    }
                    target.FanControlMode = mode == BladeFanMode.Automatic
                        ? BladeFanControlMode.Automatic
                        : BladeFanControlMode.Fixed;
                    target.FanMode = (byte)mode;
                    target.FanTargetRpm = targetRpm;

                    // The 028C EC only acts on a fixed target in Custom mode. Selecting a fixed
                    // speed is an explicit fan command, so switch the profile with it instead of
                    // storing a target that the firmware will ignore.
                    if (requiresCustom)
                    {
                        target.PerformanceMode = (byte)BladePerformanceMode.Custom;
                        _setBladePerformanceMode(BladePerformanceMode.Custom);
                    }

                    var blade = _deviceDescriptors().FirstOrDefault(device =>
                        DeviceProtocolFamilies.IsBlade(device.ProtocolFamily) && device.Access == DeviceAccessState.Available);
                    _diagnosticLog.TryWrite(
                        "blade-fan",
                        $"Fixed fan apply: mode={mode}, target={targetRpm?.ToString() ?? "automatic"}, " +
                        $"power={_currentPowerSource()}, active={_isSelectedPerformancePowerActive()}, " +
                        $"blade={blade?.Id ?? "none"}.");
                    await PersistBladeFanEditAsync(edit, blade, document, profileName, power,
                        token, AppStrings.Text("Text_3D32CBBD"));
                    applied = version == Volatile.Read(ref _bladeFanEditVersion);
                    if (applied)
                    {
                        _refreshBladePerformanceEditor();
                    }
                }, token, null);
                return applied;
            }, cancellationToken);
        }
        finally
        {
            if (version == Volatile.Read(ref _bladeFanEditVersion))
            {
                Volatile.Write(ref _bladeFanSettledVersion, version);
                _pendingMode = null;
                Volatile.Write(ref _bladeFanHoldUntil,
                    applied ? Environment.TickCount64 + BladeFanUiHoldMs : 0);
                if (!applied)
                {
                    RefreshBladeFanCurveEditor();
                }
                RaiseBladeFanModeSelection();
                OnPropertyChanged(nameof(BladeFanCurveActive));
            }
        }
    }

    private async Task ObserveBladeFanControlAsync(Task completion)
    {
        try
        {
            await completion.ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpectedFanException(exception))
        {
            if (ReferenceEquals(_bladeFanControlCompletion, completion))
            {
                _diagnosticLog.TryWrite("blade-fan", $"Fan control failed: {exception}");
                _bladeFanControlFingerprint = string.Empty;
                _bladeFanControlCompletion = null;
                SetBladeFanRuntimeError(DeviceErrorPresenter.FormatBladeModes(RuntimeErrors.Format(exception)));
                try
                {
                    await _bladeFanRuntime.StopAsync().ConfigureAwait(false);
                }
                catch (Exception restoreException) when (IsExpectedFanException(restoreException))
                {
                    _diagnosticLog.TryWrite("blade-fan", $"Fan control recovery failed: {restoreException}");
                }
                _requestDeviceRefresh();
            }
        }
    }

    /// <summary>Re-raises the radio bindings after a stored mode changes.</summary>
    private void RaiseBladeFanModeSelection()
    {
        OnPropertyChanged(nameof(BladeFanControlModeIndex));
        OnPropertyChanged(nameof(BladeFanAutomaticModeSelected));
        OnPropertyChanged(nameof(BladeFanFixedModeSelected));
        OnPropertyChanged(nameof(BladeFanCurveModeSelected));
        OnPropertyChanged(nameof(BladeFanFixedVisibility));
        OnPropertyChanged(nameof(BladeFanCurveVisibility));
        OnPropertyChanged(nameof(BladeFanFixedRpmVisibility));
        OnPropertyChanged(nameof(BladeFanCurvePanelVisibility));
        OnPropertyChanged(nameof(BladeFanHyperBoostHintVisibility));
        OnPropertyChanged(nameof(CanApplyBladeFanCurve));
        NotifyStateChanged();
    }

    /// <summary>
    /// Mirrors the mode and target the firmware reports. The target is only adopted when
    /// the device first enters Manual, so a telemetry tick cannot pull the slider away
    /// from a value the user is currently dragging.
    /// </summary>
    internal void ObserveFanTelemetry(BladeFanMode? mode, int? targetRpm)
    {
        if (_pendingMode is null && !IsBladeFanUiBusy && mode == BladeFanMode.Manual && targetRpm is int rpm)
        {
            BladeFanFixedRpm = rpm;
        }
        RaiseBladeFanModeSelection();
        OnPropertyChanged(nameof(BladeFanCurveActive));
    }

    private int SnapBladeFanFixedRpm(int value)
    {
        var minimum = BladeFanFixedMinimumRpm;
        var clamped = Math.Clamp(value, minimum, BladeFanFixedMaximumRpm);
        return minimum + ((clamped - minimum) / BladeFanLimits.StepRpm) * BladeFanLimits.StepRpm;
    }

    private static bool IsExpectedFanException(Exception exception) =>
        RuntimeErrors.IsExpected(exception) ||
        exception is ArgumentException or AggregateException or ObjectDisposedException or TimeoutException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void NotifyStateChanged() => OnPropertyChanged(string.Empty);
}

internal readonly record struct BladeFanProfileApplyResult(string? Error, bool Changed);
