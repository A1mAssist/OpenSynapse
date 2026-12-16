using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using OpenSynapse.Windows.Sensors;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerControlPodAccessoryViewModel
{
    private static readonly int[] DialModeValues = [0, 16, 17, 18, 19, 20, 21, 22, 23];
    private static readonly string[] DialModeResourceKeys =
    [
        "OledDialModeVolume",
        "OledDialModeAudioEq",
        "OledDialModeHapticLevel",
        "OledDialModeInputSource",
        "OledDialModeMicSidetone",
        "OledDialModeGameChat",
        "OledDialModeChromaBrightness",
        "OledDialModeOledBrightness",
        "OledDialModeHapticProfile",
    ];

    private bool _hasAdvancedHome;
    private bool _hasAdvancedAnimation;
    private bool _hasAdvancedImage;
    private bool _hasAdvancedDialMode;
    private bool _hasAdvancedDialState;
    private string _advancedError = string.Empty;
    private byte[] _animationStates = new byte[6];
    private byte[] _imageStates = new byte[10];
    private byte[] _dialStates = new byte[9];
    private int _homeTypeIndex;
    private int _homeSlotIndex;
    private int _animationSlotIndex;
    private int _imageSlotIndex;
    private int _dialModeIndex;
    private int _dialSlotIndex;
    private int _bannerImageState;
    private int _bannerPosition;
    private int _bannerScrollDirection;
    private int _bannerImageIndex;
    private int _visualizerState;
    private int _visualizerType;
    private int _mediaInformationState;
    private int _audioPosition;
    private int _systemInfoInterval = 5;
    private int _systemInfoTemperatureFormatIndex;
    private int _systemInfoTimeFormatIndex;
    private int _systemInfoNotificationFlags = 8;

    internal IPerformanceMonitor? PerformanceMonitor { get; set; }
    public OledContentViewModel OledContent { get; }
    internal Func<Action<HeadsetProfileSettings>, CancellationToken, Task<bool>>? PersistSettings { get; set; }

    public IReadOnlyList<string> AdvancedHomeTypes => OledDisplayOptions.HomeTypes;
    public IReadOnlyList<string> AdvancedDialModes { get; } =
        DialModeResourceKeys.Select(AppStrings.Text).ToArray();
    public IReadOnlyList<string> AdvancedSlots01_06 => OledDisplayOptions.AnimationSlots;
    public IReadOnlyList<string> AdvancedSlots01_10 => OledDisplayOptions.ImageSlots;
    public IReadOnlyList<string> AdvancedBannerImageStates => OledDisplayOptions.Toggle;
    public IReadOnlyList<string> AdvancedBannerPositions => OledDisplayOptions.TopBottom;
    public IReadOnlyList<string> AdvancedBannerScrollDirections => OledDisplayOptions.ScrollDirections;
    public IReadOnlyList<string> AdvancedBannerImageOptions => OledDisplayOptions.BannerImages;
    public IReadOnlyList<string> AdvancedVisualizerStates => OledDisplayOptions.Toggle;
    public IReadOnlyList<string> AdvancedVisualizerTypes => OledDisplayOptions.VisualizerTypes;
    public IReadOnlyList<string> AdvancedMediaInformationStates => OledDisplayOptions.Toggle;
    public IReadOnlyList<string> AdvancedAudioPositions => OledDisplayOptions.TopBottom;
    public IReadOnlyList<string> AdvancedTimeFormatOptions => OledDisplayOptions.TimeFormats;
    public IReadOnlyList<string> AdvancedTemperatureFormatOptions => OledDisplayOptions.TemperatureFormats;
    public IReadOnlyList<OledSystemInfoSlotViewModel> AdvancedSystemInfoSlots { get; } =
        Enumerable.Range(1, RazerOledProfileCodec.SystemInfoItemCount)
            .Select(index => new OledSystemInfoSlotViewModel(index))
            .ToArray();

    internal bool HasAdvancedState => _hasAdvancedHome || _hasAdvancedAnimation ||
        _hasAdvancedImage || _hasAdvancedDialMode || _hasAdvancedDialState;

    public Microsoft.UI.Xaml.Visibility AdvancedVisibility =>
        _isKraken && HasAdvancedState
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility HomeLayoutVisibility => _hasAdvancedHome
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility AnimationStateVisibility => _hasAdvancedAnimation
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility ImageStateVisibility => _hasAdvancedImage
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility DialModeVisibility => _hasAdvancedDialMode
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility DialStateVisibility => _hasAdvancedDialState
        ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility AnimationHomeSlotVisibility =>
        _hasAdvancedHome && AdvancedHomeTypeIndex == 0
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility ImageHomeSlotVisibility =>
        _hasAdvancedHome && AdvancedHomeTypeIndex == 1
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility BannerVisibility =>
        _hasAdvancedHome && AdvancedHomeTypeIndex == 2
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility VisualizerVisibility =>
        _hasAdvancedHome && AdvancedHomeTypeIndex == 5
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility SystemInfoVisibility =>
        _hasAdvancedHome && AdvancedHomeTypeIndex == 6
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility PublishSystemInfoVisibility =>
        _hasAdvancedHome && AdvancedHomeTypeIndex == 6 && PerformanceMonitor is not null
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public bool CanEditAdvanced => CanEdit && IsKrakenOled && _service is not null;

    public int AdvancedHomeTypeIndex
    {
        get => _homeTypeIndex;
        set
        {
            if (!SetField(ref _homeTypeIndex, Math.Clamp(value, 0, 7))) return;
            if (_homeTypeIndex != RazerOledProfileCodec.Image && _homeSlotIndex > 5)
            {
                _homeSlotIndex = 5;
                OnPropertyChanged(nameof(AdvancedHomeSlotIndex));
            }
            OnPropertyChanged(nameof(AnimationHomeSlotVisibility));
            OnPropertyChanged(nameof(ImageHomeSlotVisibility));
            OnPropertyChanged(nameof(BannerVisibility));
            OnPropertyChanged(nameof(VisualizerVisibility));
            OnPropertyChanged(nameof(SystemInfoVisibility));
            OnPropertyChanged(nameof(PublishSystemInfoVisibility));
            OledContent?.RefreshCapability();
        }
    }
    public int AdvancedHomeSlotIndex
    {
        get => _homeSlotIndex;
        set => SetField(ref _homeSlotIndex, Math.Clamp(value, 0, 9));
    }
    public int AdvancedAnimationSlotIndex
    {
        get => _animationSlotIndex;
        set
        {
            if (SetField(ref _animationSlotIndex, Math.Clamp(value, 0, 5)))
                OnPropertyChanged(nameof(AdvancedAnimationSlotEnabled));
        }
    }
    public bool AdvancedAnimationSlotEnabled
    {
        get => _animationStates[_animationSlotIndex] != 0;
        set
        {
            var normalized = (byte)(value ? 1 : 0);
            if (_animationStates[_animationSlotIndex] == normalized) return;
            _animationStates[_animationSlotIndex] = normalized;
            OnPropertyChanged();
        }
    }
    public int AdvancedImageSlotIndex
    {
        get => _imageSlotIndex;
        set
        {
            if (SetField(ref _imageSlotIndex, Math.Clamp(value, 0, 9)))
                OnPropertyChanged(nameof(AdvancedImageSlotEnabled));
        }
    }
    public bool AdvancedImageSlotEnabled
    {
        get => _imageStates[_imageSlotIndex] != 0;
        set
        {
            var normalized = (byte)(value ? 1 : 0);
            if (_imageStates[_imageSlotIndex] == normalized) return;
            _imageStates[_imageSlotIndex] = normalized;
            OnPropertyChanged();
        }
    }
    public int AdvancedBannerImageState
    {
        get => _bannerImageState;
        set => SetField(ref _bannerImageState, Math.Clamp(value, 0, 1));
    }
    public int AdvancedBannerPosition
    {
        get => _bannerPosition;
        set => SetField(ref _bannerPosition, Math.Clamp(value, 0, 1));
    }
    public int AdvancedBannerScrollDirection
    {
        get => _bannerScrollDirection;
        set => SetField(ref _bannerScrollDirection, Math.Clamp(value, 0, 3));
    }
    public int AdvancedBannerImageIndex
    {
        get => _bannerImageIndex;
        set => SetField(ref _bannerImageIndex, Math.Clamp(value, 0, 7));
    }
    public int AdvancedVisualizerState
    {
        get => _visualizerState;
        set
        {
            if (!SetField(ref _visualizerState, Math.Clamp(value, 0, 1))) return;
            OledContent?.RefreshCapability();
        }
    }
    public int AdvancedVisualizerType
    {
        get => _visualizerType;
        set => SetField(ref _visualizerType, Math.Clamp(value, 0, 2));
    }
    public int AdvancedMediaInformationState
    {
        get => _mediaInformationState;
        set
        {
            if (!SetField(ref _mediaInformationState, Math.Clamp(value, 0, 1))) return;
            OledContent?.RefreshCapability();
        }
    }
    public int AdvancedAudioPosition
    {
        get => _audioPosition;
        set => SetField(ref _audioPosition, Math.Clamp(value, 0, 1));
    }
    public int AdvancedDialModeIndex
    {
        get => _dialModeIndex;
        set => SetField(ref _dialModeIndex, Math.Clamp(value, 0, DialModeValues.Length - 1));
    }
    public int AdvancedDialSlotIndex
    {
        get => _dialSlotIndex;
        set
        {
            if (SetField(ref _dialSlotIndex, Math.Clamp(value, 0, 8)))
                OnPropertyChanged(nameof(AdvancedDialSlotEnabled));
        }
    }
    public bool AdvancedDialSlotEnabled
    {
        get => _dialStates[_dialSlotIndex] != 0;
        set
        {
            var normalized = (byte)(value ? 1 : 0);
            if (_dialStates[_dialSlotIndex] == normalized) return;
            _dialStates[_dialSlotIndex] = normalized;
            OnPropertyChanged();
        }
    }
    public int AdvancedSystemInfoInterval
    {
        get => _systemInfoInterval;
        set => SetField(ref _systemInfoInterval, Math.Clamp(value, 0, 255));
    }
    public int AdvancedSystemInfoNotificationFlags
    {
        get => _systemInfoNotificationFlags;
        set => SetField(ref _systemInfoNotificationFlags, Math.Clamp(value, 0, 15));
    }
    public int AdvancedSystemInfoTemperatureFormatIndex
    {
        get => _systemInfoTemperatureFormatIndex;
        set => SetField(ref _systemInfoTemperatureFormatIndex, Math.Clamp(value, 0, 1));
    }
    public int AdvancedSystemInfoTimeFormatIndex
    {
        get => _systemInfoTimeFormatIndex;
        set => SetField(ref _systemInfoTimeFormatIndex, Math.Clamp(value, 0, 1));
    }

    private OledContentCapability BuildOledContentCapability()
    {
        var visible = _isKraken && _service is not null && _isConnected;
        var uploadSupported = visible && _service!.SupportsOledImageContent;
        var liveAvailable = visible && PerformanceMonitor is not null;
        var liveReady = liveAvailable && _hasAdvancedHome &&
            _homeTypeIndex == RazerOledProfileCodec.SystemInfo;
        return new OledContentCapability(
            visible,
            visible && CanEditAdvanced,
            uploadSupported,
            visible && !uploadSupported ? AppStrings.Text("OledFlashUnavailable") : null,
            liveAvailable,
            liveReady,
            !visible
                ? null
                : !liveAvailable
                    ? AppStrings.Text("OledLiveSystemInfoUnavailable")
                    : !liveReady
                        ? AppStrings.Text("OledLiveSystemInfoEnableLayout")
                        : null,
            AudioHardwareSupported: false,
            AudioLayoutReady: false,
            AudioHint: visible ? AppStrings.Text("OledAudioMeterUnsupported") : null,
            MediaInformationEnabled: AdvancedMediaInformationState == 1);
    }

    private async Task RefreshAdvancedAsync(CancellationToken cancellationToken)
    {
        _advancedError = string.Empty;
        _hasAdvancedHome = false;
        _hasAdvancedAnimation = false;
        _hasAdvancedImage = false;
        _hasAdvancedDialMode = false;
        _hasAdvancedDialState = false;
        if (!_isKraken || _service is null)
        {
            OledContent?.RefreshCapability();
            return;
        }
        try
        {
            var state = await _service.ReadAdvancedStateAsync(cancellationToken).ConfigureAwait(false);
            if (state.HomeScreenParameter is { Length: > 0 } raw)
            {
                try
                {
                    var decoded = RazerOledProfileCodec.DecodeHomeScreenParameter(raw, billie: true);
                    _hasAdvancedHome = true;
                    LoadAdvancedUi(decoded);
                }
                catch (InvalidDataException exception)
                {
                    _advancedError = $"home parameter: {exception.Message}";
                }
            }
            else if (state.HomeScreenType is { } type)
            {
                _homeTypeIndex = type;
                _advancedError = AppendError(
                    _advancedError,
                    "home layout: the device returned only the home-screen type, not its editable parameters.");
            }

            if (state.AnimationStates is { Length: 6 } animation)
            {
                _hasAdvancedAnimation = true;
                _animationStates = animation.ToArray();
            }
            if (state.ImageStates is { Length: 10 } image)
            {
                _hasAdvancedImage = true;
                _imageStates = image.ToArray();
            }
            if (state.DialActiveMode is { } mode)
            {
                var index = Array.IndexOf(DialModeValues, (int)mode);
                if (index >= 0)
                {
                    _hasAdvancedDialMode = true;
                    _dialModeIndex = index;
                }
                else
                {
                    _advancedError = AppendError(_advancedError,
                        $"command dial active mode: unknown value 0x{mode:X2}");
                }
            }
            if (state.DialModeStates is { Length: 9 } dial)
            {
                _hasAdvancedDialState = true;
                _dialStates = dial.ToArray();
            }
            if (state.Errors.Count > 0)
                _advancedError = AppendError(_advancedError, string.Join("; ", state.Errors));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _advancedError = exception.Message;
        }
        OnPropertyChanged(nameof(AdvancedVisibility));
        OnPropertyChanged(nameof(HasAdvancedState));
        OnPropertyChanged(string.Empty);
        OledContent?.RefreshCapability();
    }

    private static string AppendError(string existing, string error) =>
        string.IsNullOrWhiteSpace(existing) ? error : $"{existing}; {error}";

    private OledProfileSettings CaptureCurrentSelections()
    {
        var settings = new OledProfileSettings();
        if (_hasBrightness) settings.Brightness = (int)Math.Round(Brightness);
        if (_hasLanguage) settings.Language = LanguageIndex;
        if (_hasTimeToHome && (!_isKraken || IsSupportedKrakenChoice(TimeToHomeMinutes)))
            settings.TimeToHome = TimeToHomeMinutes;
        if (_hasTimeToDim && (!_isKraken || IsSupportedKrakenChoice(TimeToDimMinutes)))
            settings.TimeToDim = TimeToDimMinutes;
        if (_hasScreensaver)
        {
            settings.ScreensaverEnabled = ScreensaverMode != 0;
            settings.ScreensaverItem = ScreensaverItem;
        }
        if (_hasHomeItem) settings.HomeScreenActiveItem = HomeScreenActiveItem;
        if (_hasAdvancedAnimation) settings.AnimationStates = _animationStates.ToArray();
        if (_hasAdvancedImage) settings.ImageStates = _imageStates.ToArray();
        if (_hasAdvancedHome)
        {
            settings.HomeScreenType = AdvancedHomeTypeIndex;
            switch (AdvancedHomeTypeIndex)
            {
                case RazerOledProfileCodec.Animation:
                case RazerOledProfileCodec.Image:
                    settings.HomeScreenSlot = AdvancedHomeSlotIndex;
                    break;
                case RazerOledProfileCodec.BannerText:
                    settings.BannerImageState = AdvancedBannerImageState;
                    settings.BannerPosition = AdvancedBannerPosition;
                    settings.BannerScrollDirection = AdvancedBannerScrollDirection;
                    settings.BannerImageIndex = AdvancedBannerImageIndex;
                    break;
                case RazerOledProfileCodec.AudioDisplay:
                    settings.VisualizerState = AdvancedVisualizerState;
                    settings.VisualizerType = AdvancedVisualizerType;
                    settings.MediaInformationState = AdvancedMediaInformationState;
                    settings.AudioPosition = AdvancedAudioPosition;
                    break;
                case RazerOledProfileCodec.SystemInfo:
                    settings.SystemInfoItemTypes =
                        AdvancedSystemInfoSlots.Select(slot => slot.TypeIndex).ToArray();
                    settings.SystemInfoItemPositions = AdvancedSystemInfoSlots
                        .SelectMany(slot => new[]
                        {
                            (int)Math.Round(slot.X),
                            (int)Math.Round(slot.Y),
                        })
                        .ToArray();
                    settings.SystemInfoSlideSwitchInterval = AdvancedSystemInfoInterval;
                    settings.SystemInfoTemperatureFormat = AdvancedSystemInfoTemperatureFormatIndex;
                    settings.SystemInfoNotificationFlags = AdvancedSystemInfoNotificationFlags;
                    settings.SystemInfoTimeFormat =
                        OledDisplayOptions.ToTimeFormatWire(AdvancedSystemInfoTimeFormatIndex);
                    break;
            }
        }
        if (_hasAdvancedDialMode) settings.DialActiveMode = DialModeValues[AdvancedDialModeIndex];
        if (_hasAdvancedDialState) settings.DialModeStates = _dialStates.ToArray();
        return settings;
    }

    private void LoadAdvancedUi(OledProfileSettings settings)
    {
        if (settings.HomeScreenType is { } type) AdvancedHomeTypeIndex = type;
        if (settings.HomeScreenSlot is { } slot) AdvancedHomeSlotIndex = slot;
        if (settings.BannerImageState is { } bannerState) AdvancedBannerImageState = bannerState;
        if (settings.BannerPosition is { } position) AdvancedBannerPosition = position;
        if (settings.BannerScrollDirection is { } direction) AdvancedBannerScrollDirection = direction;
        if (settings.BannerImageIndex is { } bannerIndex) AdvancedBannerImageIndex = bannerIndex;
        if (settings.VisualizerState is { } visualizer) AdvancedVisualizerState = visualizer;
        if (settings.VisualizerType is { } visualizerType) AdvancedVisualizerType = visualizerType;
        if (settings.MediaInformationState is { } media) AdvancedMediaInformationState = media;
        if (settings.AudioPosition is { } audioPosition) AdvancedAudioPosition = audioPosition;
        if (settings.AnimationStates is { Length: 6 } animation) _animationStates = animation.ToArray();
        if (settings.ImageStates is { Length: 10 } images) _imageStates = images.ToArray();
        if (settings.DialModeStates is { Length: 9 } dial) _dialStates = dial.ToArray();
        if (settings.DialActiveMode is { } mode)
        {
            var index = Array.IndexOf(DialModeValues, mode);
            if (index >= 0) AdvancedDialModeIndex = index;
        }
        if (settings.SystemInfoSlideSwitchInterval is { } interval) AdvancedSystemInfoInterval = interval;
        if (settings.SystemInfoTemperatureFormat is { } tempFormat)
            AdvancedSystemInfoTemperatureFormatIndex = tempFormat;
        if (settings.SystemInfoNotificationFlags is { } notifications)
            AdvancedSystemInfoNotificationFlags = notifications;
        if (OledDisplayOptions.ToTimeFormatOption(settings.SystemInfoTimeFormat) is { } timeFormat)
            AdvancedSystemInfoTimeFormatIndex = timeFormat;
        if (settings.SystemInfoItemTypes is { Length: 6 } types &&
            settings.SystemInfoItemPositions is { Length: 12 } positions)
        {
            for (var index = 0; index < AdvancedSystemInfoSlots.Count; index++)
            {
                AdvancedSystemInfoSlots[index].Load(
                    types[index], positions[index * 2], positions[index * 2 + 1]);
            }
        }
        OnPropertyChanged(nameof(AdvancedHomeTypeIndex));
        OnPropertyChanged(nameof(AdvancedHomeSlotIndex));
        OnPropertyChanged(nameof(AdvancedAnimationSlotEnabled));
        OnPropertyChanged(nameof(AdvancedImageSlotEnabled));
        OnPropertyChanged(nameof(AdvancedDialSlotEnabled));
    }

    private static void EnsureCanRestore(
        OledProfileSettings target,
        RazerControlPodState previous,
        RazerBillieOledAdvancedState previousAdvanced)
    {
        void Required(bool present, string label)
        {
            if (!present)
                throw new InvalidDataException(
                    $"Cannot change OLED {label}: the current hardware value was not available for rollback.");
        }

        if (target.Brightness is not null) Required(previous.Brightness is not null, "brightness");
        if (target.Language is not null) Required(previous.Language is not null, "language");
        if (target.TimeToHome is { } home)
        {
            Required(IsSupportedKrakenChoice(home),
                "return-to-home timer (documented choices are 1 through 4)");
            Required(previous.TimeToHomeMinutes is not null, "return-to-home timer");
            if (previous.TimeToHomeMinutes != home)
                Required(previous.TimeToHomeMinutes is { } oldHome &&
                    IsSupportedKrakenChoice(oldHome),
                    "return-to-home timer (unknown original value cannot be restored)");
        }
        if (target.TimeToDim is { } dim)
        {
            Required(IsSupportedKrakenChoice(dim),
                "dim timer (documented choices are 1 through 4)");
            Required(previous.TimeToDimMinutes is not null, "dim timer");
            if (previous.TimeToDimMinutes != dim)
                Required(previous.TimeToDimMinutes is { } oldDim &&
                    IsSupportedKrakenChoice(oldDim),
                    "dim timer (unknown original value cannot be restored)");
        }
        if (target.ScreensaverEnabled is not null)
        {
            Required(previous.Screensaver is not null, "screensaver");
            if (target.ScreensaverEnabled == true)
            {
                Required(target.ScreensaverItem is >= 0 and <= 2,
                    "screensaver item (documented choices are 0 through 2)");
            }
        }
        if (target.HomeScreenActiveItem is not null)
            Required(previous.HomeScreenActiveItem is not null, "active home item");
        if (target.AnimationStates is not null)
            Required(previousAdvanced.AnimationStates is { Length: 6 }, "animation slots");
        if (target.ImageStates is not null)
            Required(previousAdvanced.ImageStates is { Length: 10 }, "image slots");
        if (target.HomeScreenType is not null)
        {
            Required(previousAdvanced.HomeScreenParameter is { Length: > 0 }, "home layout");
            _ = RazerOledProfileCodec.DecodeHomeScreenParameter(
                previousAdvanced.HomeScreenParameter, billie: true);
        }
        if (target.DialActiveMode is not null)
            Required(previousAdvanced.DialActiveMode is not null, "command dial active mode");
        if (target.DialModeStates is not null)
            Required(previousAdvanced.DialModeStates is { Length: 9 }, "command dial mode state");
    }

    private static byte[]? PrepareTarget(
        OledProfileSettings target,
        RazerControlPodState previous,
        RazerBillieOledAdvancedState previousAdvanced)
    {
        EnsureCanRestore(target, previous, previousAdvanced);
        if (target.HomeScreenType is null) return null;
        var payload = RazerOledProfileCodec.BuildHomeScreenParameter(target, billie: true);
        RazerOledProfileCodec.ValidateHomeScreenParameter(payload, billie: true);
        return payload;
    }

    private static OledProfileSettings CaptureHardwareSnapshot(
        RazerControlPodState basic,
        RazerBillieOledAdvancedState advanced)
    {
        var settings = new OledProfileSettings();
        if (basic.Brightness is >= 0 and <= 100) settings.Brightness = basic.Brightness;
        if (basic.Language is >= 0 and <= 5) settings.Language = basic.Language;
        if (basic.TimeToHomeMinutes is >= 0 and <= 255)
            settings.TimeToHome = basic.TimeToHomeMinutes;
        if (basic.TimeToDimMinutes is >= 0 and <= 255)
            settings.TimeToDim = basic.TimeToDimMinutes;
        if (basic.Screensaver is { Mode: <= 1, Item: <= 2 } saver)
        {
            settings.ScreensaverEnabled = saver.Mode != 0;
            settings.ScreensaverItem = saver.Item;
        }
        if (basic.HomeScreenActiveItem is >= 0 and <= 7)
            settings.HomeScreenActiveItem = basic.HomeScreenActiveItem;
        if (advanced.AnimationStates is { Length: 6 } animation)
            settings.AnimationStates = animation.ToArray();
        if (advanced.ImageStates is { Length: 10 } image)
            settings.ImageStates = image.ToArray();
        if (advanced.DialActiveMode is { } mode) settings.DialActiveMode = mode;
        if (advanced.DialModeStates is { Length: 9 } dial)
            settings.DialModeStates = dial.ToArray();
        if (advanced.HomeScreenParameter is { Length: > 0 } raw)
        {
            var decoded = RazerOledProfileCodec.DecodeHomeScreenParameter(raw, billie: true);
            settings.HomeScreenType = decoded.HomeScreenType;
            settings.HomeScreenSlot = decoded.HomeScreenSlot;
            settings.BannerImageState = decoded.BannerImageState;
            settings.BannerPosition = decoded.BannerPosition;
            settings.BannerScrollDirection = decoded.BannerScrollDirection;
            settings.BannerImageIndex = decoded.BannerImageIndex;
            settings.VisualizerState = decoded.VisualizerState;
            settings.VisualizerType = decoded.VisualizerType;
            settings.MediaInformationState = decoded.MediaInformationState;
            settings.AudioPosition = decoded.AudioPosition;
            settings.SystemInfoItemTypes = decoded.SystemInfoItemTypes?.ToArray();
            settings.SystemInfoItemPositions = decoded.SystemInfoItemPositions?.ToArray();
            settings.SystemInfoSlideSwitchInterval = decoded.SystemInfoSlideSwitchInterval;
            settings.SystemInfoTemperatureFormat = decoded.SystemInfoTemperatureFormat;
            settings.SystemInfoNotificationFlags = decoded.SystemInfoNotificationFlags;
            settings.HardwareHomeScreenParameter = raw.ToArray();
        }
        return settings;
    }

    private async Task WriteBasicChangesAsync(
        RazerControlPodState previous,
        OledProfileSettings target,
        CancellationToken token)
    {
        var service = _service!;
        if (target.Brightness is { } brightness && previous.Brightness != brightness)
            await service.SetBrightnessAsync(brightness, token).ConfigureAwait(false);
        if (target.Language is { } language && previous.Language != language)
            await service.SetLanguageAsync(language, token).ConfigureAwait(false);
        if (target.TimeToHome is { } home && previous.TimeToHomeMinutes != home)
            await service.SetTimeToHomeAsync(home, token).ConfigureAwait(false);
        if (target.TimeToDim is { } dim && previous.TimeToDimMinutes != dim)
            await service.SetTimeToDimAsync(dim, token).ConfigureAwait(false);
        if (target.ScreensaverEnabled is { } screensaverEnabled)
        {
            var mode = screensaverEnabled ? 1 : 0;
            var item = screensaverEnabled ? target.ScreensaverItem ?? 0 : 0;
            if (previous.Screensaver != new RazerControlPodScreensaver((byte)mode, (byte)item))
                await service.SetScreensaverAsync(mode, item, token).ConfigureAwait(false);
        }
        if (target.HomeScreenActiveItem is { } active && previous.HomeScreenActiveItem != active)
            await service.SetHomeScreenActiveItemAsync(active, token).ConfigureAwait(false);
    }

    private async Task WriteAdvancedChangesAsync(
        RazerBillieOledAdvancedState previous,
        OledProfileSettings target,
        byte[]? homePayload,
        CancellationToken token)
    {
        var service = _service!;
        if (target.AnimationStates is { Length: 6 } animation &&
            !animation.AsSpan().SequenceEqual(previous.AnimationStates))
            await service.SetAnimationStatesAsync(animation, token).ConfigureAwait(false);
        if (target.ImageStates is { Length: 10 } images &&
            !images.AsSpan().SequenceEqual(previous.ImageStates))
            await service.SetImageStatesAsync(images, token).ConfigureAwait(false);
        if (homePayload is not null &&
            !homePayload.AsSpan().SequenceEqual(previous.HomeScreenParameter))
            await service.SetHomeScreenParameterAsync(homePayload, token).ConfigureAwait(false);
        if (target.DialActiveMode is { } mode &&
            previous.DialActiveMode != (byte)mode)
            await service.SetCommandDialActiveModeAsync(mode, token).ConfigureAwait(false);
        if (target.DialModeStates is { Length: 9 } dial &&
            !dial.AsSpan().SequenceEqual(previous.DialModeStates))
            await service.SetCommandDialModeStateAsync(dial, token).ConfigureAwait(false);
    }

    private static RazerControlPodState MergeBasicState(
        RazerControlPodState previous,
        OledProfileSettings target)
    {
        var result = previous with
        {
            Brightness = target.Brightness ?? previous.Brightness,
            Language = target.Language ?? previous.Language,
            TimeToHomeMinutes = target.TimeToHome ?? previous.TimeToHomeMinutes,
            TimeToDimMinutes = target.TimeToDim ?? previous.TimeToDimMinutes,
            HomeScreenActiveItem = target.HomeScreenActiveItem ?? previous.HomeScreenActiveItem,
        };
        if (target.ScreensaverEnabled is { } enabled)
        {
            result = result with
            {
                Screensaver = new RazerControlPodScreensaver(
                    enabled ? (byte)1 : (byte)0,
                    enabled ? (byte)(target.ScreensaverItem ?? 0) : (byte)0),
            };
        }
        return result;
    }

    private async Task RestoreHardwareAsync(
        RazerControlPodState previousBasic,
        RazerBillieOledAdvancedState previousAdvanced,
        OledProfileSettings target,
        byte[]? homePayload)
    {
        if (_service is null) return;
        try
        {
            using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var token = recovery.Token;
            var service = _service;

            async Task TryAsync(string label, Func<CancellationToken, Task> action)
            {
                try
                {
                    await action(token).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpected(exception) ||
                    exception is OperationCanceledException)
                {
                    _diagnostic?.Invoke($"Kraken OLED restore {label} failed: {exception.Message}");
                }
            }

            if (target.Brightness is { } brightness &&
                previousBasic.Brightness is { } oldBrightness && brightness != oldBrightness)
                await TryAsync("brightness", ct => service.SetBrightnessAsync(oldBrightness, ct));
            if (target.Language is { } language &&
                previousBasic.Language is { } oldLanguage && language != oldLanguage)
                await TryAsync("language", ct => service.SetLanguageAsync(oldLanguage, ct));
            if (target.TimeToHome is { } home &&
                previousBasic.TimeToHomeMinutes is { } oldHome && home != oldHome)
                await TryAsync("return-to-home timer", ct => service.SetTimeToHomeAsync(oldHome, ct));
            if (target.TimeToDim is { } dim &&
                previousBasic.TimeToDimMinutes is { } oldDim && dim != oldDim)
                await TryAsync("dim timer", ct => service.SetTimeToDimAsync(oldDim, ct));
            if (target.ScreensaverEnabled is { } saver &&
                previousBasic.Screensaver is { } oldSaver)
            {
                var targetMode = saver ? 1 : 0;
                var targetItem = saver ? target.ScreensaverItem ?? 0 : 0;
                if (oldSaver.Mode != targetMode || oldSaver.Item != targetItem)
                    await TryAsync("screensaver", ct =>
                        service.SetScreensaverAsync(oldSaver.Mode, oldSaver.Item, ct));
            }
            if (target.HomeScreenActiveItem is { } active &&
                previousBasic.HomeScreenActiveItem is { } oldActive && active != oldActive)
                await TryAsync("active home item", ct =>
                    service.SetHomeScreenActiveItemAsync(oldActive, ct));

            if (target.AnimationStates is { Length: 6 } animation &&
                previousAdvanced.AnimationStates is { Length: 6 } oldAnimation &&
                !animation.AsSpan().SequenceEqual(oldAnimation))
                await TryAsync("animation slots", ct =>
                    service.SetAnimationStatesAsync(oldAnimation, ct));
            if (target.ImageStates is { Length: 10 } images &&
                previousAdvanced.ImageStates is { Length: 10 } oldImages &&
                !images.AsSpan().SequenceEqual(oldImages))
                await TryAsync("image slots", ct => service.SetImageStatesAsync(oldImages, ct));
            if (homePayload is not null &&
                previousAdvanced.HomeScreenParameter is { Length: > 0 } oldHomeParameter &&
                !homePayload.AsSpan().SequenceEqual(oldHomeParameter))
                await TryAsync("home layout", ct =>
                    service.SetHomeScreenParameterAsync(oldHomeParameter, ct));
            if (target.DialActiveMode is { } mode &&
                previousAdvanced.DialActiveMode is { } oldMode && mode != oldMode)
                await TryAsync("command dial active mode", ct =>
                    service.SetCommandDialActiveModeAsync(oldMode, ct));
            if (target.DialModeStates is { Length: 9 } dial &&
                previousAdvanced.DialModeStates is { Length: 9 } oldDial &&
                !dial.AsSpan().SequenceEqual(oldDial))
                await TryAsync("command dial mode state", ct =>
                    service.SetCommandDialModeStateAsync(oldDial, ct));
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            _diagnostic?.Invoke($"Kraken OLED restore failed: {exception.Message}");
        }
    }

    [NotProfileScoped]
    internal async Task ApplyOledTransactionAsync(CancellationToken cancellationToken)
    {
        if (!_isKraken || _service is null) return;
        IsBusy = true;
        RazerControlPodState? previousBasic = null;
        RazerBillieOledAdvancedState? previousAdvanced = null;
        OledProfileSettings? previousUi = null;
        OledProfileSettings? target = null;
        byte[]? homePayload = null;
        var writesStarted = false;
        try
        {
            previousBasic = await _service.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            previousAdvanced = await _service.ReadAdvancedStateAsync(cancellationToken).ConfigureAwait(false);
            previousUi = CaptureHardwareSnapshot(previousBasic, previousAdvanced);
            target = CaptureCurrentSelections();
            homePayload = PrepareTarget(target, previousBasic, previousAdvanced);
            writesStarted = true;
            await WriteBasicChangesAsync(previousBasic, target, cancellationToken).ConfigureAwait(false);
            await WriteAdvancedChangesAsync(previousAdvanced, target, homePayload, cancellationToken)
                .ConfigureAwait(false);
            if (PersistSettings is not null)
            {
                var saved = await PersistSettings(
                    settings => settings.KrakenOled =
                        OledProfileSettings.Merge(settings.KrakenOled, target),
                    cancellationToken).ConfigureAwait(false);
                if (!saved) throw new IOException(AppStrings.Text("RazerHidSettingProfileSaveFailed"));
            }
            _loadedState = MergeBasicState(previousBasic, target);
            ApplyKrakenOptions(_loadedState);
            LoadBasicUi(target);
            LoadAdvancedUi(target);
            StatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = _krakenChoiceError;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (writesStarted && previousBasic is not null && previousAdvanced is not null &&
                target is not null)
                await RestoreHardwareAsync(previousBasic, previousAdvanced, target, homePayload)
                    .ConfigureAwait(false);
            if (previousUi is not null) RestoreUi(previousUi, previousBasic, previousAdvanced);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (writesStarted && previousBasic is not null && previousAdvanced is not null &&
                target is not null)
                await RestoreHardwareAsync(previousBasic, previousAdvanced, target, homePayload)
                    .ConfigureAwait(false);
            if (previousUi is not null) RestoreUi(previousUi, previousBasic, previousAdvanced);
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
            OledContent?.RefreshCapability();
        }
    }

    private void RestoreUi(
        OledProfileSettings previousUi,
        RazerControlPodState? previousBasic,
        RazerBillieOledAdvancedState? previousAdvanced)
    {
        if (previousBasic is not null)
        {
            _loadedState = previousBasic;
            ApplyKrakenOptions(previousBasic);
        }
        LoadBasicUi(previousUi);
        LoadAdvancedUi(previousUi);
        if (previousAdvanced is not null) _ = previousAdvanced;
        OnPropertyChanged(string.Empty);
    }

    [NotProfileScoped]
    internal async Task ApplyPersistedProfileAsync(
        HeadsetProfileSettings settings,
        CancellationToken cancellationToken = default)
    {
        if (!_isKraken || _service is null || settings.KrakenOled is not { } saved) return;
        IsBusy = true;
        var target = saved.Clone();
        RazerControlPodState? previousBasic = null;
        RazerBillieOledAdvancedState? previousAdvanced = null;
        OledProfileSettings? previousUi = null;
        byte[]? homePayload = null;
        var writesStarted = false;
        var succeeded = false;
        try
        {
            previousBasic = await _service.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            previousAdvanced = await _service.ReadAdvancedStateAsync(cancellationToken).ConfigureAwait(false);
            previousUi = CaptureHardwareSnapshot(previousBasic, previousAdvanced);
            homePayload = PrepareTarget(target, previousBasic, previousAdvanced);
            writesStarted = true;
            await WriteBasicChangesAsync(previousBasic, target, cancellationToken).ConfigureAwait(false);
            await WriteAdvancedChangesAsync(previousAdvanced, target, homePayload, cancellationToken)
                .ConfigureAwait(false);
            _loadedState = MergeBasicState(previousBasic, target);
            ApplyKrakenOptions(_loadedState);
            LoadBasicUi(target);
            LoadAdvancedUi(target);
            ErrorText = string.Empty;
            succeeded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (writesStarted && previousBasic is not null && previousAdvanced is not null)
                await RestoreHardwareAsync(previousBasic, previousAdvanced, target, homePayload)
                    .ConfigureAwait(false);
            if (previousUi is not null) RestoreUi(previousUi, previousBasic, previousAdvanced);
            throw;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            if (writesStarted && previousBasic is not null && previousAdvanced is not null)
                await RestoreHardwareAsync(previousBasic, previousAdvanced, target, homePayload)
                    .ConfigureAwait(false);
            if (previousUi is not null) RestoreUi(previousUi, previousBasic, previousAdvanced);
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            OledContent?.RefreshCapability();
        }
        if (succeeded)
        {
            _advancedError = string.Empty;
            await RefreshAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void LoadBasicUi(OledProfileSettings settings)
    {
        if (settings.Brightness is { } brightness) Brightness = brightness;
        if (settings.Language is { } language) LanguageIndex = language;
        if (settings.TimeToHome is { } home)
        {
            TimeToHomeMinutes = home;
            if (_isKraken)
            {
                var index = Array.IndexOf(_timeToHomeOptionValues, TimeToHomeMinutes);
                if (index >= 0) TimeToHomeIndex = index;
            }
        }
        if (settings.TimeToDim is { } dim)
        {
            TimeToDimMinutes = dim;
            if (_isKraken)
            {
                var index = Array.IndexOf(_timeToDimOptionValues, TimeToDimMinutes);
                if (index >= 0) TimeToDimIndex = index;
            }
        }
        if (settings.ScreensaverEnabled is { } screensaver) ScreensaverEnabled = screensaver;
        if (settings.ScreensaverItem is { } item) ScreensaverItem = item;
        if (settings.HomeScreenActiveItem is { } active) HomeScreenActiveItem = active;
    }

    internal async Task PublishSystemInformationAsync(CancellationToken cancellationToken = default)
    {
        if (!_isKraken || _service is null || PerformanceMonitor is null || !CanEdit) return;
        IsBusy = true;
        try
        {
            var snapshot = await PerformanceMonitor.SampleAsync(cancellationToken).ConfigureAwait(false);
            var temperatureUnit = (byte)AdvancedSystemInfoTemperatureFormatIndex;
            var timeFormat = OledDisplayOptions.ToTimeFormatWire(AdvancedSystemInfoTimeFormatIndex);
            var payload = RazerOledProfileCodec.BuildSystemInformation(
                snapshot, laptopBatteryPercent: null, temperatureUnit, (byte)timeFormat);
            await _service.SetSystemInformationAsync(payload, cancellationToken).ConfigureAwait(false);
            StatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
