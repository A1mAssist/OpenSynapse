using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Sensors;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private bool _hasOled;
    private bool _hasOledBrightness;
    private bool _hasOledLanguage;
    private bool _hasOledTimeToHome;
    private bool _hasOledTimeToDim;
    private bool _hasOledLowBattery;
    private bool _hasOledScreensaver;
    private bool _hasOledHomeItem;
    private bool _hasOledHome;
    private bool _hasOledAnimation;
    private bool _hasOledImage;
    private double _oledBrightness = 75;
    private int _oledLanguageIndex;
    private int _oledTimeToHomeIndex = 1;
    private int _oledTimeToDimIndex = 1;
    private bool _oledScreensaverEnabled;
    private int _oledScreensaverItem;
    private bool _oledLowBatteryEnabled = true;
    private double _oledLowBatteryThreshold = 20;
    private int _oledHomeScreenActiveItem;
    private int _oledHomeTypeIndex;
    private int _oledHomeSlotIndex;
    private int _oledAnimationSlotIndex;
    private int _oledImageSlotIndex;
    private int _oledBannerImageState;
    private int _oledBannerPosition;
    private int _oledBannerScrollDirection;
    private int _oledBannerImageIndex;
    private int _oledVisualizerState;
    private int _oledVisualizerType;
    private int _oledMediaInformationState;
    private int _oledAudioPosition;
    private byte[] _oledAnimationStates = new byte[6];
    private byte[] _oledImageStates = new byte[10];
    private int _oledSystemInfoInterval = 5;
    private int _oledSystemInfoNotificationFlags = 8;
    private int _oledSystemInfoTimeFormatIndex;
    private OledProfileSettings _loadedOledProfile = new();

    internal IPerformanceMonitor? PerformanceMonitor { get; set; }
    public OledContentViewModel OledContent { get; }

    public IReadOnlyList<string> OledLanguageOptions { get; } =
    [
        AppStrings.Text("RazerHidOledLanguageEnglish"),
        AppStrings.Text("RazerHidOledLanguageChinese"),
        AppStrings.Text("RazerHidOledLanguageJapanese"),
        AppStrings.Text("RazerHidOledLanguageGerman"),
        AppStrings.Text("RazerHidOledLanguageKorean"),
        AppStrings.Text("RazerHidOledLanguageFrench"),
    ];
    public IReadOnlyList<string> OledTimeToHomeOptions { get; } =
    [
        AppStrings.Text("OledTimeToHomeOff"),
        AppStrings.FormatText("OledSecondsFormat", 5),
        AppStrings.FormatText("OledSecondsFormat", 10),
        AppStrings.FormatText("OledSecondsFormat", 15),
        AppStrings.FormatText("OledSecondsFormat", 20),
    ];
    public IReadOnlyList<string> OledTimeToDimOptions { get; } =
    [
        AppStrings.Text("OledTimeToDimOff"),
        AppStrings.FormatText("OledMinutesFormat", 1),
        AppStrings.FormatText("OledMinutesFormat", 2),
        AppStrings.FormatText("OledMinutesFormat", 3),
        AppStrings.FormatText("OledMinutesFormat", 4),
    ];
    public IReadOnlyList<string> OledAdvancedHomeTypes => OledDisplayOptions.HomeTypes;
    public IReadOnlyList<string> OledSlots01_06 => OledDisplayOptions.AnimationSlots;
    public IReadOnlyList<string> OledSlots01_10 => OledDisplayOptions.ImageSlots;
    public IReadOnlyList<string> OledBannerImageStates => OledDisplayOptions.Toggle;
    public IReadOnlyList<string> OledBannerPositions => OledDisplayOptions.TopBottom;
    public IReadOnlyList<string> OledBannerScrollDirections => OledDisplayOptions.ScrollDirections;
    public IReadOnlyList<string> OledBannerImageOptions => OledDisplayOptions.BannerImages;
    public IReadOnlyList<string> OledVisualizerStates => OledDisplayOptions.Toggle;
    public IReadOnlyList<string> OledVisualizerTypes => OledDisplayOptions.VisualizerTypes;
    public IReadOnlyList<string> OledMediaInformationStates => OledDisplayOptions.Toggle;
    public IReadOnlyList<string> OledAudioPositions => OledDisplayOptions.TopBottom;
    public IReadOnlyList<string> OledTimeFormatOptions => OledDisplayOptions.TimeFormats;
    public IReadOnlyList<OledSystemInfoSlotViewModel> OledSystemInfoSlots { get; } =
        Enumerable.Range(1, RazerOledProfileCodec.SystemInfoItemCount)
            .Select(index => new OledSystemInfoSlotViewModel(index))
            .ToArray();
    public Microsoft.UI.Xaml.Visibility OledVisibility =>
        _hasOled ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public bool CanEditOled => CanEdit && _hasOled;
    public bool CanEditOledBrightness => CanEditOled && _hasOledBrightness;
    public bool CanEditOledLanguage => CanEditOled && _hasOledLanguage;
    public bool CanEditOledTimeToHome => CanEditOled && _hasOledTimeToHome;
    public bool CanEditOledTimeToDim => CanEditOled && _hasOledTimeToDim;
    public bool CanEditOledScreensaver => CanEditOled && _hasOledScreensaver;
    public bool CanEditOledLowBattery => CanEditOled && _hasOledLowBattery;
    public bool CanEditOledHomeItem => CanEditOled && _hasOledHomeItem;
    public bool CanEditOledHome => CanEditOled && _hasOledHome;
    public bool CanEditOledAnimation => CanEditOled && _hasOledAnimation;
    public bool CanEditOledImage => CanEditOled && _hasOledImage;
    public Microsoft.UI.Xaml.Visibility OledAdvancedVisibility =>
        _hasOled && (_hasOledHome || _hasOledAnimation || _hasOledImage)
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledHomeLayoutVisibility =>
        _hasOledHome && OledHomeTypeIndex == 0
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledImageHomeVisibility =>
        _hasOledHome && OledHomeTypeIndex == 1
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledBannerVisibility =>
        _hasOledHome && OledHomeTypeIndex == 2
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledVisualizerVisibility =>
        _hasOledHome && OledHomeTypeIndex == 5
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledSystemInfoVisibility =>
        _hasOledHome && OledHomeTypeIndex == 6
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledHomeSectionVisibility =>
        _hasOledHome ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledAnimationVisibility =>
        _hasOledAnimation ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility OledImageVisibility =>
        _hasOledImage ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
    public Microsoft.UI.Xaml.Visibility PublishSystemInfoVisibility =>
        _hasOledHome && OledHomeTypeIndex == 6 && PerformanceMonitor is not null
            ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public double OledBrightness
    {
        get => _oledBrightness;
        set
        {
            if (SetField(ref _oledBrightness, Math.Clamp(value, 0, 100)))
                OnPropertyChanged(nameof(CanEditOledBrightness));
        }
    }
    public int OledLanguageIndex
    {
        get => _oledLanguageIndex;
        set => SetField(ref _oledLanguageIndex, Math.Clamp(value, 0, 5));
    }
    public int OledTimeToHomeIndex
    {
        get => _oledTimeToHomeIndex;
        set => SetField(ref _oledTimeToHomeIndex, Math.Clamp(value, 0, 4));
    }
    public int OledTimeToDimIndex
    {
        get => _oledTimeToDimIndex;
        set => SetField(ref _oledTimeToDimIndex, Math.Clamp(value, 0, 4));
    }
    public bool OledScreensaverEnabled
    {
        get => _oledScreensaverEnabled;
        set => SetField(ref _oledScreensaverEnabled, value);
    }
    public int OledScreensaverItem
    {
        get => _oledScreensaverItem;
        set => SetField(ref _oledScreensaverItem, Math.Clamp(value, 0, 2));
    }
    public bool OledLowBatteryEnabled
    {
        get => _oledLowBatteryEnabled;
        set => SetField(ref _oledLowBatteryEnabled, value);
    }
    public double OledLowBatteryThreshold
    {
        get => _oledLowBatteryThreshold;
        set => SetField(ref _oledLowBatteryThreshold, Math.Clamp(value, 1, 100));
    }
    public int OledHomeScreenActiveItem
    {
        get => _oledHomeScreenActiveItem;
        set => SetField(ref _oledHomeScreenActiveItem, Math.Clamp(value, 0, 7));
    }
    public int OledHomeTypeIndex
    {
        get => _oledHomeTypeIndex;
        set
        {
            if (!SetField(ref _oledHomeTypeIndex, Math.Clamp(value, 0, 7))) return;
            if (_oledHomeTypeIndex != RazerOledProfileCodec.Image && _oledHomeSlotIndex > 5)
            {
                _oledHomeSlotIndex = 5;
                OnPropertyChanged(nameof(OledHomeSlotIndex));
            }
            OnPropertyChanged(nameof(OledHomeLayoutVisibility));
            OnPropertyChanged(nameof(OledImageHomeVisibility));
            OnPropertyChanged(nameof(OledBannerVisibility));
            OnPropertyChanged(nameof(OledVisualizerVisibility));
            OnPropertyChanged(nameof(OledSystemInfoVisibility));
            OnPropertyChanged(nameof(PublishSystemInfoVisibility));
            OledContent?.RefreshCapability();
        }
    }
    public int OledHomeSlotIndex
    {
        get => _oledHomeSlotIndex;
        set => SetField(ref _oledHomeSlotIndex, Math.Clamp(value, 0, 9));
    }
    public int OledAnimationSlotIndex
    {
        get => _oledAnimationSlotIndex;
        set
        {
            if (SetField(ref _oledAnimationSlotIndex, Math.Clamp(value, 0, 5)))
                OnPropertyChanged(nameof(OledAnimationSlotEnabled));
        }
    }
    public bool OledAnimationSlotEnabled
    {
        get => _oledAnimationStates[_oledAnimationSlotIndex] != 0;
        set
        {
            var target = (byte)(value ? 1 : 0);
            if (_oledAnimationStates[_oledAnimationSlotIndex] == target) return;
            _oledAnimationStates[_oledAnimationSlotIndex] = target;
            OnPropertyChanged();
        }
    }
    public int OledImageSlotIndex
    {
        get => _oledImageSlotIndex;
        set
        {
            if (SetField(ref _oledImageSlotIndex, Math.Clamp(value, 0, 9)))
                OnPropertyChanged(nameof(OledImageSlotEnabled));
        }
    }
    public bool OledImageSlotEnabled
    {
        get => _oledImageStates[_oledImageSlotIndex] != 0;
        set
        {
            var target = (byte)(value ? 1 : 0);
            if (_oledImageStates[_oledImageSlotIndex] == target) return;
            _oledImageStates[_oledImageSlotIndex] = target;
            OnPropertyChanged();
        }
    }
    public int OledBannerImageState { get => _oledBannerImageState; set => SetField(ref _oledBannerImageState, Math.Clamp(value, 0, 1)); }
    public int OledBannerPosition { get => _oledBannerPosition; set => SetField(ref _oledBannerPosition, Math.Clamp(value, 0, 1)); }
    public int OledBannerScrollDirection { get => _oledBannerScrollDirection; set => SetField(ref _oledBannerScrollDirection, Math.Clamp(value, 0, 3)); }
    public int OledBannerImageIndex { get => _oledBannerImageIndex; set => SetField(ref _oledBannerImageIndex, Math.Clamp(value, 0, 7)); }
    public int OledVisualizerState
    {
        get => _oledVisualizerState;
        set
        {
            if (!SetField(ref _oledVisualizerState, Math.Clamp(value, 0, 1))) return;
            OledContent?.RefreshCapability();
        }
    }
    public int OledVisualizerType { get => _oledVisualizerType; set => SetField(ref _oledVisualizerType, Math.Clamp(value, 0, 2)); }
    public int OledMediaInformationState
    {
        get => _oledMediaInformationState;
        set
        {
            if (!SetField(ref _oledMediaInformationState, Math.Clamp(value, 0, 1))) return;
            OledContent?.RefreshCapability();
        }
    }
    public int OledAudioPosition { get => _oledAudioPosition; set => SetField(ref _oledAudioPosition, Math.Clamp(value, 0, 1)); }
    public int OledSystemInfoInterval
    {
        get => _oledSystemInfoInterval;
        set => SetField(ref _oledSystemInfoInterval, Math.Clamp(value, 0, 255));
    }
    public int OledSystemInfoNotificationFlags
    {
        get => _oledSystemInfoNotificationFlags;
        set => SetField(ref _oledSystemInfoNotificationFlags, Math.Clamp(value, 0, 15));
    }
    public int OledSystemInfoTimeFormatIndex
    {
        get => _oledSystemInfoTimeFormatIndex;
        set => SetField(ref _oledSystemInfoTimeFormatIndex, Math.Clamp(value, 0, 1));
    }

    private OledContentCapability BuildOledContentCapability()
    {
        var visible = IsOledProduct && _hasOled;
        var serviceSupported = visible && OpenService().SupportsOledConfiguration;
        var uploadSupported = serviceSupported && OpenService().SupportsOledImageContent;
        var liveSystemAvailable = serviceSupported && PerformanceMonitor is not null;
        var liveSystemLayoutReady = liveSystemAvailable && _hasOledHome &&
            _oledHomeTypeIndex == RazerOledProfileCodec.SystemInfo;
        var audioHardwareSupported = serviceSupported;
        var audioLayoutReady = audioHardwareSupported && _hasOledHome &&
            _oledHomeTypeIndex == RazerOledProfileCodec.AudioDisplay &&
            _oledVisualizerState == 1;
        return new OledContentCapability(
            visible,
            visible && CanEditOled,
            uploadSupported,
            visible && !uploadSupported ? AppStrings.Text("OledFlashUnavailable") : null,
            liveSystemAvailable,
            liveSystemLayoutReady,
            !visible
                ? null
                : !liveSystemAvailable
                    ? AppStrings.Text("OledLiveSystemInfoUnavailable")
                    : !liveSystemLayoutReady
                        ? AppStrings.Text("OledLiveSystemInfoEnableLayout")
                        : null,
            audioHardwareSupported,
            audioLayoutReady,
            !visible
                ? null
                : !audioHardwareSupported
                    ? AppStrings.Text("OledLiveAudioUnavailable")
                    : !audioLayoutReady
                        ? AppStrings.Text("OledLiveAudioEnableLayout")
                        : AppStrings.Text("OledLiveAudioLocalSource"),
            MediaInformationEnabled: OledMediaInformationState == 1);
    }

    private async Task LoadOledAsync(CancellationToken cancellationToken)
    {
        if (!IsOledProduct)
        {
            ResetOledAvailability();
            OnPropertyChanged(string.Empty);
            OledContent?.RefreshCapability();
            return;
        }
        _hasOled = false;
        try
        {
            var service = OpenService();
            if (!service.SupportsOledConfiguration)
            {
                ResetOledAvailability();
                OnPropertyChanged(string.Empty);
                OledContent?.RefreshCapability();
                return;
            }
            var state = await service.ReadOledStateAsync(cancellationToken).ConfigureAwait(true);
            var profile = DecodeOledState(state);
            _hasOledBrightness = state.Brightness is >= 0 and <= 100;
            _hasOledLanguage = state.Language is >= 0 and <= 5;
            _hasOledTimeToHome = state.TimeToHome is >= 0 and <= 4;
            _hasOledTimeToDim = state.TimeToDim is >= 0 and <= 4;
            _hasOledLowBattery = state.LowBatteryPercentage is >= 0 and <= 100;
            _hasOledScreensaver = state.Screensaver is { Mode: <= 1, Item: <= 2 };
            _hasOledHomeItem = state.HomeScreenActiveItem is >= 0 and <= 7;
            _hasOledHome = profile.HomeScreenType is not null &&
                profile.HardwareHomeScreenParameter is { Length: > 0 };
            _hasOledAnimation = state.AnimationStates is { Length: 6 } animation &&
                !animation.AsSpan().ContainsAnyExcept((byte)0, (byte)1);
            _hasOledImage = state.ImageStates is { Length: 10 } images &&
                !images.AsSpan().ContainsAnyExcept((byte)0, (byte)1);
            _hasOled = _hasOledBrightness || _hasOledLanguage || _hasOledTimeToHome ||
                _hasOledTimeToDim || _hasOledLowBattery || _hasOledScreensaver ||
                _hasOledHomeItem || _hasOledHome || _hasOledAnimation || _hasOledImage;
            ApplyOledUi(profile);
            _loadedOledProfile = profile.Clone();
            if (state.Errors.Count > 0)
                _diagnostic?.Invoke("keyboard OLED: " + string.Join("; ", state.Errors));
            OledContent?.RefreshCapability();
        }
        catch (Exception exception) when (
            IsExpectedException(exception) || exception is NotSupportedException or InvalidDataException)
        {
            _diagnostic?.Invoke($"keyboard OLED unavailable: {exception.Message}");
            ResetOledAvailability();
            OledContent?.RefreshCapability();
        }
        OnPropertyChanged(string.Empty);
    }

    private bool IsOledProduct => _connection.DisplayProductId is 0x02B3 or 0x02B4;

    private void ResetOledAvailability()
    {
        _hasOled = false;
        _hasOledBrightness = false;
        _hasOledLanguage = false;
        _hasOledTimeToHome = false;
        _hasOledTimeToDim = false;
        _hasOledLowBattery = false;
        _hasOledScreensaver = false;
        _hasOledHomeItem = false;
        _hasOledHome = false;
        _hasOledAnimation = false;
        _hasOledImage = false;
        _loadedOledProfile = new OledProfileSettings();
        OledContent?.RefreshCapability();
    }

    private OledProfileSettings DecodeOledState(RazerKeyboardOledState state)
    {
        var profile = new OledProfileSettings
        {
            Brightness = state.Brightness,
            Language = state.Language,
            TimeToHome = state.TimeToHome,
            TimeToDim = state.TimeToDim,
            HomeScreenActiveItem = state.HomeScreenActiveItem,
            AnimationStates = state.AnimationStates?.ToArray(),
            ImageStates = state.ImageStates?.ToArray(),
        };
        if (state.Screensaver is { } saver)
        {
            profile.ScreensaverEnabled = saver.Mode != 0;
            profile.ScreensaverItem = saver.Item;
        }
        if (state.LowBatteryPercentage is { } low)
        {
            profile.LowBatteryEnabled = low > 0;
            profile.LowBatteryThreshold = low > 0 ? low : 20;
        }
        if (state.HomeScreenParameter is { Length: > 0 } raw)
        {
            try
            {
                var decoded = RazerOledProfileCodec.DecodeHomeScreenParameter(raw);
                CopyHomeLayout(decoded, profile);
                profile.HardwareHomeScreenParameter = raw.ToArray();
            }
            catch (Exception exception) when (
                exception is InvalidDataException or ArgumentOutOfRangeException)
            {
                _diagnostic?.Invoke($"keyboard OLED home layout unavailable: {exception.Message}");
            }
        }
        return profile;
    }

    private OledProfileSettings CaptureOledUi()
    {
        var settings = new OledProfileSettings();
        if (_hasOledBrightness) settings.Brightness = (int)Math.Round(OledBrightness);
        if (_hasOledLanguage) settings.Language = OledLanguageIndex;
        if (_hasOledTimeToHome) settings.TimeToHome = OledTimeToHomeIndex;
        if (_hasOledTimeToDim) settings.TimeToDim = OledTimeToDimIndex;
        if (_hasOledScreensaver)
        {
            settings.ScreensaverEnabled = OledScreensaverEnabled;
            settings.ScreensaverItem = OledScreensaverItem;
        }
        if (_hasOledLowBattery)
        {
            settings.LowBatteryEnabled = OledLowBatteryEnabled;
            settings.LowBatteryThreshold = (int)Math.Round(OledLowBatteryThreshold);
        }
        if (_hasOledHomeItem) settings.HomeScreenActiveItem = OledHomeScreenActiveItem;
        if (_hasOledAnimation) settings.AnimationStates = _oledAnimationStates.ToArray();
        if (_hasOledImage) settings.ImageStates = _oledImageStates.ToArray();
        if (_hasOledHome)
        {
            var type = OledHomeTypeIndex;
            settings.HomeScreenType = type;
            switch (type)
            {
                case RazerOledProfileCodec.Animation:
                case RazerOledProfileCodec.Image:
                    settings.HomeScreenSlot = OledHomeSlotIndex;
                    break;
                case RazerOledProfileCodec.BannerText:
                    settings.BannerImageState = OledBannerImageState;
                    settings.BannerPosition = OledBannerPosition;
                    settings.BannerScrollDirection = OledBannerScrollDirection;
                    settings.BannerImageIndex = OledBannerImageIndex;
                    break;
                case RazerOledProfileCodec.AudioDisplay:
                    settings.VisualizerState = OledVisualizerState;
                    settings.VisualizerType = OledVisualizerType;
                    settings.MediaInformationState = OledMediaInformationState;
                    settings.AudioPosition = OledAudioPosition;
                    break;
                case RazerOledProfileCodec.SystemInfo:
                    settings.SystemInfoItemTypes =
                        OledSystemInfoSlots.Select(slot => slot.TypeIndex).ToArray();
                    settings.SystemInfoItemPositions = OledSystemInfoSlots
                        .SelectMany(slot => new[] { (int)Math.Round(slot.X), (int)Math.Round(slot.Y) })
                        .ToArray();
                    settings.SystemInfoSlideSwitchInterval = OledSystemInfoInterval;
                    settings.SystemInfoTemperatureFormat = 0;
                    settings.SystemInfoNotificationFlags = OledSystemInfoNotificationFlags;
                    settings.SystemInfoTimeFormat =
                        OledDisplayOptions.ToTimeFormatWire(OledSystemInfoTimeFormatIndex);
                    break;
            }
        }
        return settings;
    }

    private void ApplyOledUi(OledProfileSettings settings)
    {
        if (settings.Brightness is { } brightness) OledBrightness = brightness;
        if (settings.Language is { } language) OledLanguageIndex = language;
        if (settings.TimeToHome is { } home) OledTimeToHomeIndex = home;
        if (settings.TimeToDim is { } dim) OledTimeToDimIndex = dim;
        if (settings.ScreensaverEnabled is { } saver) OledScreensaverEnabled = saver;
        if (settings.ScreensaverItem is { } item) OledScreensaverItem = item;
        if (settings.LowBatteryEnabled is { } low) OledLowBatteryEnabled = low;
        if (settings.LowBatteryThreshold is { } threshold) OledLowBatteryThreshold = threshold;
        if (settings.HomeScreenActiveItem is { } active) OledHomeScreenActiveItem = active;
        if (settings.HomeScreenType is { } type) OledHomeTypeIndex = type;
        if (settings.HomeScreenSlot is { } slot) OledHomeSlotIndex = slot;
        if (settings.BannerImageState is { } banner) OledBannerImageState = banner;
        if (settings.BannerPosition is { } position) OledBannerPosition = position;
        if (settings.BannerScrollDirection is { } direction) OledBannerScrollDirection = direction;
        if (settings.BannerImageIndex is { } bannerImageIndex)
            OledBannerImageIndex = bannerImageIndex;
        if (settings.VisualizerState is { } visualizer) OledVisualizerState = visualizer;
        if (settings.VisualizerType is { } visualizerType) OledVisualizerType = visualizerType;
        if (settings.MediaInformationState is { } media) OledMediaInformationState = media;
        if (settings.AudioPosition is { } audioPosition) OledAudioPosition = audioPosition;
        if (settings.AnimationStates is { Length: 6 } animation) _oledAnimationStates = animation.ToArray();
        if (settings.ImageStates is { Length: 10 } image) _oledImageStates = image.ToArray();
        OledSystemInfoInterval = settings.SystemInfoSlideSwitchInterval ?? 5;
        OledSystemInfoNotificationFlags = settings.SystemInfoNotificationFlags ?? 8;
        OledSystemInfoTimeFormatIndex =
            OledDisplayOptions.ToTimeFormatOption(settings.SystemInfoTimeFormat) ?? 0;
        var hasLayout = settings.SystemInfoItemTypes is { Length: 6 } &&
            settings.SystemInfoItemPositions is { Length: 12 };
        for (var slotIndex = 0; slotIndex < OledSystemInfoSlots.Count; slotIndex++)
        {
            if (hasLayout)
            {
                OledSystemInfoSlots[slotIndex].Load(
                    settings.SystemInfoItemTypes![slotIndex],
                    settings.SystemInfoItemPositions![slotIndex * 2],
                    settings.SystemInfoItemPositions[slotIndex * 2 + 1]);
            }
            else
            {
                OledSystemInfoSlots[slotIndex].Load(0, 0, 0);
            }
        }
        OnPropertyChanged(nameof(OledAnimationSlotEnabled));
        OnPropertyChanged(nameof(OledImageSlotEnabled));
        OnPropertyChanged(nameof(OledHomeTypeIndex));
        OnPropertyChanged(string.Empty);
        OledContent?.RefreshCapability();
    }

    private static void CopyHomeLayout(OledProfileSettings source, OledProfileSettings target)
    {
        target.HomeScreenType = source.HomeScreenType;
        target.HomeScreenSlot = source.HomeScreenSlot;
        target.BannerImageState = source.BannerImageState;
        target.BannerPosition = source.BannerPosition;
        target.BannerScrollDirection = source.BannerScrollDirection;
        target.BannerImageIndex = source.BannerImageIndex;
        target.VisualizerState = source.VisualizerState;
        target.VisualizerType = source.VisualizerType;
        target.MediaInformationState = source.MediaInformationState;
        target.AudioPosition = source.AudioPosition;
        target.SystemInfoItemTypes = source.SystemInfoItemTypes?.ToArray();
        target.SystemInfoItemPositions = source.SystemInfoItemPositions?.ToArray();
        target.SystemInfoSlideSwitchInterval = source.SystemInfoSlideSwitchInterval;
        target.SystemInfoTemperatureFormat = source.SystemInfoTemperatureFormat;
        target.SystemInfoNotificationFlags = source.SystemInfoNotificationFlags;
    }

    private static void ClearHomeLayout(OledProfileSettings target)
    {
        target.HomeScreenSlot = null;
        target.BannerImageState = null;
        target.BannerPosition = null;
        target.BannerScrollDirection = null;
        target.BannerImageIndex = null;
        target.VisualizerState = null;
        target.VisualizerType = null;
        target.MediaInformationState = null;
        target.AudioPosition = null;
        target.SystemInfoItemTypes = null;
        target.SystemInfoItemPositions = null;
        target.SystemInfoSlideSwitchInterval = null;
        target.SystemInfoTemperatureFormat = null;
        target.SystemInfoNotificationFlags = null;
        target.SystemInfoTimeFormat = null;
    }

    private static void EnsureCanRestore(OledProfileSettings target, OledProfileSettings previous)
    {
        void Required(bool present, string label)
        {
            if (!present)
                throw new InvalidDataException(
                    $"Cannot change OLED {label}: the current hardware value was not available for rollback.");
        }

        if (target.Brightness is not null) Required(previous.Brightness is not null, "brightness");
        if (target.Language is not null) Required(previous.Language is not null, "language");
        if (target.TimeToHome is not null) Required(previous.TimeToHome is not null, "return-to-home timer");
        if (target.TimeToDim is not null) Required(previous.TimeToDim is not null, "dim timer");
        if (target.ScreensaverEnabled is not null)
            Required(previous.ScreensaverEnabled is not null && previous.ScreensaverItem is not null, "screensaver");
        if (target.LowBatteryEnabled is not null)
            Required(previous.LowBatteryEnabled is not null, "low-battery warning");
        if (target.HomeScreenActiveItem is not null)
            Required(previous.HomeScreenActiveItem is not null, "active home item");
        if (target.AnimationStates is not null)
            Required(previous.AnimationStates is { Length: 6 }, "animation slots");
        if (target.ImageStates is not null)
            Required(previous.ImageStates is { Length: 10 }, "image slots");
        if (target.HomeScreenType is not null)
            Required(previous.HomeScreenType is not null &&
                previous.HardwareHomeScreenParameter is { Length: > 0 }, "home layout");
    }

    private async Task<OledProfileSettings> ReadHardwareSnapshotAsync(
        RazerKeyboardService service,
        CancellationToken cancellationToken)
    {
        var state = await service.ReadOledStateAsync(cancellationToken).ConfigureAwait(false);
        if (state.Errors.Count > 0)
            _diagnostic?.Invoke("keyboard OLED snapshot: " + string.Join("; ", state.Errors));
        return DecodeOledState(state);
    }

    [NotProfileScoped]
    private async Task<byte[]?> ApplyOledSettingsToHardwareAsync(
        OledProfileSettings target,
        OledProfileSettings? previous,
        CancellationToken token, Func<bool>? current = null)
    {
        Task Write(Func<Task> action) => current?.Invoke() == false
            ? throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled")) : action();
        if (previous is not null)
            EnsureCanRestore(target, previous);
        byte[]? homePayload = null;
        if (target.HomeScreenType is not null)
        {
            homePayload = target.HardwareHomeScreenParameter?.ToArray() ??
                RazerOledProfileCodec.BuildHomeScreenParameter(target);
            RazerOledProfileCodec.ValidateHomeScreenParameter(homePayload);
        }

        var service = OpenService();
        if (target.Brightness is { } brightness)
            await Write(() => service.SetOledBrightnessAsync((byte)brightness, token)).ConfigureAwait(false);
        if (target.Language is { } language)
            await Write(() => service.SetOledLanguageAsync((byte)language, token)).ConfigureAwait(false);
        if (target.TimeToHome is { } timeToHome)
            await Write(() => service.SetOledTimeToHomeAsync((byte)timeToHome, token)).ConfigureAwait(false);
        if (target.TimeToDim is { } timeToDim)
            await Write(() => service.SetOledTimeToDimAsync((byte)timeToDim, token)).ConfigureAwait(false);
        if (target.ScreensaverEnabled is { } screensaverEnabled)
        {
            var item = target.ScreensaverItem ??
                (screensaverEnabled
                    ? throw new InvalidDataException("Screensaver item is required when screensaver is enabled.")
                    : 0);
            await Write(() => service.SetOledScreensaverAsync(screensaverEnabled, (byte)item, token)).ConfigureAwait(false);
        }
        if (target.LowBatteryEnabled is { } lowBatteryEnabled)
        {
            var threshold = target.LowBatteryThreshold ??
                (lowBatteryEnabled
                    ? throw new InvalidDataException("Low-battery threshold is required when the warning is enabled.")
                    : 20);
            await Write(() => service.SetOledLowBatteryPercentageAsync(
                (byte)threshold, lowBatteryEnabled, token)).ConfigureAwait(false);
        }
        if (target.AnimationStates is { Length: 6 } animation)
            await Write(() => service.SetOledAnimationStatesAsync(animation, token)).ConfigureAwait(false);
        if (target.ImageStates is { Length: 10 } images)
            await Write(() => service.SetOledImageStatesAsync(images, token)).ConfigureAwait(false);
        if (homePayload is not null)
            await Write(() => service.SetOledHomeScreenParameterAsync(homePayload, token)).ConfigureAwait(false);
        if (target.HomeScreenActiveItem is { } activeItem)
            await Write(() => service.SetOledHomeScreenActiveItemAsync((byte)activeItem, token)).ConfigureAwait(false);
        return homePayload;
    }

    private static OledProfileSettings MergeApplied(
        OledProfileSettings previous,
        OledProfileSettings target,
        byte[]? homePayload)
    {
        var result = previous.Clone();
        if (target.Brightness is not null) result.Brightness = target.Brightness;
        if (target.Language is not null) result.Language = target.Language;
        if (target.TimeToHome is not null) result.TimeToHome = target.TimeToHome;
        if (target.TimeToDim is not null) result.TimeToDim = target.TimeToDim;
        if (target.ScreensaverEnabled is not null)
        {
            result.ScreensaverEnabled = target.ScreensaverEnabled;
            result.ScreensaverItem = target.ScreensaverEnabled == true ? target.ScreensaverItem : 0;
        }
        if (target.LowBatteryEnabled is not null)
        {
            result.LowBatteryEnabled = target.LowBatteryEnabled;
            result.LowBatteryThreshold = target.LowBatteryThreshold;
        }
        if (target.HomeScreenActiveItem is not null)
            result.HomeScreenActiveItem = target.HomeScreenActiveItem;
        if (target.AnimationStates is { Length: 6 } animation)
            result.AnimationStates = animation.ToArray();
        if (target.ImageStates is { Length: 10 } images)
            result.ImageStates = images.ToArray();
        if (homePayload is not null)
        {
            var previousTimeFormat = target.SystemInfoTimeFormat ??
                previous.SystemInfoTimeFormat;
            var decoded = RazerOledProfileCodec.DecodeHomeScreenParameter(homePayload);
            ClearHomeLayout(result);
            CopyHomeLayout(decoded, result);
            result.SystemInfoTimeFormat = previousTimeFormat;
            result.HardwareHomeScreenParameter = homePayload.ToArray();
        }
        return result;
    }

    private async Task<bool> RestoreOledHardwareAsync(OledProfileSettings previous, Func<bool>? current = null)
    {
        try
        {
            using var recovery = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await ApplyOledSettingsToHardwareAsync(previous, null, recovery.Token, current).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"keyboard OLED rollback failed: {exception.Message}");
            return false;
        }
    }

    [ProfileSetting("keyboard.oled", DeviceCategory.Keyboard)]
    public Task ApplyOledAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => ApplyOledCoreAsync(cancellationToken));

    private async Task ApplyOledCoreAsync(CancellationToken cancellationToken)
    {
        if (!_hasOled || !IsOledProduct || !BeginOperation()) return;
        if (_getProfile is null || _saveProfile is null)
        {
            ErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
            OperationStatusText = string.Empty;
            IsBusy = false;
            return;
        }
        OledProfileSettings? previous = null;
        var edit = CaptureKeyboardEdit();
        var target = CaptureOledUi();
        try
        {
            var service = OpenService();
            previous = await ReadHardwareSnapshotAsync(service, cancellationToken);
            var homePayload = await ApplyOledSettingsToHardwareAsync(
                target, previous, cancellationToken, edit.IsCurrent);
            var applied = MergeApplied(previous, target, homePayload);
            var targetForProfile = target.Clone();
            targetForProfile.HardwareHomeScreenParameter = null;
            var saved = await SaveKeyboardSettingAsync(
                edit,
                settings =>
                {
                    settings.Oled = targetForProfile.Clone();
                    settings.OledBrightness = target.Brightness;
                    settings.OledLanguage = target.Language is { } language
                        ? ((KeyboardOledLanguage)language).ToString() : null;
                },
                () => ApplyOledUi(previous),
                _ => RestoreOledHardwareAsync(previous, edit.IsCurrent),
                cancellationToken);
            if (!saved || !edit.IsCurrent()) return;
            _loadedOledProfile = applied.Clone();
            ApplyOledUi(applied);
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (Exception exception) when (
            exception is OperationCanceledException && cancellationToken.IsCancellationRequested ||
            IsExpectedException(exception) || exception is NotSupportedException or
                ArgumentOutOfRangeException or InvalidDataException)
        {
            if (previous is not null && edit.IsCurrent() &&
                await RestoreOledHardwareAsync(previous, edit.IsCurrent))
            {
                if (!edit.IsCurrent()) return;
                _loadedOledProfile = previous.Clone();
                ApplyOledUi(previous);
            }
            if (!edit.IsCurrent() || exception is OperationCanceledException) return;
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally { IsBusy = false; }
    }

    [NotProfileScoped]
    private Task ApplyPersistedOledAsync(KeyboardProfileSettings settings, CancellationToken token) =>
        RunOnUiThreadAsync(() => ApplyPersistedOledCoreAsync(settings, token));

    private async Task ApplyPersistedOledCoreAsync(KeyboardProfileSettings settings, CancellationToken token)
    {
        if (!_hasOled || !IsOledProduct || settings.Oled is not { } oled) return;
        OledProfileSettings? previous = null;
        var target = oled.Clone();
        try
        {
            var service = OpenService();
            previous = await ReadHardwareSnapshotAsync(service, token);
            var homePayload = await ApplyOledSettingsToHardwareAsync(
                target, previous, token);
            var applied = MergeApplied(previous, target, homePayload);
            _loadedOledProfile = applied.Clone();
            ApplyOledUi(applied);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (previous is not null && await RestoreOledHardwareAsync(previous))
            {
                _loadedOledProfile = previous.Clone();
                ApplyOledUi(previous);
            }
            throw;
        }
        catch (Exception exception) when (
            IsExpectedException(exception) || exception is NotSupportedException or
                ArgumentOutOfRangeException or InvalidDataException)
        {
            _diagnostic?.Invoke($"profile keyboard OLED: {exception.Message}");
            if (previous is not null && await RestoreOledHardwareAsync(previous))
            {
                _loadedOledProfile = previous.Clone();
                ApplyOledUi(previous);
            }
        }
    }

    public Task PublishOledSystemInformationAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => PublishOledSystemInformationCoreAsync(cancellationToken));

    private async Task PublishOledSystemInformationCoreAsync(CancellationToken cancellationToken)
    {
        if (!_hasOled || !IsOledProduct || !_hasOledHome || PerformanceMonitor is null ||
            !BeginOperation())
        {
            return;
        }
        try
        {
            var snapshot = await PerformanceMonitor.SampleAsync(cancellationToken);
            var timeFormat = OledDisplayOptions.ToTimeFormatWire(OledSystemInfoTimeFormatIndex);
            var payload = RazerOledProfileCodec.BuildSystemInformation(
                snapshot, laptopBatteryPercent: null, temperatureUnit: 0, timeFormat: (byte)timeFormat);
            await OpenService().SetOledSystemInformationAsync(payload, cancellationToken)
                .ConfigureAwait(true);
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (
            IsExpectedException(exception) || exception is NotSupportedException or
                ArgumentOutOfRangeException or InvalidDataException)
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally { IsBusy = false; }
    }
}
