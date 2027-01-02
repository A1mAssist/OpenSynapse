using Windows.UI;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Lighting;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

// Owns Blade-facing UI state; MainViewModel remains the hardware/profile coordinator.
internal sealed class BladeViewModel
{
    internal string _bladeDeviceName = "Razer Blade 16 2025";
    internal ushort _bladeProductId;
    internal BladeFanTargetRange? _bladeFanRange;
    internal string _bladeStatusText = AppStrings.Text("Text_DB0974DC");
    internal bool _bladeFilterDriverMissing;
    internal string _bladeBrightnessText = "--";
    internal string _bladeBrightnessSelectionText = "--";
    internal double _bladeBrightnessPercent;
    internal double _confirmedBladeBrightnessPercent;
    internal bool _canSetBladeBrightness;
    internal string _bladePerformanceModeText = "--";
    internal int _bladePerformanceModeIndex = -1;
    internal int _confirmedBladePerformanceModeIndex = -1;
    internal bool _canSetBladePerformanceMode;
    internal string _bladeFanText = "--";
    internal string _bladeFanModeText = "--";
    internal string _bladeFanTargetRpmText = "--";
    internal BladeFanMode? _bladeTelemetryFanMode;
    internal byte? _bladeTelemetryFanModeRaw;
    internal int? _bladeTelemetryFanTargetRpm;
    internal string _bladeCurrentFanCpuRpmText = "--";
    internal string _bladeCurrentFanGpuRpmText = "--";
    internal bool _bladeCurrentFanCpuRpmUnsupported;
    internal bool _bladeCurrentFanGpuRpmUnsupported;
    internal string _bladeAdvancedFanCpuModeRawText = "--";
    internal string _bladeAdvancedFanGpuModeRawText = "--";
    internal string _bladeGameModeText = "--";
    internal byte? _bladeGameModeState;
    internal bool _bladeGameModeWriteSupported;
    internal bool _bladeGameModeEnabled;
    internal string _bladeStartupAnimationText = "--";
    internal bool? _bladeStartupAnimationEnabled;
    internal bool _bladeStartupAnimationSelection;
    internal BladeNativeDisplayMode? _bladeNativeDisplayMode;
    internal BladeSkuHardwareConfiguration? _bladeSkuHardwareConfiguration;
    internal BladeLighting2023Effect? _bladeKeyboardEffect2023;
    internal int _bladeNativeDisplayModeIndex = -1;
    internal string _bladeFnKeyText = "--";
    internal bool? _bladeFnKeyMultimediaPrimary;
    internal bool _bladeFnKeySelection;
    internal bool? _bladeLocalDimmingEnabled;
    internal bool _bladeLocalDimmingSelection;
    internal bool? _bladeCpuPowerBoostEnabled;
    internal bool _bladeCpuPowerBoostSelection;
    internal string _bladeOneTimeFullChargeText = "--";
    internal bool? _bladeOneTimeFullChargeEnabled;
    internal string _bladeChargeLimitText = "--";
    internal int _bladeChargeLimitIndex = -1;
    internal int _confirmedBladeChargeLimitIndex = -1;
    internal bool _canSetBladeChargeLimit;
    internal string _bladeCpuBoostText = "--";
    internal int _bladeCpuBoostIndex = -1;
    internal int _confirmedBladeCpuBoostIndex = -1;
    internal bool _hasBladeCpuBoost;
    internal string _bladeGpuBoostText = "--";
    internal int _bladeGpuBoostIndex = -1;
    internal int _confirmedBladeGpuBoostIndex = -1;
    internal bool _hasBladeGpuBoost;
    internal string _bladeMaxFanText = "--";
    internal bool _bladeMaxFanEnabled;
    internal bool _confirmedBladeMaxFanEnabled;
    internal bool _hasBladeMaxFan;
    internal string _bladeLogoText = "--";
    internal int _bladeLogoIndex = -1;
    internal int _confirmedBladeLogoIndex = -1;
    internal bool _canSetBladeLogo;
    internal string _bladeTouchpadText = "--";
    internal bool _bladeTouchpadEnabled;
    internal bool _confirmedBladeTouchpadEnabled;
    internal bool _canSetBladeTouchpad;
    internal int _bladeLightingModeIndex = 1;
    internal int _bladeLightingRenderModeIndex;
    internal int _bladeWaveDirectionIndex;
    internal int _bladeReactiveSpeedIndex = 1;
    internal int _bladeStarlightSpeedIndex = 1;
    internal int _bladeAnimationSpeedIndex = 1;
    internal int _bladeStarlightColorModeIndex = 1;
    internal Color _bladeLightingColor = Color.FromArgb(0xFF, 0x99, 0xDD, 0x72);
    internal Color _bladeLightingSecondColor = Color.FromArgb(0xFF, 0x00, 0x66, 0xFF);
    internal Color _bladeLightingTertiaryColor = Color.FromArgb(0xFF, 0xFF, 0x20, 0x40);
    internal bool _bladeLightingEnabled = true;
    internal bool _bladeChromaOverrideEnabled = true;
    internal ChromaFileAnimation? _bladeChromaAnimation;
    internal string _bladeChromaStatusText = string.Empty;
    internal bool _bladeGpuClockOffsetAvailable;
    internal double _bladeCoreClockOffsetMhz;
    internal double _bladeMemoryClockOffsetMhz;
    internal string _bladeGpuClockOffsetStatusText = string.Empty;
    internal bool? _bladeAutoSleepEnabled;
    internal bool _bladeAutoSleepSelection;
    internal bool _bladeAutoSleepWritable;
    internal BladeTimeToDimTelemetry? _bladeTimeToDim;
    internal int _bladeTimeToDimIndex = -1;
    internal bool _bladeTimeToDimWritable;
    internal bool? _bladeIndicatorLedEnabled;
    internal bool _bladeIndicatorLedSelection;
    internal bool _bladeIndicatorLedWritable;
    internal BladeGpuCardDetectionTelemetry? _bladeGpuCardDetection;
    internal bool _bladeGpuCardDetectionSelection;
    internal bool _bladeGpuCardDetectionWritable;

    internal IReadOnlyList<BladePerformanceMode> PerformanceModes =>
        BladeModelCapabilities.PerformanceModesFor(_bladeProductId);

    internal BladePerformanceMode? ConfirmedPerformanceMode =>
        _confirmedBladePerformanceModeIndex >= 0 &&
        _confirmedBladePerformanceModeIndex < PerformanceModes.Count
            ? PerformanceModes[_confirmedBladePerformanceModeIndex] : null;

    internal bool IsCustomMode => ConfirmedPerformanceMode == BladePerformanceMode.Custom;

    internal void RefreshLabels()
    {
        var levels = BladeModelCapabilities.CpuBoostModesFor(_bladeProductId);
        if ((uint)_bladePerformanceModeIndex < PerformanceModes.Count)
            SetPerformanceMode(PerformanceModes[_bladePerformanceModeIndex], confirm: false);
        if ((uint)_bladeCpuBoostIndex < levels.Count) SetCpuBoost(levels[_bladeCpuBoostIndex], confirm: false);
        if ((uint)_bladeGpuBoostIndex < BladeGpuBoostModes.Length) SetGpuBoost(BladeGpuBoostModes[_bladeGpuBoostIndex], confirm: false);
        if (_hasBladeMaxFan && _bladeMaxFanText != "--")
            SetMaxFan(_bladeMaxFanEnabled ? BladeMaxFanMode.Enabled : BladeMaxFanMode.Disabled, confirm: false);
        if ((uint)_bladeLogoIndex < BladeLogoModes.Length) SetLogo(BladeLogoModes[_bladeLogoIndex], confirm: false);
        if ((uint)_confirmedBladeChargeLimitIndex < BladeChargeLimits.Length && BladeChargeLimits[_confirmedBladeChargeLimitIndex] == 100)
            _bladeChargeLimitText = AppStrings.Text("Text_C85491EA");
        if (_bladeGameModeState is byte mode) _bladeGameModeText = AppStrings.Text(mode == 0 ? "Text_5DBCDF6D" : "Text_F55AD712");
        SetFnKey(_bladeFnKeyMultimediaPrimary);
    }

    internal void SetPerformanceMode(BladePerformanceMode mode, bool confirm = true)
    {
        var index = IndexOf(PerformanceModes, mode);
        _bladePerformanceModeText = mode switch
        {
            BladePerformanceMode.Balanced => AppStrings.Text("Text_9753B259"),
            BladePerformanceMode.Gaming when _bladeProductId == BladeModelCapabilities.Blade18_2026ProductId =>
                AppStrings.Text("BladePerformanceModeTurbo"),
            BladePerformanceMode.Gaming => AppStrings.Text("Text_GamingPerformanceMode"),
            BladePerformanceMode.Performance => AppStrings.Text("Text_C1DB7AE1"),
            BladePerformanceMode.BatterySaver => AppStrings.Text("Text_EE43F0B1"),
            BladePerformanceMode.Custom => AppStrings.Text("Text_598C5804"),
            BladePerformanceMode.Silent => AppStrings.Text("Text_60E54E25"),
            BladePerformanceMode.BalancedDc => AppStrings.Text("Text_A8CF66DD"),
            BladePerformanceMode.Hyperboost => "HyperBoost",
            _ => "--",
        };
        _bladePerformanceModeIndex = index;
        if (confirm)
        {
            // Keep the last Custom levels. The Custom card is already gated by the
            // confirmed mode, so clearing them only left the controls blank until
            // the next successful telemetry read.
            _confirmedBladePerformanceModeIndex = _bladePerformanceModeIndex;
            if (index >= 0 && mode != BladePerformanceMode.Hyperboost)
            {
                // HyperBoost without a pad has to fall back to the mode the user came from.
                LastNonHyperboostMode = mode;
            }
        }
    }

    internal void ConfirmPerformanceMode(BladePerformanceMode mode)
    {
        var index = IndexOf(PerformanceModes, mode);
        if (index < 0)
        {
            return;
        }

        _confirmedBladePerformanceModeIndex = index;
        if (mode != BladePerformanceMode.Hyperboost)
        {
            LastNonHyperboostMode = mode;
        }
    }

    internal BladePerformanceMode LastNonHyperboostMode { get; private set; } = BladePerformanceMode.Balanced;

    internal static string FormatCurrentFanRpm(int? rpm, bool unsupported) =>
        rpm is int value
            ? $"{value:N0} RPM"
            : unsupported
                ? AppStrings.Text("BladeFanSpeedUnavailable")
                : "--";

    private static int IndexOf<T>(IReadOnlyList<T> modes, T mode)
    {
        for (var index = 0; index < modes.Count; index++)
        {
            if (EqualityComparer<T>.Default.Equals(modes[index], mode))
            {
                return index;
            }
        }
        return -1;
    }

    internal void SetGameMode(BladeGameModeTelemetry? gameMode)
    {
        _bladeGameModeState = gameMode?.GameMode;
        _bladeGameModeEnabled = gameMode is { GameMode: not 0 };
        _bladeGameModeText = gameMode is { GameMode: not 0 }
            ? AppStrings.Text("Text_F55AD712")
            : gameMode is not null
                ? AppStrings.Text("Text_5DBCDF6D")
                : "--";
    }

    internal void SetFnKey(bool? multimediaPrimary)
    {
        _bladeFnKeyMultimediaPrimary = multimediaPrimary;
        _bladeFnKeyText = multimediaPrimary is bool value
            ? AppStrings.Text(value
                ? "BladeFnKeyMultimediaPrimaryText"
                : "BladeFnKeyFunctionPrimaryText")
            : "--";
    }

    internal void SetChargeLimit(int percent)
    {
        _bladeChargeLimitText = percent == 100 ? AppStrings.Text("Text_C85491EA") : $"{percent}%";
        _bladeChargeLimitIndex = Array.IndexOf(BladeChargeLimits, percent);
        _confirmedBladeChargeLimitIndex = _bladeChargeLimitIndex;
    }

    internal void ResetCustomCapabilityFlags()
    {
        _hasBladeCpuBoost = SupportsCpuBoost;
        _hasBladeGpuBoost = SupportsGpuBoost;
        _hasBladeMaxFan = SupportsMaxFan;
    }

    internal void ClearCustomPerformance()
    {
        // Reset the values, not the capability flags: the flags describe the model
        // contract and the Custom card must stay available after a mode change.
        _bladeCpuBoostText = "--";
        _bladeCpuBoostIndex = -1;
        _confirmedBladeCpuBoostIndex = -1;
        _bladeGpuBoostText = "--";
        _bladeGpuBoostIndex = -1;
        _confirmedBladeGpuBoostIndex = -1;
        _bladeMaxFanText = "--";
        _bladeMaxFanEnabled = false;
        _confirmedBladeMaxFanEnabled = false;
    }

    internal void SetCpuBoost(BladeCpuBoostMode mode, bool confirm = true)
    {
        _bladeCpuBoostText = mode switch
        {
            BladeCpuBoostMode.Low => AppStrings.Text("Text_CB5F70D1"),
            BladeCpuBoostMode.Medium => AppStrings.Text("Text_28619638"),
            BladeCpuBoostMode.High => AppStrings.Text("Text_5C1F32A7"),
            BladeCpuBoostMode.Boost => AppStrings.Text(_bladeProductId == 0x02C7 ? "BladeCpuBoostMaxOption" : "BladeCpuBoostHighestOption"),
            BladeCpuBoostMode.Undervolt => AppStrings.Text("Text_BAA7D10B"),
            _ => "--",
        };
        // Index into the model-admitted list, because that is what the ComboBox shows.
        _bladeCpuBoostIndex = IndexOf(BladeModelCapabilities.CpuBoostModesFor(_bladeProductId), mode);
        if (confirm)
        {
            _confirmedBladeCpuBoostIndex = _bladeCpuBoostIndex;
        }
        _hasBladeCpuBoost = SupportsCpuBoost;
    }

    internal void ConfirmCpuBoost(BladeCpuBoostMode mode) =>
        _confirmedBladeCpuBoostIndex = IndexOf(BladeModelCapabilities.CpuBoostModesFor(_bladeProductId), mode);

    internal void SetGpuBoost(BladeGpuBoostMode mode, bool confirm = true)
    {
        _bladeGpuBoostText = mode switch
        {
            BladeGpuBoostMode.Low => AppStrings.Text("Text_CB5F70D1"),
            BladeGpuBoostMode.Medium => AppStrings.Text("Text_28619638"),
            BladeGpuBoostMode.High => AppStrings.Text("Text_5C1F32A7"),
            BladeGpuBoostMode.Extreme => "Extreme",
            _ => "--",
        };
        _bladeGpuBoostIndex = Array.IndexOf(BladeGpuBoostModes, mode);
        if (confirm)
        {
            _confirmedBladeGpuBoostIndex = _bladeGpuBoostIndex;
        }
        _hasBladeGpuBoost = SupportsGpuBoost;
    }

    internal void ConfirmGpuBoost(BladeGpuBoostMode mode) =>
        _confirmedBladeGpuBoostIndex = Array.IndexOf(BladeGpuBoostModes, mode);

    /// <summary>
    /// True when the exact model has audited Custom CPU levels. A readable level is not
    /// enough: firmware on a Low/Medium/High model reports Boost or Undervolt, which maps
    /// to no admitted index, and the ComboBox would render an empty selection.
    /// </summary>
    internal bool SupportsCpuBoost => BladeModelCapabilities.SupportsCpuBoost(_bladeProductId);

    internal bool SupportsGpuBoost => BladeModelCapabilities.SupportsGpuBoost(_bladeProductId);

    /// <summary>
    /// True when the exact model has an audited Custom maximum-fan switch. A readable
    /// Power Mode bit is not enough, so the model contract decides.
    /// </summary>
    internal bool SupportsMaxFan => BladeModelCapabilities.SupportsMaxFan(_bladeProductId);

    /// <summary>
    /// True only where the deviceUI publishes hasCpuBoostEnabled. The Power Mode bit
    /// itself reads back on every model, so the contract decides.
    /// </summary>
    internal bool SupportsCpuPowerBoost => BladeModelCapabilities.SupportsCpuPowerBoost(_bladeProductId);

    /// <summary>
    /// True when the exact model has captured evidence for the stored fan-target protocol
    /// the temperature curve is driven through.
    /// </summary>
    internal bool SupportsFanCurve => BladeModelCapabilities.SupportsFanCurve(_bladeProductId);

    internal bool SupportsFixedFan => BladeModelCapabilities.SupportsFixedFan(_bladeProductId);

    internal void SetMaxFan(BladeMaxFanMode mode, bool confirm = true)
    {
        if (!SupportsMaxFan)
        {
            ClearMaxFan();
            return;
        }

        _bladeMaxFanText = mode == BladeMaxFanMode.Enabled ? AppStrings.Text("Text_7E6D2390") : AppStrings.Text("Text_39B523BD");
        _bladeMaxFanEnabled = mode == BladeMaxFanMode.Enabled;
        if (confirm) _confirmedBladeMaxFanEnabled = _bladeMaxFanEnabled;
        _hasBladeMaxFan = true;
    }

    internal void ConfirmMaxFan(BladeMaxFanMode mode) =>
        _confirmedBladeMaxFanEnabled = mode == BladeMaxFanMode.Enabled;

    internal void ClearMaxFan()
    {
        _bladeMaxFanText = "--";
        _bladeMaxFanEnabled = false;
        _confirmedBladeMaxFanEnabled = false;
        _hasBladeMaxFan = false;
    }

    internal void SetLogo(BladeLogoMode mode, bool confirm = true)
    {
        _bladeLogoText = mode switch
        {
            BladeLogoMode.Off => AppStrings.Text("Text_39B523BD"),
            BladeLogoMode.Static => AppStrings.Text("Text_6295D9CB"),
            BladeLogoMode.Breathing => AppStrings.Text("Text_7EDA32B9"),
            _ => "--",
        };
        _bladeLogoIndex = Array.IndexOf(BladeLogoModes, mode);
        if (confirm)
        {
            _confirmedBladeLogoIndex = _bladeLogoIndex;
        }
    }

    internal void SetLogoUnavailable()
    {
        _bladeLogoText = "--";
        _bladeLogoIndex = -1;
        _confirmedBladeLogoIndex = -1;
    }

    private static readonly int[] TimeToDimPresetSeconds = [15, 30, 60, 120];

    /// <summary>Preset delays plus the firmware's own value when it is not one of them.</summary>
    internal IReadOnlyList<int> TimeToDimSeconds =>
        _bladeTimeToDim is { Seconds: > 0 } state &&
        !TimeToDimPresetSeconds.Contains(state.Seconds)
            ? [.. TimeToDimPresetSeconds, state.Seconds]
            : TimeToDimPresetSeconds;

    internal int ConfirmedTimeToDimIndex =>
        _bladeTimeToDim is { Seconds: > 0 } state
            ? TimeToDimSeconds.ToList().IndexOf(state.Seconds)
            : -1;

    internal void SetAutoSleep(bool? enabled, bool writable)
    {
        _bladeAutoSleepEnabled = enabled;
        _bladeAutoSleepSelection = enabled ?? false;
        _bladeAutoSleepWritable = writable;
    }

    internal void SetTimeToDim(BladeTimeToDimTelemetry? state, bool writable)
    {
        _bladeTimeToDim = state;
        _bladeTimeToDimWritable = writable;
        _bladeTimeToDimIndex = state is { Seconds: > 0 } value
            ? TimeToDimSeconds.ToList().IndexOf(value.Seconds)
            : -1;
    }

    internal void SetIndicatorLed(bool? enabled, bool writable)
    {
        _bladeIndicatorLedEnabled = enabled;
        _bladeIndicatorLedSelection = enabled ?? false;
        _bladeIndicatorLedWritable = writable;
    }

    internal void SetGpuCardDetection(BladeGpuCardDetectionTelemetry? state, bool writable)
    {
        _bladeGpuCardDetection = state;
        _bladeGpuCardDetectionSelection = state?.Enabled ?? false;
        _bladeGpuCardDetectionWritable = writable;
    }
}
