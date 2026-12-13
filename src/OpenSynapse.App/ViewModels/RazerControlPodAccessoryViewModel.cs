using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// OLED settings that are safe to expose on the Wireless Control Pod. Brightness,
/// roller direction and the low-battery warning each use one-byte class 0x17 commands.
/// </summary>
public sealed class RazerControlPodAccessoryViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly ushort _productId;
    private readonly Action<string>? _diagnostic;
    private readonly Func<CancellationToken, Task<IRazerOledService?>> _connect;
    private IRazerOledService? _service;
    private bool _isConnected;
    private bool _isBusy;
    private bool _hasBrightness;
    private bool _hasDirection;
    private bool _hasLowBattery;
    private bool _hasLanguage;
    private bool _hasTimeToHome;
    private bool _hasTimeToDim;
    private bool _hasScreensaver;
    private bool _hasHomeItem;
    private double _brightness;
    private int _rollerDirectionIndex;
    private double _lowBatteryPercent;
    private int _languageIndex;
    private int _timeToHomeMinutes;
    private int _timeToDimMinutes;
    private int _screensaverMode;
    private int _screensaverItem;
    private int _homeScreenActiveItem;
    private string _statusText = string.Empty;
    private string _errorText = string.Empty;

    internal RazerControlPodAccessoryViewModel(ushort productId, Action<string>? diagnostic = null)
    {
        _productId = productId;
        _diagnostic = diagnostic;
        _connect = productId is 0x0567 or 0x0568
            ? async cancellationToken => (IRazerOledService?)await RazerKrakenOledService.ConnectAsync(
                productId, diagnostic, cancellationToken).ConfigureAwait(false)
            : async cancellationToken => (IRazerOledService?)await RazerControlPodAccessoryService.ConnectAsync(
                productId, diagnostic, cancellationToken).ConfigureAwait(false);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string Title => _productId is 0x0567 or 0x0568
        ? AppStrings.Text("KrakenOledTitle")
        : "Razer Wireless Control Pod";
    public string Description => _productId is 0x0567 or 0x0568
        ? AppStrings.Text("KrakenOledDescription")
        : AppStrings.Text("AccessoryControlPodDescription");
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanEditBrightness));
            OnPropertyChanged(nameof(CanEditDirection));
            OnPropertyChanged(nameof(CanEditLowBattery));
            OnPropertyChanged(nameof(CanEditLanguage));
            OnPropertyChanged(nameof(CanEditTimeToHome));
            OnPropertyChanged(nameof(CanEditTimeToDim));
            OnPropertyChanged(nameof(CanEditScreensaver));
            OnPropertyChanged(nameof(CanEditHomeItem));
        }
    }
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string ErrorText
    {
        get => _errorText;
        private set
        {
            if (!SetField(ref _errorText, value)) return;
            OnPropertyChanged(nameof(HasError));
        }
    }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public bool CanEdit => _isConnected && !IsBusy;
    public bool CanEditBrightness => CanEdit && _hasBrightness;
    public bool CanEditDirection => CanEdit && _hasDirection;
    public bool CanEditLowBattery => CanEdit && _hasLowBattery;
    public bool CanEditLanguage => CanEdit && _hasLanguage;
    public bool CanEditTimeToHome => CanEdit && _hasTimeToHome;
    public bool CanEditTimeToDim => CanEdit && _hasTimeToDim;
    public bool CanEditScreensaver => CanEdit && _hasScreensaver;
    public bool CanEditHomeItem => CanEdit && _hasHomeItem;
    public Visibility LanguageVisibility => _hasLanguage ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToHomeVisibility => _hasTimeToHome ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToDimVisibility => _hasTimeToDim ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ScreensaverVisibility => _hasScreensaver ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HomeItemVisibility => _hasHomeItem ? Visibility.Visible : Visibility.Collapsed;
    public double Brightness
    {
        get => _brightness;
        set => SetField(ref _brightness, Math.Clamp(value, 0, 100));
    }
    public int RollerDirectionIndex
    {
        get => _rollerDirectionIndex;
        set => SetField(ref _rollerDirectionIndex, Math.Clamp(value, 0, 1));
    }
    public double LowBatteryPercent
    {
        get => _lowBatteryPercent;
        set => SetField(ref _lowBatteryPercent, Math.Clamp(value, 0, 100));
    }
    public int LanguageIndex
    {
        get => _languageIndex;
        set => SetField(ref _languageIndex, Math.Clamp(value, 0, 5));
    }
    public int TimeToHomeMinutes
    {
        get => _timeToHomeMinutes;
        set => SetField(ref _timeToHomeMinutes, Math.Clamp(value, 0, 255));
    }
    public int TimeToDimMinutes
    {
        get => _timeToDimMinutes;
        set => SetField(ref _timeToDimMinutes, Math.Clamp(value, 0, 255));
    }
    public int ScreensaverMode
    {
        get => _screensaverMode;
        set => SetField(ref _screensaverMode, Math.Clamp(value, 0, 255));
    }
    public int ScreensaverItem
    {
        get => _screensaverItem;
        set => SetField(ref _screensaverItem, Math.Clamp(value, 0, 255));
    }
    public int HomeScreenActiveItem
    {
        get => _homeScreenActiveItem;
        set => SetField(ref _homeScreenActiveItem, Math.Clamp(value, 0, 255));
    }
    public IReadOnlyList<string> LanguageOptions { get; } =
    [
        AppStrings.Text("RazerHidOledLanguageEnglish"),
        AppStrings.Text("RazerHidOledLanguageChinese"),
        AppStrings.Text("RazerHidOledLanguageJapanese"),
        AppStrings.Text("RazerHidOledLanguageGerman"),
        AppStrings.Text("RazerHidOledLanguageKorean"),
        AppStrings.Text("RazerHidOledLanguageFrench"),
    ];
    public IReadOnlyList<string> DirectionOptions { get; } =
    [
        AppStrings.Text("AccessoryControlPodDirectionNormal"),
        AppStrings.Text("AccessoryControlPodDirectionInverted"),
    ];

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            _service ??= await _connect(cancellationToken).ConfigureAwait(false);
            if (_service is null)
            {
                _isConnected = false;
                ErrorText = $"No OLED control channel found for {_productId:X4}.";
                StatusText = string.Empty;
                return;
            }

            var state = await _service.ReadStateAsync(cancellationToken).ConfigureAwait(false);
            _hasBrightness = state.Brightness is >= 0 and <= 100;
            _hasDirection = state.RollerDirection is 0 or 1;
            _hasLowBattery = state.LowBatteryPercent is >= 0 and <= 100;
            _hasLanguage = state.Language is >= 0 and <= 5;
            _hasTimeToHome = state.TimeToHomeMinutes is >= 0 and <= 255;
            _hasTimeToDim = state.TimeToDimMinutes is >= 0 and <= 255;
            _hasScreensaver = state.Screensaver is not null;
            _hasHomeItem = state.HomeScreenActiveItem is >= 0 and <= 255;
            if (_hasBrightness) _brightness = state.Brightness!.Value;
            if (_hasDirection) _rollerDirectionIndex = state.RollerDirection!.Value;
            if (_hasLowBattery) _lowBatteryPercent = state.LowBatteryPercent!.Value;
            if (_hasLanguage) _languageIndex = state.Language!.Value;
            if (_hasTimeToHome) _timeToHomeMinutes = state.TimeToHomeMinutes!.Value;
            if (_hasTimeToDim) _timeToDimMinutes = state.TimeToDimMinutes!.Value;
            if (_hasScreensaver)
            {
                _screensaverMode = state.Screensaver!.Value.Mode;
                _screensaverItem = state.Screensaver.Value.Item;
            }
            if (_hasHomeItem) _homeScreenActiveItem = state.HomeScreenActiveItem!.Value;
            _isConnected = _hasBrightness || _hasDirection || _hasLowBattery ||
                _hasLanguage || _hasTimeToHome || _hasTimeToDim ||
                _hasScreensaver || _hasHomeItem;
            ErrorText = state.Error ?? string.Empty;
            StatusText = _isConnected ? AppStrings.Text("CoolingPadStatusConnected") : string.Empty;
            OnPropertyChanged(string.Empty);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _isConnected = false;
            ErrorText = exception.Message;
            StatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [NotProfileScoped]
    internal async Task ApplyAsync(CancellationToken cancellationToken = default)
    {
        if (!CanEdit || _service is null) return;
        IsBusy = true;
        try
        {
            if (_hasBrightness)
            {
                await _service.SetBrightnessAsync((int)Math.Round(Brightness), cancellationToken)
                    .ConfigureAwait(false);
            }
            if (_hasDirection)
            {
                await _service.SetRollerDirectionAsync(RollerDirectionIndex, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (_hasLowBattery)
            {
                await _service.SetLowBatteryPercentAsync(
                    (int)Math.Round(LowBatteryPercent), cancellationToken).ConfigureAwait(false);
            }
            if (_hasLanguage)
            {
                await _service.SetLanguageAsync(LanguageIndex, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (_hasTimeToHome)
            {
                await _service.SetTimeToHomeAsync(TimeToHomeMinutes, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (_hasTimeToDim)
            {
                await _service.SetTimeToDimAsync(TimeToDimMinutes, cancellationToken)
                    .ConfigureAwait(false);
            }
            if (_hasScreensaver)
            {
                await _service.SetScreensaverAsync(
                    ScreensaverMode,
                    ScreensaverItem,
                    cancellationToken).ConfigureAwait(false);
            }
            if (_hasHomeItem)
            {
                await _service.SetHomeScreenActiveItemAsync(
                    HomeScreenActiveItem,
                    cancellationToken).ConfigureAwait(false);
            }
            StatusText = AppStrings.Text("BlackSharkSaved");
            ErrorText = string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_service is { } service) await service.DisposeAsync().ConfigureAwait(false);
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new(propertyName));

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }
}
