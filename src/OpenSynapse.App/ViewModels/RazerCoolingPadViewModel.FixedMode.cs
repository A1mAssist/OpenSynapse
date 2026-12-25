using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private bool _hasFixedMode;
    private int _selectedFixedModeIndex = 1;
    private int _selectedFanControlIndex;
    private string _fixedModeStatusText = string.Empty;
    private int _lowPresetRpm = RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.Low);
    private int _midPresetRpm = RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.Mid);
    private int _highPresetRpm = RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.High);

    public IReadOnlyList<string> FanControlOptions =>
        AppStrings.Texts("CoolingPadFixedModeTitle", "CoolingPadCurveTitle");
    public Visibility FanControlVisibility => _performanceMonitor is null ? Visibility.Collapsed : Visibility.Visible;
    public int SelectedFanControlIndex
    {
        get => _selectedFanControlIndex;
        set
        {
            if (value is not (0 or 1) || !SetField(ref _selectedFanControlIndex, value)) return;
            if (value == 1 && SelectedCurveModeIndex == 0) SelectedCurveModeIndex = 2;
            OnPropertyChanged(nameof(FixedModeVisibility));
            OnPropertyChanged(nameof(FixedPresetVisibility));
            OnPropertyChanged(nameof(ManualTargetVisibility));
            OnPropertyChanged(nameof(CurveVisibility));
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
        SelectedFanControlIndex == 0 && _hasFixedMode && SelectedFixedModeIndex is 0 or 1 or 2
            ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ManualTargetVisibility =>
        SelectedFanControlIndex == 0 && (!_hasFixedMode || SelectedFixedModeIndex == 4)
            ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> FixedModeOptions =>
    [
        AppStrings.Text("CoolingPadFixedLow"),
        AppStrings.Text("CoolingPadFixedMid"),
        AppStrings.Text("CoolingPadFixedHigh"),
        AppStrings.Text("CoolingPadModeOff"),
        AppStrings.Text("CoolingPadCurveManual"),
    ];

    public string FixedLowText => AppStrings.Text("CoolingPadFixedLow");
    public string FixedMidText => AppStrings.Text("CoolingPadFixedMid");
    public string FixedHighText => AppStrings.Text("CoolingPadFixedHigh");
    public string FixedOffText => AppStrings.Text("CoolingPadModeOff");
    public string FixedManualText => AppStrings.Text("CoolingPadCurveManual");
    public bool IsFixedLowSelected => SelectedFixedModeIndex == 0;
    public bool IsFixedMidSelected => SelectedFixedModeIndex == 1;
    public bool IsFixedHighSelected => SelectedFixedModeIndex == 2;
    public bool IsFixedOffSelected => SelectedFixedModeIndex == 3;
    public bool IsFixedManualSelected => SelectedFixedModeIndex == 4;

    public int SelectedFixedModeIndex
    {
        get => _selectedFixedModeIndex;
        set
        {
            if (value is >= 0 and <= 4)
            {
                SetField(ref _selectedFixedModeIndex, value);
                NotifyFixedPresetSelectionChanged();
            }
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

    public string LowPresetRpmText => $"{_lowPresetRpm} RPM · {LowPresetRangeText}";
    public string MidPresetRpmText => $"{_midPresetRpm} RPM · {MidPresetRangeText}";
    public string HighPresetRpmText => $"{_highPresetRpm} RPM · {HighPresetRangeText}";
    public string LowPresetRangeText =>
        $"{RazerCoolingPadProtocol.FixedPresetRange(RazerCoolingPadFixedMode.Low).MinimumRpm}–" +
        $"{RazerCoolingPadProtocol.FixedPresetRange(RazerCoolingPadFixedMode.Low).MaximumRpm} RPM";
    public string MidPresetRangeText =>
        $"{RazerCoolingPadProtocol.FixedPresetRange(RazerCoolingPadFixedMode.Mid).MinimumRpm}–" +
        $"{RazerCoolingPadProtocol.FixedPresetRange(RazerCoolingPadFixedMode.Mid).MaximumRpm} RPM";
    public string HighPresetRangeText =>
        $"{RazerCoolingPadProtocol.FixedPresetRange(RazerCoolingPadFixedMode.High).MinimumRpm}–" +
        $"{RazerCoolingPadProtocol.FixedPresetRange(RazerCoolingPadFixedMode.High).MaximumRpm} RPM";

    private void NotifyFixedPresetSelectionChanged()
    {
        OnPropertyChanged(nameof(FixedPresetVisibility));
        OnPropertyChanged(nameof(ManualTargetVisibility));
        OnPropertyChanged(nameof(CanApplyFixedMode));
        OnPropertyChanged(nameof(IsFixedLowSelected));
        OnPropertyChanged(nameof(IsFixedMidSelected));
        OnPropertyChanged(nameof(IsFixedHighSelected));
        OnPropertyChanged(nameof(IsFixedOffSelected));
        OnPropertyChanged(nameof(IsFixedManualSelected));
    }

    private void SetFixedPresetRpmFromSlider(RazerCoolingPadFixedMode mode, double value)
    {
        StoreFixedPresetRpm(mode, (int)Math.Round(value));
    }

    private bool StoreFixedPresetRpm(RazerCoolingPadFixedMode mode, int rpm)
    {
        var normalized = RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, rpm);
        switch (mode)
        {
            case RazerCoolingPadFixedMode.Low:
                if (_lowPresetRpm == normalized) return false;
                _lowPresetRpm = normalized;
                OnPropertyChanged(nameof(LowPresetRpm));
                OnPropertyChanged(nameof(LowPresetRpmText));
                return true;
            case RazerCoolingPadFixedMode.Mid:
                if (_midPresetRpm == normalized) return false;
                _midPresetRpm = normalized;
                OnPropertyChanged(nameof(MidPresetRpm));
                OnPropertyChanged(nameof(MidPresetRpmText));
                return true;
            case RazerCoolingPadFixedMode.High:
                if (_highPresetRpm == normalized) return false;
                _highPresetRpm = normalized;
                OnPropertyChanged(nameof(HighPresetRpm));
                OnPropertyChanged(nameof(HighPresetRpmText));
                return true;
            default:
                return false;
        }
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

    private void LoadFixedPresetRpms(CoolingPadProfileSettings settings)
    {
        _lowPresetRpm = settings.FanLowRpm is { } low
            ? RazerCoolingPadProtocol.NormalizeFixedPresetRpm(RazerCoolingPadFixedMode.Low, low)
            : RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.Low);
        _midPresetRpm = settings.FanMidRpm is { } mid
            ? RazerCoolingPadProtocol.NormalizeFixedPresetRpm(RazerCoolingPadFixedMode.Mid, mid)
            : RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.Mid);
        _highPresetRpm = settings.FanHighRpm is { } high
            ? RazerCoolingPadProtocol.NormalizeFixedPresetRpm(RazerCoolingPadFixedMode.High, high)
            : RazerCoolingPadProtocol.RpmFor(RazerCoolingPadFixedMode.High);
        OnPropertyChanged(nameof(LowPresetRpm));
        OnPropertyChanged(nameof(LowPresetRpmText));
        OnPropertyChanged(nameof(MidPresetRpm));
        OnPropertyChanged(nameof(MidPresetRpmText));
        OnPropertyChanged(nameof(HighPresetRpm));
        OnPropertyChanged(nameof(HighPresetRpmText));
        NotifyFixedPresetSelectionChanged();
    }

    private int FixedPresetRpmFor(RazerCoolingPadFixedMode mode) => mode switch
    {
        RazerCoolingPadFixedMode.Low => _lowPresetRpm,
        RazerCoolingPadFixedMode.Mid => _midPresetRpm,
        RazerCoolingPadFixedMode.High => _highPresetRpm,
        _ => 0,
    };

    public string FixedModeStatusText => _fixedModeStatusText;

    public bool CanApplyFixedMode => CanApply && _hasFixedMode && SelectedFixedModeIndex != 4;

    private void ShowManualTarget(int rpm)
    {
        SelectedFanControlIndex = 0;
        SelectedFixedModeIndex = 4;
        TargetRpm = rpm;
    }

    [ProfileSetting("coolingpad.fan-mode", DeviceCategory.CoolingPad)]
    public async Task ApplyFixedModeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyFixedMode || _service is null)
        {
            return;
        }

        IsBusy = true;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var mode = SelectedFixedModeIndex switch
            {
                0 => RazerCoolingPadFixedMode.Low,
                2 => RazerCoolingPadFixedMode.High,
                3 => RazerCoolingPadFixedMode.Off,
                _ => RazerCoolingPadFixedMode.Mid,
            };
            var targetRpm = mode == RazerCoolingPadFixedMode.Off
                ? 0
                : RazerCoolingPadProtocol.NormalizeFixedPresetRpm(mode, FixedPresetRpmFor(mode));
            await _curveTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || !IsConnected || FanLocked) return;
            var previous = await ReadCoolingModeOrDefaultAsync(cancellationToken);
            if (FanLocked) return;
            var actual = await _service.SetFixedModeAsync(mode, targetRpm, cancellationToken);
            if (FanLocked) return;
            var confirmedRpm = mode == RazerCoolingPadFixedMode.Off ? 0 : actual.Rpm;
            if (!await SaveProfileAsync(profile =>
                {
                    profile.FanMode = mode.ToString();
                    profile.FanTargetRpm = null;
                    StoreFixedPresetRpm(profile, mode, confirmedRpm);
                }, cancellationToken))
            {
                await RestoreCoolingModeAsync(previous, CancellationToken.None);
                if (previous is { } state && state.ModeId is 0 or 1 or 2 or 6)
                {
                    if (state.ModeId <= 2) StoreFixedPresetRpm((RazerCoolingPadFixedMode)state.ModeId, state.Rpm);
                    SelectedFixedModeIndex = state.ModeId == 6 ? 3 : state.ModeId;
                }

                SetError(AppStrings.FormatText("CoolingPadFixedModeError", "profile save failed"));
                return;
            }

            StopCurveAndSelectManual();
            SetError(string.Empty);
            // 0D:90 already confirmed the preset mode and speed. Update the device
            // target text from 0D:81 separately, but never let that fan target
            // overwrite the confirmed preset speed or selection.
            await RefreshTargetAfterModeChangeAsync(_service, cancellationToken);
            ShowFixedMode((byte)mode, confirmedRpm, justApplied: true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (FanLocked) return;
            ClearDeviceTarget();
            SetError(AppStrings.FormatText("CoolingPadFixedModeError", exception.Message));
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ShowFixedMode(byte mode, int rpm, bool justApplied = false)
    {
        SelectedFanControlIndex = 0;
        if (mode is 0 or 1 or 2) StoreFixedPresetRpm((RazerCoolingPadFixedMode)mode, rpm);
        SelectedFixedModeIndex = mode == 6 ? 3 : mode;
        SetField(ref _fixedModeStatusText, AppStrings.FormatText(
            justApplied ? "CoolingPadFixedModeStatus" : "CoolingPadFixedModeCurrent",
            DescribeMode(mode), rpm), nameof(FixedModeStatusText));
    }

    private async Task LoadFixedModeCoreAsync(int? targetRpm, CancellationToken cancellationToken)
    {
        var service = _service ?? throw new InvalidOperationException("The cooling pad is not connected.");
        try
        {
            var state = await service.ReadCoolingModeAsync(cancellationToken);
            _hasFixedMode = true;
            // 0D:90 can still carry a preset value after a direct Fan1 write.
            if (!_curveActive && !FanLocked && state.ModeId is <= 2 or 6 && state.Rpm == targetRpm)
            {
                ShowFixedMode(state.ModeId, state.Rpm);
            }
            else if (!_curveActive && !FanLocked && state.ModeId is 3 or 4 or 5 && _performanceMonitor is not null)
            {
                SelectedCurveModeIndex = state.ModeId - 2;
                SelectedFanControlIndex = 1;
            }
            else if (!_curveActive && !FanLocked && targetRpm is > 0)
            {
                ShowManualTarget(targetRpm.Value);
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
        OnPropertyChanged(nameof(ManualTargetVisibility));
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
