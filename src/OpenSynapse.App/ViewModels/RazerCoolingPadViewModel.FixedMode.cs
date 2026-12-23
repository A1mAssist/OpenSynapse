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

    public int SelectedFixedModeIndex
    {
        get => _selectedFixedModeIndex;
        set
        {
            if (value is >= 0 and <= 4 && SetField(ref _selectedFixedModeIndex, value))
            {
                OnPropertyChanged(nameof(ManualTargetVisibility));
                OnPropertyChanged(nameof(CanApplyFixedMode));
            }
        }
    }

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
            await _curveTask;
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed || !IsConnected || FanLocked) return;
            var previous = await ReadCoolingModeOrDefaultAsync(cancellationToken);
            if (FanLocked) return;
            await _service.SetFixedModeAsync(mode, cancellationToken);
            if (FanLocked) return;
            if (!await SaveProfileAsync(profile =>
                {
                    profile.FanMode = mode.ToString();
                    profile.FanTargetRpm = null;
                }, cancellationToken))
            {
                await RestoreCoolingModeAsync(previous, CancellationToken.None);
                if (previous is { } state && state.ModeId is 0 or 1 or 2 or 6)
                {
                    SelectedFixedModeIndex = state.ModeId == 6 ? 3 : Math.Min(state.ModeId, (byte)2);
                }

                SetError(AppStrings.FormatText("CoolingPadFixedModeError", "profile save failed"));
                return;
            }

            StopCurveAndSelectManual();
            SetError(string.Empty);
            await RefreshTargetAfterModeChangeAsync(_service, cancellationToken, mode, justApplied: true);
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
