using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private const int FixedTargetStableTicksRequired = 3;
    private const long FixedTargetAwaitTimeoutMs = 20_000;
    private static readonly RazerCoolingPadFixedMode[] Gears =
        [RazerCoolingPadFixedMode.Low, RazerCoolingPadFixedMode.Mid, RazerCoolingPadFixedMode.High];
    private readonly int[] _savedGearRpms = new int[Gears.Length];
    private bool _hasFixedMode;
    private bool _hasFirmwareMode;
    private int _selectedFixedModeIndex = 1;
    private int _selectedFanControlIndex;
    private string _fixedModeStatusText = string.Empty;
    private int _lowPresetRpm = RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.Low);
    private int _midPresetRpm = RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.Mid);
    private int _highPresetRpm = RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.High);
    private int? _observedFixedTargetRpm;
    private int _observedFixedTargetStableTicks;
    private int? _awaitingFixedTargetRpm;
    private long _awaitingFixedTargetAt;

    public IReadOnlyList<string> FanControlOptions =>
        AppStrings.Texts("CoolingPadFixedModeTitle", "CoolingPadCurveTitle");
    public Visibility FanControlVisibility => _performanceMonitor is null ? Visibility.Collapsed : Visibility.Visible;
    public int SelectedFanControlIndex
    {
        get => _selectedFanControlIndex;
        set
        {
            if (value is not (0 or 1) || !SetField(ref _selectedFanControlIndex, value)) return;
            if (value == 1) DiscardFixedDraft();
            if (value == 1 && SelectedCurveModeIndex == 0) SelectedCurveModeIndex = 2;
            OnPropertyChanged(nameof(FixedModeVisibility));
            OnPropertyChanged(nameof(FixedPresetVisibility));
            OnPropertyChanged(nameof(CurveVisibility));
            ScheduleFanAutoApply();
        }
    }

    public IReadOnlyList<string> SmartCurveOptions => CurveModeOptions.Skip(1).ToArray();
    public int SelectedSmartCurveIndex
    {
        get => SelectedCurveModeIndex - 1;
        set { if (value is >= 0 and < 4) SelectedCurveModeIndex = value + 1; }
    }

    public Visibility CurveVisibility => SelectedFanControlIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FixedModeVisibility =>
        SelectedFanControlIndex == 0 && _hasFixedMode ? Visibility.Visible : Visibility.Collapsed;
    public Visibility FixedPresetVisibility =>
        SelectedFanControlIndex == 0 && _hasFixedMode ? Visibility.Visible : Visibility.Collapsed;

    public string FixedLowText => AppStrings.Text("CoolingPadFixedLow");
    public string FixedMidText => AppStrings.Text("CoolingPadFixedMid");
    public string FixedHighText => AppStrings.Text("CoolingPadFixedHigh");
    public bool IsFixedLowSelected => SelectedFixedModeIndex == 0;
    public bool IsFixedMidSelected => SelectedFixedModeIndex == 1;
    public bool IsFixedHighSelected => SelectedFixedModeIndex == 2;

    public int SelectedFixedModeIndex
    {
        get => _selectedFixedModeIndex;
        set
        {
            if (value is < 0 or > 2) return;
            if (value != _selectedFixedModeIndex)
            {
                CancelFanAutoApply();
                DiscardFixedDraft();
                SetField(ref _selectedFixedModeIndex, value);
            }
            NotifyFixedPresetSelectionChanged();
        }
    }

    public double LowPresetRpm
    {
        get => _lowPresetRpm;
        set => SetFixedPresetRpmFromSlider(RazerCoolingPadFixedMode.Low, value);
    }

    public double MidPresetRpm
    {
        get => _midPresetRpm;
        set => SetFixedPresetRpmFromSlider(RazerCoolingPadFixedMode.Mid, value);
    }

    public double HighPresetRpm
    {
        get => _highPresetRpm;
        set => SetFixedPresetRpmFromSlider(RazerCoolingPadFixedMode.High, value);
    }

    public string FixedPresetRpmText
    {
        get
        {
            var mode = (RazerCoolingPadFixedMode)SelectedFixedModeIndex;
            var range = RazerCoolingPadProtocol.FixedPresetRange(mode);
            return $"{FixedPresetRpmFor(mode)} RPM · {range.MinimumRpm}–{range.MaximumRpm} RPM";
        }
    }

    private void NotifyFixedPresetSelectionChanged()
    {
        OnPropertyChanged(nameof(FixedPresetVisibility));
        OnPropertyChanged(nameof(FixedPresetRpmText));
        OnPropertyChanged(nameof(CanApplyFixedMode));
        OnPropertyChanged(nameof(IsFixedLowSelected));
        OnPropertyChanged(nameof(IsFixedMidSelected));
        OnPropertyChanged(nameof(IsFixedHighSelected));
    }

    private void SetFixedPresetRpmFromSlider(RazerCoolingPadFixedMode mode, double value)
    {
        if (SelectedFanControlIndex != 0 || SelectedFixedModeIndex != (int)mode || !CanApplyFixedMode) return;
        var previous = FixedPresetRpmFor(mode);
        StoreFixedPresetRpm(mode, RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, (int)Math.Round(value)));
        if (FixedPresetRpmFor(mode) != previous) ScheduleFanAutoApply();
    }

    private void DiscardFixedDraft()
    {
        var rpm = _savedGearRpms[SelectedFixedModeIndex];
        if (rpm > 0) StoreFixedPresetRpm((RazerCoolingPadFixedMode)SelectedFixedModeIndex, rpm);
    }

    private void StoreFixedPresetRpm(RazerCoolingPadFixedMode mode, int rpm)
    {
        var changed = mode switch
        {
            RazerCoolingPadFixedMode.Low => SetField(ref _lowPresetRpm, rpm, nameof(LowPresetRpm)),
            RazerCoolingPadFixedMode.Mid => SetField(ref _midPresetRpm, rpm, nameof(MidPresetRpm)),
            RazerCoolingPadFixedMode.High => SetField(ref _highPresetRpm, rpm, nameof(HighPresetRpm)),
            _ => false,
        };
        if (changed && SelectedFixedModeIndex == (int)mode) OnPropertyChanged(nameof(FixedPresetRpmText));
    }

    private static void StoreFixedPresetRpm(
        CoolingPadProfileSettings profile, RazerCoolingPadFixedMode mode, int rpm)
    {
        var normalized = RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, rpm);
        switch (mode)
        {
            case RazerCoolingPadFixedMode.Low:
                profile.FanLowRpm = normalized;
                break;
            case RazerCoolingPadFixedMode.Mid:
                profile.FanMidRpm = normalized;
                break;
            case RazerCoolingPadFixedMode.High:
                profile.FanHighRpm = normalized;
                break;
        }
    }

    private void LoadFixedPresetRpms(RazerCoolingPadService service, CoolingPadProfileSettings? settings = null)
    {
        if (settings is null && _getProfile?.Invoke() is { } document)
            settings = ProfileResolver.Resolve(document, PadDescriptor, _lastPowerSource).CoolingPad;

        foreach (var mode in Gears)
        {
            var rpm = CoolingPadProfileApplier.FixedPresetTargetRpm(settings, mode, service);
            _savedGearRpms[(int)mode] = rpm;
            StoreFixedPresetRpm(mode, rpm);
        }
    }

    private int FixedPresetRpmFor(RazerCoolingPadFixedMode mode) => mode switch
    {
        RazerCoolingPadFixedMode.Low => _lowPresetRpm,
        RazerCoolingPadFixedMode.Mid => _midPresetRpm,
        RazerCoolingPadFixedMode.High => _highPresetRpm,
        _ => 0,
    };

    public string FixedModeStatusText => _fixedModeStatusText;

    public bool CanApplyFixedMode => CanApply && _hasFixedMode;

    /// <summary>
    /// Gear clicks use committed speeds; slider edits commit separately after debounce.
    /// </summary>
    public async Task SelectFixedPresetAsync(int index, CancellationToken cancellationToken = default)
    {
        if (index is < 0 or > 2) return;
        if (!CanApplyFixedMode || _service is null ||
            (_selectedFixedModeIndex == index && !_curveActive &&
                (_confirmedRpm == _savedGearRpms[index] || _awaitingFixedTargetRpm == _savedGearRpms[index])))
        {
            // A ToggleButton toggles itself before Click; restore the VM-approved state.
            NotifyFixedPresetSelectionChanged();
            return;
        }
        var previous = _selectedFixedModeIndex;
        var context = EditContext;
        SelectedFixedModeIndex = index;
        var applied = false;
        try
        {
            applied = await ApplyFixedModeCoreAsync(_savedGearRpms[index], cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        if (!applied && !_disposed && SelectedFixedModeIndex == index && Equals(context, EditContext))
        {
            SelectedFixedModeIndex = previous;
        }
    }

    [ProfileSetting("coolingpad.fan-mode", DeviceCategory.CoolingPad)]
    public async Task ApplyFixedModeAsync(CancellationToken cancellationToken = default) =>
        await ApplyFixedModeCoreAsync(FixedPresetRpmFor((RazerCoolingPadFixedMode)SelectedFixedModeIndex), cancellationToken);

    private async Task<bool> ApplyFixedModeCoreAsync(int targetRpm, CancellationToken cancellationToken,
        int? settledBeforeEdit = null)
    {
        if (!CanApplyFixedMode || _service is null)
        {
            return false;
        }

        CancelFanAutoApply();
        IsBusy = true;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mode = (RazerCoolingPadFixedMode)SelectedFixedModeIndex;
            var confirmedRpm = 0;
            if (!await ApplyFanEditAsync(
                async (service, previous) => confirmedRpm = (await service.SetFixedModeAsync(mode, targetRpm, previous, cancellationToken)).Rpm,
                profile =>
                {
                    profile.FanMode = mode.ToString();
                    profile.FanTargetRpm = null;
                    StoreFixedPresetRpm(profile, mode, confirmedRpm);
                }, cancellationToken, settledBeforeEdit)) return false;

            StopCurveAndSelectManual();
            SetError(string.Empty);
            _savedGearRpms[(int)mode] = confirmedRpm;
            StoreFixedPresetRpm(mode, confirmedRpm);
            SelectedFixedModeIndex = (int)mode;
            await RefreshTargetAfterModeChangeAsync(_service, cancellationToken, mode, justApplied: true);
            return true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (FanLocked) return false;
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadFixedModeError", exception.Message));
            return false;
        }
        finally
        {
            DiscardFixedDraft();
            IsBusy = false;
        }
    }

    private void ShowFixedMode(byte mode, int rpm, bool justApplied = false)
    {
        if (mode > 2) return;
        _settledButtonTargetRpm = rpm;
        var suppress = _suppressFanAutoApply;
        _suppressFanAutoApply = true;
        try
        {
            SelectedFanControlIndex = 0;
            SelectedFixedModeIndex = mode;
            SetField(ref _fixedModeStatusText, AppStrings.FormatText(
                justApplied ? "CoolingPadFixedModeStatus" : "CoolingPadFixedModeCurrent",
                DescribeMode(mode), rpm), nameof(FixedModeStatusText));
        }
        finally
        {
            _suppressFanAutoApply = suppress;
        }
    }

    private void ResetFixedTargetObservation()
    {
        _observedFixedTargetRpm = null;
        _observedFixedTargetStableTicks = 0;
    }

    /// <summary>
    /// The physical fan-speed button changes the ramping Fan1 target but leaves
    /// both 0D:90 owner records untouched. Once the target has settled, its
    /// exact RPM identifies which of the three saved preset speeds is running.
    /// </summary>
    private RazerCoolingPadFixedMode? FixedPresetForReportedTarget(int rpm)
    {
        var candidates = Gears
            .Where(mode => _savedGearRpms[(int)mode] == rpm)
            .ToArray();
        // Overlapping ranges allow identical speeds. They cannot identify a press.
        return candidates.Length == 1 ? candidates[0] : null;
    }

    private async Task LoadFixedModeCoreAsync(int? targetRpm, CancellationToken cancellationToken)
    {
        var service = _service ?? throw new InvalidOperationException("The cooling pad is not connected.");
        try
        {
            var state = await service.ReadCoolingModeAsync(cancellationToken);
            _hasFixedMode = true;
            var settings = _getProfile?.Invoke() is { } document
                ? ProfileResolver.Resolve(document, PadDescriptor, _lastPowerSource).CoolingPad : null;
            LoadFixedPresetRpms(service, settings);

            RazerCoolingPadCoolingMode? firmware = null;
            try
            {
                firmware = await service.ReadCoolingModeAsync(RazerCoolingPadProtocol.CoolingModeOwnerFirmware, cancellationToken);
            }
            catch (Exception error) when (IsExpected(error))
            {
                // The three Synapse presets remain usable without the optional owner-0 record.
                SetError(error.Message);
            }
            _hasFirmwareMode = firmware.HasValue;
            var ramping = _awaitingFixedTargetRpm is { } expected && expected != targetRpm &&
                Environment.TickCount64 - _awaitingFixedTargetAt < FixedTargetAwaitTimeoutMs;
            if (!_curveActive && !FanLocked && !ramping)
            {
                ResetButtonCycle();
                bool Matches(RazerCoolingPadCoolingMode mode) => mode.ModeId <= 2 && mode.Rpm == targetRpm &&
                    RazerCoolingPadProtocol.NormalizeFixedPresetRpm((RazerCoolingPadFixedMode)mode.ModeId, mode.Rpm) == mode.Rpm;
                var resume = _fanProfileName is null && targetRpm is > 0 and <= RazerCoolingPadProtocol.MaximumRpm &&
                    !string.Equals(settings?.FanMode, "Custom", StringComparison.OrdinalIgnoreCase);
                if (firmware is { ModeId: 3 or 4 or 5 } smart && _performanceMonitor is not null &&
                    (resume || !Matches(state) && targetRpm is > 0 && FixedPresetForReportedTarget(targetRpm.Value) is null))
                {
                    SelectedCurveModeIndex = smart.ModeId - 2;
                    SelectedFanControlIndex = 1;
                    if (resume)
                    {
                        _physicalGearSelected = true;
                        var source = CurveSource(settings);
                        SelectedCurveSourceIndex = (int)source;
                        ActivateSmartCurve(SelectedCurveModeIndex, source);
                    }
                }
                else if (Matches(state)) ShowFixedMode(state.ModeId, state.Rpm);
                else if (firmware is { } gear && Matches(gear)) ShowFixedMode(gear.ModeId, gear.Rpm);
                else if (targetRpm is { } target && FixedPresetForReportedTarget(target) is { } observed)
                    ShowFixedMode((byte)observed, target);
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // Keep the card after a transient read failure; only a successful read
            // promotes it, and the previous values stay editable.
            SetError(exception.Message);
            _fixedModeStatusText = string.Empty;
        }

        OnPropertyChanged(nameof(FixedModeVisibility));
        OnPropertyChanged(nameof(FixedPresetVisibility));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(CanApplyFixedMode));
    }

    private static string DescribeMode(byte mode) => mode switch
    {
        0 => AppStrings.Text("CoolingPadFixedLow"),
        1 => AppStrings.Text("CoolingPadFixedMid"),
        2 => AppStrings.Text("CoolingPadFixedHigh"),
        3 => AppStrings.Text("CoolingPadModeQuiet"),
        4 => AppStrings.Text("CoolingPadModeBalanced"),
        5 => AppStrings.Text("CoolingPadModePerformance"),
        6 => AppStrings.Text("CoolingPadModeOff"),
        _ => AppStrings.FormatText("CoolingPadModeUnknown", mode),
    };
}
