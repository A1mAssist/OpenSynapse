using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// OLED settings for the verified Kraken V4 Pro (0567/0568) Billie channel. The
/// Wireless Control Pod (0566) is control-only and is not assigned an OLED surface.
/// </summary>
public sealed partial class RazerControlPodAccessoryViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly ushort _productId;
    private readonly Action<string>? _diagnostic;
    private readonly Func<CancellationToken, Task<IRazerOledService?>> _connect;
    private readonly DispatcherQueue? _dispatcher = DispatcherQueue.GetForCurrentThread();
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
    private readonly bool _isKraken;
    private int[] _timeToHomeOptionValues = [];
    private string[] _timeToHomeOptionLabels = [];
    private int[] _timeToDimOptionValues = [];
    private string[] _timeToDimOptionLabels = [];
    private int _timeToHomeIndex;
    private int _timeToDimIndex;
    private string _krakenChoiceError = string.Empty;
    private RazerControlPodState? _loadedState;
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

    internal RazerControlPodAccessoryViewModel(RazerHeadsetAudioConnection connection, Action<string>? diagnostic)
        : this(connection.ProductId, token => Task.Run<IRazerOledService?>(
            () => RazerKrakenOledService.Open(connection, diagnostic), token), diagnostic)
    {
    }

    internal RazerControlPodAccessoryViewModel(ushort productId, Action<string>? diagnostic = null)
        : this(productId, CreateConnect(productId, diagnostic), diagnostic)
    {
    }

    internal RazerControlPodAccessoryViewModel(
        ushort productId,
        Func<CancellationToken, Task<IRazerOledService?>> connect,
        Action<string>? diagnostic = null)
    {
        _productId = productId;
        _isKraken = productId is 0x0567 or 0x0568;
        _diagnostic = diagnostic;
        _connect = connect;
        OledContent = new OledContentViewModel(
            BuildOledContentCapability,
            () => _service is null ? null : new RazerOledServiceContentAdapter(_service),
            () => PerformanceMonitor,
            _service is null
                ? null
                : (payload, token) => _service.SetSystemInformationAsync(payload, token),
            null,
            () => checked((byte)AdvancedSystemInfoTemperatureFormatIndex),
            () => OledDisplayOptions.ToTimeFormatWire(AdvancedSystemInfoTimeFormatIndex),
            () => 0,
            () => new OpenSynapse.Windows.Sensors.WindowsPowerSourceProvider().BatteryPercent,
            () =>
            {
                if (IsBusy) return false;
                IsBusy = true;
                return true;
            },
            () => IsBusy = false,
            diagnostic);
    }

    private static Func<CancellationToken, Task<IRazerOledService?>> CreateConnect(
        ushort productId,
        Action<string>? diagnostic) =>
        productId is 0x0567 or 0x0568
            ? async cancellationToken => (IRazerOledService?)await RazerKrakenOledService.ConnectAsync(
                productId, diagnostic, cancellationToken).ConfigureAwait(false)
            : async cancellationToken => (IRazerOledService?)await RazerControlPodAccessoryService.ConnectAsync(
                productId, diagnostic, cancellationToken).ConfigureAwait(false);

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
            OnPropertyChanged(nameof(CanEditAdvanced));
            OledContent?.RefreshCapability();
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
    public bool CanEditTimeToHome => CanEdit && _hasTimeToHome &&
        (!_isKraken || IsSupportedKrakenChoice(_timeToHomeMinutes));
    public bool CanEditTimeToDim => CanEdit && _hasTimeToDim &&
        (!_isKraken || IsSupportedKrakenChoice(_timeToDimMinutes));
    public bool CanEditScreensaver => CanEdit && _hasScreensaver;
    public bool CanEditHomeItem => CanEdit && _hasHomeItem;
    public bool IsKrakenOled => _isKraken;
    public Visibility LanguageVisibility => _hasLanguage ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToHomeVisibility => _hasTimeToHome ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToDimVisibility => _hasTimeToDim ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToHomeComboVisibility =>
        _isKraken && _hasTimeToHome ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToHomeRawVisibility =>
        !_isKraken && _hasTimeToHome ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToDimComboVisibility =>
        _isKraken && _hasTimeToDim ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TimeToDimRawVisibility =>
        !_isKraken && _hasTimeToDim ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LowBatteryVisibility =>
        _hasLowBattery ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DirectionVisibility =>
        _hasDirection ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ScreensaverVisibility => _hasScreensaver ? Visibility.Visible : Visibility.Collapsed;
    public Visibility HomeItemVisibility => _hasHomeItem ? Visibility.Visible : Visibility.Collapsed;
    public string TimeToHomeLabel => AppStrings.Text(
        _isKraken ? "KrakenOledTimeToHome" : "AccessoryControlPodTimeToHome");
    public string TimeToDimLabel => AppStrings.Text(
        _isKraken ? "KrakenOledTimeToDim" : "AccessoryControlPodTimeToDim");
    public IReadOnlyList<string> TimeToHomeOptions => _timeToHomeOptionLabels;
    public IReadOnlyList<string> TimeToDimOptions => _timeToDimOptionLabels;
    public int TimeToHomeIndex
    {
        get => _timeToHomeIndex;
        set
        {
            if (!_isKraken || value < 0 || value >= _timeToHomeOptionValues.Length) return;
            if (SetField(ref _timeToHomeIndex, value))
            {
                _timeToHomeMinutes = _timeToHomeOptionValues[value];
                OnPropertyChanged(nameof(TimeToHomeMinutes));
                OnPropertyChanged(nameof(CanEditTimeToHome));
            }
        }
    }
    public int TimeToDimIndex
    {
        get => _timeToDimIndex;
        set
        {
            if (!_isKraken || value < 0 || value >= _timeToDimOptionValues.Length) return;
            if (SetField(ref _timeToDimIndex, value))
            {
                _timeToDimMinutes = _timeToDimOptionValues[value];
                OnPropertyChanged(nameof(TimeToDimMinutes));
                OnPropertyChanged(nameof(CanEditTimeToDim));
            }
        }
    }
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
        set
        {
            if (SetField(ref _timeToHomeMinutes, Math.Clamp(value, 0, 255)))
                OnPropertyChanged(nameof(CanEditTimeToHome));
        }
    }
    public int TimeToDimMinutes
    {
        get => _timeToDimMinutes;
        set
        {
            if (SetField(ref _timeToDimMinutes, Math.Clamp(value, 0, 255)))
                OnPropertyChanged(nameof(CanEditTimeToDim));
        }
    }
    public int ScreensaverMode
    {
        get => _screensaverMode;
        set
        {
            if (SetField(ref _screensaverMode, Math.Clamp(value, 0, _isKraken ? 1 : 255)))
                OnPropertyChanged(nameof(ScreensaverEnabled));
        }
    }
    public bool ScreensaverEnabled
    {
        get => _screensaverMode != 0;
        set => ScreensaverMode = value ? 1 : 0;
    }
    public int ScreensaverItem
    {
        get => _screensaverItem;
        set => SetField(ref _screensaverItem, Math.Clamp(value, 0, _isKraken ? 2 : 255));
    }
    public int HomeScreenActiveItem
    {
        get => _homeScreenActiveItem;
        set => SetField(ref _homeScreenActiveItem, Math.Clamp(value, 0, _isKraken ? 7 : 255));
    }
    public IReadOnlyList<string> HomeScreenItemOptions => OledDisplayOptions.HomeTypes;
    public IReadOnlyList<string> ScreensaverItemOptions =>
        Enumerable.Range(1, 3).Select(index => index.ToString()).ToArray();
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

    internal Task RefreshAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => RefreshCoreAsync(cancellationToken));

    private async Task RefreshCoreAsync(CancellationToken cancellationToken)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            _service ??= await _connect(cancellationToken);
            if (_service is null)
            {
                _isConnected = false;
                ErrorText = $"No OLED control channel found for {_productId:X4}.";
                StatusText = string.Empty;
                return;
            }

            var state = await _service.ReadStateAsync(cancellationToken);
            _hasBrightness = state.Brightness is >= 0 and <= 100;
            _hasDirection = state.RollerDirection is 0 or 1;
            _hasLowBattery = state.LowBatteryPercent is >= 0 and <= 100;
            _hasLanguage = state.Language is >= 0 and <= 5;
            _hasTimeToHome = state.TimeToHomeMinutes is >= 0 and <= 255;
            _hasTimeToDim = state.TimeToDimMinutes is >= 0 and <= 255;
            _hasScreensaver = state.Screensaver is { Mode: <= 1, Item: <= 2 } ||
                (!_isKraken && state.Screensaver is not null);
            _hasHomeItem = state.HomeScreenActiveItem is >= 0 and <= 255 &&
                (!_isKraken || state.HomeScreenActiveItem <= 7);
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
            _loadedState = state;
            ApplyKrakenOptions(state);
            await RefreshAdvancedAsync(cancellationToken);
            _isConnected = _hasBrightness || _hasDirection || _hasLowBattery ||
                _hasLanguage || _hasTimeToHome || _hasTimeToDim ||
                _hasScreensaver || _hasHomeItem || HasAdvancedState;
            ErrorText = string.Join("; ", new[] { state.Error, _advancedError, _krakenChoiceError }
                .Where(message => !string.IsNullOrWhiteSpace(message)));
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
    internal Task ApplyAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => !CanEdit || _service is null || _loadedState is null
            ? Task.CompletedTask : ApplyOledTransactionCoreAsync(cancellationToken));

    [NotProfileScoped]
    internal Task ApplyOledTransactionAsync(CancellationToken cancellationToken) =>
        RunOnUiThreadAsync(() => ApplyOledTransactionCoreAsync(cancellationToken));

    [NotProfileScoped]
    internal Task ApplyPersistedProfileAsync(
        HeadsetProfileSettings settings,
        CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => ApplyPersistedProfileCoreAsync(settings, cancellationToken));

    internal Task PublishSystemInformationAsync(CancellationToken cancellationToken = default) =>
        RunOnUiThreadAsync(() => PublishSystemInformationCoreAsync(cancellationToken));

    private void ApplyKrakenOptions(RazerControlPodState state)
    {
        _krakenChoiceError = string.Empty;
        if (!_isKraken)
        {
            _timeToHomeOptionValues = [];
            _timeToHomeOptionLabels = [];
            _timeToDimOptionValues = [];
            _timeToDimOptionLabels = [];
            _timeToHomeIndex = 0;
            _timeToDimIndex = 0;
            OnPropertyChanged(nameof(TimeToHomeOptions));
            OnPropertyChanged(nameof(TimeToDimOptions));
            OnPropertyChanged(nameof(TimeToHomeIndex));
            OnPropertyChanged(nameof(TimeToDimIndex));
            OnPropertyChanged(nameof(CanEditTimeToHome));
            OnPropertyChanged(nameof(CanEditTimeToDim));
            return;
        }

        (_timeToHomeOptionValues, _timeToHomeOptionLabels, _timeToHomeIndex) =
            BuildOptions(state.TimeToHomeMinutes, seconds =>
                AppStrings.FormatText("OledSecondsFormat", seconds * 5));
        (_timeToDimOptionValues, _timeToDimOptionLabels, _timeToDimIndex) =
            BuildOptions(state.TimeToDimMinutes, minutes =>
                AppStrings.FormatText("OledMinutesFormat", minutes));
        if (state.TimeToHomeMinutes is { } home && !IsSupportedKrakenChoice(home))
        {
            _krakenChoiceError = AppendKrakenChoiceError(
                _krakenChoiceError, AppStrings.Text("KrakenOledTimeToHome"), home);
        }
        if (state.TimeToDimMinutes is { } dim && !IsSupportedKrakenChoice(dim))
        {
            _krakenChoiceError = AppendKrakenChoiceError(
                _krakenChoiceError, AppStrings.Text("KrakenOledTimeToDim"), dim);
        }
        OnPropertyChanged(nameof(TimeToHomeOptions));
        OnPropertyChanged(nameof(TimeToDimOptions));
        OnPropertyChanged(nameof(TimeToHomeIndex));
        OnPropertyChanged(nameof(TimeToDimIndex));
        OnPropertyChanged(nameof(CanEditTimeToHome));
        OnPropertyChanged(nameof(CanEditTimeToDim));
    }

    internal static bool IsSupportedKrakenChoice(int value) => value is >= 1 and <= 4;

    private static string AppendKrakenChoiceError(
        string existing,
        string label,
        int value)
    {
        var detail = $"{label}: {AppStrings.FormatText("OledUnknownRawValue", $"0x{value:X2}")}";
        return string.IsNullOrWhiteSpace(existing) ? detail : $"{existing}; {detail}";
    }

    private static (int[] Values, string[] Labels, int Index) BuildOptions(
        int? actual,
        Func<int, string> format)
    {
        var values = new List<int> { 1, 2, 3, 4 };
        if (actual is { } raw && raw is < 1 or > 4)
        {
            values.Add(raw);
        }

        var labels = values.Select(format).ToArray();
        if (actual is { } unknown && unknown is < 1 or > 4)
        {
            labels[^1] = AppStrings.FormatText("OledUnknownRawValue", $"0x{unknown:X2}");
        }

        return (values.ToArray(), labels, actual is { } current ? values.IndexOf(current) : -1);
    }

    public async ValueTask DisposeAsync()
    {
        await OledContent.DisposeAsync().ConfigureAwait(false);
        if (_service is { } service) await service.DisposeAsync().ConfigureAwait(false);
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;

    private Task RunOnUiThreadAsync(Func<Task> action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess) return action();
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        // Complete only after the operation's cancellation recovery and UI cleanup finish.
        if (!_dispatcher.TryEnqueue(async () =>
        {
            try { await action(); completion.TrySetResult(); }
            catch (OperationCanceledException exception) { completion.TrySetCanceled(exception.CancellationToken); }
            catch (Exception exception) { completion.TrySetException(exception); }
        }))
            completion.TrySetException(new InvalidOperationException(
                "The OLED UI dispatcher is unavailable."));
        return completion.Task;
    }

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
