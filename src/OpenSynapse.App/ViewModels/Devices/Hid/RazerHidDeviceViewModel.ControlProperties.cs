using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    public Visibility ScrollVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.ScrollAccelerationRead,
        RazerHidBackendCapability.ScrollAccelerationWrite,
        RazerHidBackendCapability.SmartReelRead,
        RazerHidBackendCapability.SmartReelWrite,
        RazerHidBackendCapability.SmartReelThresholdRead,
        RazerHidBackendCapability.SmartReelThresholdWrite,
        RazerHidBackendCapability.ScrollModeRead,
        RazerHidBackendCapability.ScrollModeWrite,
        RazerHidBackendCapability.ScrollFreeNotchedModeRead,
        RazerHidBackendCapability.ScrollFreeNotchedModeWrite,
        RazerHidBackendCapability.ScrollTactileModeRead,
        RazerHidBackendCapability.ScrollTactileModeWrite,
        RazerHidBackendCapability.ScrollAccelerationLevelRead,
        RazerHidBackendCapability.ScrollAccelerationLevelWrite,
        RazerHidBackendCapability.LkScrollWheelModeRead,
        RazerHidBackendCapability.LkScrollWheelModeWrite));
    public Visibility ScrollModeVisibility => Visibility.Collapsed;
    public Visibility ScrollModeWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.ScrollModeWrite));
    public Visibility ScrollAccelerationVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.ScrollAccelerationRead, RazerHidBackendCapability.ScrollAccelerationWrite));
    public Visibility ScrollAccelerationWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.ScrollAccelerationWrite));
    public Visibility SmartReelVisibility => VisibleWhen(UsesIndependentSmartReel && HasSmartReel);
    private bool UsesScrollLevelPresets => RazerMouseFeatureCatalog.SupportsScrollLevels(Connection.Definition.ProductId);
    public int ScrollLevelMinimum => UsesScrollLevelPresets ? 1 : 0;
    public int ScrollLevelMaximum => UsesScrollLevelPresets ? 3 : 255;
    public Visibility ScrollLevelPresetVisibility => VisibleWhen(UsesScrollLevelPresets);
    public Visibility ScrollRawLevelVisibility => VisibleWhen(!UsesScrollLevelPresets);
    public IReadOnlyList<string> ScrollLevelOptions =>
        [AppStrings.Text("RazerHidSmartTrackingLow"), AppStrings.Text("RazerHidSmartTrackingMedium"), AppStrings.Text("RazerHidSmartTrackingHigh")];
    public int ScrollAccelerationLevelIndex
    {
        get => ScrollAccelerationLevel - 1;
        set { if (value is >= 0 and <= 2) ScrollAccelerationLevel = (byte)(value + 1); }
    }
    public int SmartReelLevelIndex
    {
        get => SmartReelThreshold is >= 1 and <= 3 ? SmartReelThreshold - 1 : -1;
        set { if (UsesScrollLevelPresets && value is >= 0 and <= 2) SmartReelThreshold = (byte)(value + 1); }
    }
    public Visibility SmartReelWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.SmartReelWrite));
    public Visibility SmartReelThresholdVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.SmartReelThresholdRead, RazerHidBackendCapability.SmartReelThresholdWrite));
    public Visibility SmartReelThresholdWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.SmartReelThresholdWrite));
    public Visibility ScrollFreeNotchedModeVisibility => Visibility.Collapsed;
    public Visibility ScrollFreeNotchedModeWriteVisibility =>
        VisibleWhen(Has(RazerHidBackendCapability.ScrollFreeNotchedModeWrite));
    public Visibility ScrollAccelerationLevelVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.ScrollAccelerationLevelRead, RazerHidBackendCapability.ScrollAccelerationLevelWrite));
    public Visibility ScrollAccelerationLevelWriteVisibility =>
        VisibleWhen(Has(RazerHidBackendCapability.ScrollAccelerationLevelWrite));
    public IReadOnlyList<string> ScrollFreeNotchedModeTexts { get; } =
        [AppStrings.Text("RazerHidScrollNotchedMode"), AppStrings.Text("RazerHidScrollFreeSpinMode")];
    public bool IsScrollLoading { get => _isScrollLoading; private set => SetBusy(ref _isScrollLoading, value, nameof(CanEditSmartReelThreshold), canWriteProperty: nameof(CanWriteSmartReelThreshold)); }
    public byte ScrollMode { get => _scrollMode; set => SetField(ref _scrollMode, value); }
    public bool ScrollAccelerationEnabled { get => _scrollAccelerationEnabled; set => SetField(ref _scrollAccelerationEnabled, value); }
    public bool SmartReelEnabled { get => _smartReelEnabled; set => SetField(ref _smartReelEnabled, value); }
    public byte SmartReelThreshold
    {
        get => _smartReelThreshold;
        set
        {
            if (!SetField(ref _smartReelThreshold, value)) return;
            OnPropertyChanged(nameof(SmartReelLevelIndex));
            OnPropertyChanged(nameof(CanEditSmartReelThreshold));
        }
    }
    public int ScrollFreeNotchedModeIndex
    {
        get => _scrollFreeNotchedModeIndex;
        set => SetField(ref _scrollFreeNotchedModeIndex, value);
    }
    public byte ScrollAccelerationLevel
    {
        get => _scrollAccelerationLevel;
        set { if (SetField(ref _scrollAccelerationLevel, value)) OnPropertyChanged(nameof(ScrollAccelerationLevelIndex)); }
    }
    public bool IsScrollFreeNotchedBusy { get => _isScrollFreeNotchedBusy; private set => SetBusy(ref _isScrollFreeNotchedBusy, value, nameof(CanEditScrollFreeNotched), nameof(CanWriteScrollFreeNotched)); }
    public bool IsScrollAccelerationLevelBusy { get => _isScrollAccelerationLevelBusy; private set => SetBusy(ref _isScrollAccelerationLevelBusy, value, nameof(CanEditScrollAccelerationLevel), nameof(CanWriteScrollAccelerationLevel)); }
    public bool IsScrollModeBusy { get => _isScrollModeBusy; private set => SetBusy(ref _isScrollModeBusy, value, nameof(CanEditScrollMode), nameof(CanWriteScrollMode)); }
    public bool IsScrollAccelerationBusy { get => _isScrollAccelerationBusy; private set => SetBusy(ref _isScrollAccelerationBusy, value, nameof(CanEditScrollAcceleration), nameof(CanWriteScrollAcceleration)); }
    public bool IsSmartReelBusy { get => _isSmartReelBusy; private set => SetBusy(ref _isSmartReelBusy, value, nameof(CanEditSmartReel), nameof(CanWriteSmartReel)); }
    public bool IsSmartReelThresholdBusy { get => _isSmartReelThresholdBusy; private set => SetBusy(ref _isSmartReelThresholdBusy, value, nameof(CanEditSmartReelThreshold), canWriteProperty: nameof(CanWriteSmartReelThreshold)); }
    public bool CanWriteScrollFreeNotched => CanUse(RazerHidBackendCapability.ScrollFreeNotchedModeWrite) && !IsScrollFreeNotchedBusy;
    public bool CanWriteScrollAccelerationLevel => CanUse(RazerHidBackendCapability.ScrollAccelerationLevelWrite) && !IsScrollAccelerationLevelBusy;
    public bool CanWriteScrollMode => CanUse(RazerHidBackendCapability.ScrollModeWrite) && !IsScrollModeBusy;
    public bool CanWriteScrollAcceleration => CanUse(RazerHidBackendCapability.ScrollAccelerationWrite) && !IsScrollAccelerationBusy;
    public bool CanWriteSmartReel => CanUse(RazerHidBackendCapability.SmartReelWrite) && !IsSmartReelBusy;
    public bool CanWriteSmartReelThreshold => CanUse(RazerHidBackendCapability.SmartReelThresholdWrite) && !IsSmartReelThresholdBusy && !IsScrollLoading;
    public bool CanEditScrollFreeNotched => CanUse(RazerHidBackendCapability.ScrollFreeNotchedModeWrite);
    public bool CanEditScrollAccelerationLevel => CanUse(RazerHidBackendCapability.ScrollAccelerationLevelWrite);
    public bool CanEditScrollMode => CanUse(RazerHidBackendCapability.ScrollModeWrite);
    public bool CanEditScrollAcceleration => CanUse(RazerHidBackendCapability.ScrollAccelerationWrite);
    public bool CanEditSmartReel => CanUse(RazerHidBackendCapability.SmartReelWrite);
    public bool CanEditSmartReelThreshold => CanWriteSmartReelThreshold && (!UsesScrollLevelPresets || SmartReelLevelIndex >= 0);

    public Visibility KeyswitchVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.KeyswitchOptimizationRead,
        RazerHidBackendCapability.KeyswitchOptimizationWrite));
    public Visibility KeyswitchWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.KeyswitchOptimizationWrite));
    public IReadOnlyList<RazerHidKeyswitchOptimization> KeyswitchOptions { get; } =
        Enum.GetValues<RazerHidKeyswitchOptimization>();
    public IReadOnlyList<string> KeyswitchOptionTexts =>
        [AppStrings.Text("RazerHidKeyswitchTyping"), AppStrings.Text("RazerHidKeyswitchGaming")];
    public int KeyswitchOptimizationIndex
    {
        get => (int)KeyswitchOptimization;
        set
        {
            if (Enum.IsDefined((RazerHidKeyswitchOptimization)value))
                KeyswitchOptimization = (RazerHidKeyswitchOptimization)value;
        }
    }
    public RazerHidKeyswitchOptimization KeyswitchOptimization
    {
        get => _keyswitchOptimization;
        set
        {
            if (SetField(ref _keyswitchOptimization, value)) OnPropertyChanged(nameof(KeyswitchOptimizationIndex));
        }
    }
    public bool IsKeyswitchLoading { get => _isKeyswitchLoading; private set => SetField(ref _isKeyswitchLoading, value); }
    public bool IsKeyswitchBusy { get => _isKeyswitchBusy; private set => SetBusy(ref _isKeyswitchBusy, value, nameof(CanEditKeyswitch), nameof(CanWriteKeyswitch)); }
    public bool CanWriteKeyswitch => CanUse(RazerHidBackendCapability.KeyswitchOptimizationWrite) && !IsKeyswitchBusy;
    public bool CanEditKeyswitch => CanUse(RazerHidBackendCapability.KeyswitchOptimizationWrite);

    public Visibility HyperPollingVisibility => VisibleWhen(HasAny(
        RazerHidBackendCapability.HyperPollingIndicatorWrite,
        RazerHidBackendCapability.HyperPollingPairWrite,
        RazerHidBackendCapability.HyperPollingUnpairWrite));
    public Visibility HyperPollingIndicatorVisibility => VisibleWhen(Has(RazerHidBackendCapability.HyperPollingIndicatorWrite));
    public Visibility HyperPollingPairVisibility => VisibleWhen(Has(RazerHidBackendCapability.HyperPollingPairWrite));
    public Visibility HyperPollingUnpairVisibility => VisibleWhen(Has(RazerHidBackendCapability.HyperPollingUnpairWrite));
    public IReadOnlyList<string> HyperPollingIndicatorOptions =>
    [
        AppStrings.Text("HyperPollingIndicatorConnection"),
        AppStrings.Text("HyperPollingIndicatorBattery"),
        AppStrings.Text("HyperPollingIndicatorWarning"),
    ];
    public byte HyperPollingIndicatorMode
    {
        get => _hyperPollingIndicatorMode;
        set
        {
            if (SetField(ref _hyperPollingIndicatorMode, value)) OnPropertyChanged(nameof(HyperPollingIndicatorIndex));
        }
    }
    public int HyperPollingIndicatorIndex
    {
        get => HyperPollingIndicatorMode - 1;
        set
        {
            if (value is < 0 or >= 3 || value == HyperPollingIndicatorMode - 1) return;
            _hyperPollingIndicatorLoaded = true;
            HyperPollingIndicatorMode = (byte)(value + 1);
        }
    }
    public bool IsHyperPollingBusy
    {
        get => _isHyperPollingBusy;
        private set
        {
            if (!SetField(ref _isHyperPollingBusy, value)) return;
            OnPropertyChanged(nameof(CanUseHyperPolling));
            OnPropertyChanged(nameof(CanSetHyperPollingIndicator));
            OnPropertyChanged(nameof(CanPairHyperPolling));
            OnPropertyChanged(nameof(CanUnpairHyperPolling));
        }
    }
    public bool CanUseHyperPolling => CanWrite && !IsHyperPollingBusy;
    public bool CanSetHyperPollingIndicator => CanUseHyperPolling && Has(RazerHidBackendCapability.HyperPollingIndicatorWrite);
    public bool CanPairHyperPolling => CanUseHyperPolling && Has(RazerHidBackendCapability.HyperPollingPairWrite);
    public bool CanUnpairHyperPolling => CanUseHyperPolling && Has(RazerHidBackendCapability.HyperPollingUnpairWrite);
}
