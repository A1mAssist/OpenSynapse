using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.Storage;

namespace OpenSynapse.App.ViewModels;

internal sealed record OledContentCapability(
    bool Visible,
    bool CanEdit,
    bool UploadSupported,
    string? UploadHint,
    bool LiveSystemAvailable,
    bool LiveSystemLayoutReady,
    string? LiveSystemHint,
    bool AudioHardwareSupported,
    bool AudioLayoutReady,
    string? AudioHint,
    // The original middleware scales the visualizer to height - 20 when the media
    // information row is enabled and to the full height otherwise. Callers that know
    // the layout pass it; the default keeps the bars clear of the reserved row.
    bool MediaInformationEnabled = true);

/// <summary>
/// Shared image upload and default-off live publisher surface for BlackWidow
/// 02B3/02B4 and Kraken 0567/0568. Image binary content lives on the device and is
/// not written into profile snapshots; the profile continues to select slots/layout.
/// </summary>
public sealed class OledContentViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private sealed class DelegateProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    private readonly Func<OledContentCapability> _getCapability;
    private readonly Func<IRazerOledContentService?> _getContentService;
    private readonly Func<IPerformanceMonitor?> _getPerformanceMonitor;
    private readonly Func<ReadOnlyMemory<byte>, CancellationToken, Task>? _setSystemInformation;
    private readonly Func<byte, ReadOnlyMemory<byte>, CancellationToken, Task>? _setAudioMeter;
    private readonly Func<byte> _getTemperatureUnit;
    private readonly Func<int> _getTimeFormatWire;
    private readonly Func<byte> _getVisualizerType;
    private readonly Func<int?> _getLaptopBatteryPercent;
    private readonly Func<bool> _tryBeginOperation;
    private readonly Action _endOperation;
    private readonly Action<string>? _diagnostic;
    private readonly DispatcherQueue? _dispatcher;
    private readonly SemaphoreSlim _liveLifecycle = new(1, 1);
    private readonly SemaphoreSlim _uploadGate = new(1, 1);
    private readonly string[] _kindOptions;
    private readonly string[] _imageSlots;
    private readonly string[] _animationSlots;

    private OledContentCapability _capability;
    private int _selectedKindIndex;
    private int _selectedSlotIndex;
    private double _frameIntervalMs = 100;
    private string _selectedFileName = string.Empty;
    private string _selectedImageDetail = string.Empty;
    private byte[]? _selectedRaw;
    private int _selectedFrames;
    private bool _isBusy;
    private double _uploadProgress;
    private string _uploadStatusText = string.Empty;
    private string _uploadErrorText = string.Empty;
    private bool _liveSystemEnabled;
    private string _liveSystemStatusText = string.Empty;
    private string _liveSystemErrorText = string.Empty;
    private bool _liveAudioEnabled;
    private string _liveAudioStatusText = string.Empty;
    private string _liveAudioErrorText = string.Empty;
    private RazerOledLivePublisher? _systemPublisher;
    private RazerOledLivePublisher? _audioPublisher;
    private WindowsOledAudioMeterSource? _audioSource;
    private bool _disposed;

    internal OledContentViewModel(
        Func<OledContentCapability> getCapability,
        Func<IRazerOledContentService?> getContentService,
        Func<IPerformanceMonitor?> getPerformanceMonitor,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task>? setSystemInformation,
        Func<byte, ReadOnlyMemory<byte>, CancellationToken, Task>? setAudioMeter,
        Func<byte> getTemperatureUnit,
        Func<int> getTimeFormatWire,
        Func<byte> getVisualizerType,
        Func<int?> getLaptopBatteryPercent,
        Func<bool> tryBeginOperation,
        Action endOperation,
        Action<string>? diagnostic = null)
    {
        _getCapability = getCapability ?? throw new ArgumentNullException(nameof(getCapability));
        _getContentService = getContentService ?? throw new ArgumentNullException(nameof(getContentService));
        _getPerformanceMonitor = getPerformanceMonitor ?? throw new ArgumentNullException(nameof(getPerformanceMonitor));
        _setSystemInformation = setSystemInformation;
        _setAudioMeter = setAudioMeter;
        _getTemperatureUnit = getTemperatureUnit;
        _getTimeFormatWire = getTimeFormatWire;
        _getVisualizerType = getVisualizerType;
        _getLaptopBatteryPercent = getLaptopBatteryPercent;
        _tryBeginOperation = tryBeginOperation;
        _endOperation = endOperation;
        _diagnostic = diagnostic;
        _dispatcher = DispatcherQueue.GetForCurrentThread();
        _kindOptions =
        [
            AppStrings.Text("OledContentKindImage"),
            AppStrings.Text("OledContentKindAnimation"),
        ];
        _imageSlots = OledDisplayOptions.ImageSlots.ToArray();
        _animationSlots = OledDisplayOptions.AnimationSlots.ToArray();
        _capability = _getCapability();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string SectionTitle => AppStrings.Text("OledContentSection");
    public string SlotLabel => AppStrings.Text(
        SelectedKindIndex == 0 ? "OledImageUploadSlot" : "OledAnimationUploadSlot");
    public string FormatHint => AppStrings.Text("OledImageFormatHint");
    public string ChooseFileLabel => AppStrings.Text("OledChooseImageFile");
    public string UploadLabel => AppStrings.Text("OledUploadImage");
    public string FrameIntervalLabel => AppStrings.Text("OledFrameInterval");
    public string LiveSystemSectionTitle => AppStrings.Text("OledLiveSystemInfoSection");
    public string LiveSystemToggleLabel => AppStrings.Text("OledLiveSystemInfoToggle");
    public string LiveAudioToggleLabel => AppStrings.Text("OledLiveAudioToggle");
    public string LocalAudioSourceLabel => AppStrings.Text("OledLiveAudioLocalSource");
    public IReadOnlyList<string> KindOptions => _kindOptions;
    public IReadOnlyList<string> SlotOptions => SelectedKindIndex == 0 ? _imageSlots : _animationSlots;
    public Visibility ContentVisibility => _capability.Visible ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AnimationOptionsVisibility =>
        SelectedKindIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility UploadUnavailableVisibility =>
        _capability.Visible && !_capability.UploadSupported &&
        !string.IsNullOrWhiteSpace(_capability.UploadHint)
            ? Visibility.Visible
            : Visibility.Collapsed;
    public string UploadUnavailableText => _capability.UploadHint ?? string.Empty;
    public Visibility UploadProgressVisibility =>
        IsBusy ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LiveSystemHintVisibility =>
        !string.IsNullOrWhiteSpace(LiveSystemHint) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LiveSystemErrorVisibility =>
        !string.IsNullOrWhiteSpace(LiveSystemErrorText) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LiveAudioHintVisibility =>
        !string.IsNullOrWhiteSpace(LiveAudioHint) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LiveAudioErrorVisibility =>
        !string.IsNullOrWhiteSpace(LiveAudioErrorText) ? Visibility.Visible : Visibility.Collapsed;
    public string LiveSystemHint => _capability.LiveSystemHint ?? string.Empty;
    public string LiveAudioHint => _capability.AudioHint ?? string.Empty;
    public bool HasUploadError => !string.IsNullOrWhiteSpace(UploadErrorText);
    public bool HasLiveSystemError => !string.IsNullOrWhiteSpace(LiveSystemErrorText);
    public bool HasLiveAudioError => !string.IsNullOrWhiteSpace(LiveAudioErrorText);
    public bool CanChooseFile => _capability.Visible && !_isBusy;
    public bool CanUpload =>
        _capability.CanEdit && _capability.UploadSupported && !_isBusy &&
        _selectedRaw is { Length: > 0 };
    public bool CanToggleLiveSystemInfo =>
        _capability.CanEdit && _capability.LiveSystemAvailable &&
        _capability.LiveSystemLayoutReady && _setSystemInformation is not null;
    public bool CanToggleLiveAudio =>
        _capability.CanEdit && _capability.AudioHardwareSupported &&
        _capability.AudioLayoutReady && _setAudioMeter is not null;
    public string LiveSystemAvailabilityText =>
        _capability.LiveSystemAvailable
            ? AppStrings.Text("OledLiveSystemInfoToggle")
            : AppStrings.Text("OledLiveSystemInfoUnavailable");
    public string LiveAudioAvailabilityText =>
        _capability.AudioHardwareSupported
            ? AppStrings.Text("OledLiveAudioToggle")
            : AppStrings.Text("OledAudioMeterUnsupported");
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanChooseFile));
            OnPropertyChanged(nameof(CanUpload));
            OnPropertyChanged(nameof(UploadProgressVisibility));
        }
    }
    public int SelectedKindIndex
    {
        get => _selectedKindIndex;
        set
        {
            var normalized = Math.Clamp(value, 0, 1);
            if (!SetField(ref _selectedKindIndex, normalized)) return;
            SelectedSlotIndex = Math.Min(SelectedSlotIndex, normalized == 0 ? 9 : 5);
            ClearSelectedFile();
            OnPropertyChanged(nameof(SlotOptions));
            OnPropertyChanged(nameof(AnimationOptionsVisibility));
            OnPropertyChanged(nameof(SlotLabel));
        }
    }
    public int SelectedSlotIndex
    {
        get => _selectedSlotIndex;
        set => SetField(ref _selectedSlotIndex, Math.Clamp(value, 0, SelectedKindIndex == 0 ? 9 : 5));
    }
    public double FrameIntervalMs
    {
        get => _frameIntervalMs;
        set => SetField(ref _frameIntervalMs, Math.Clamp(value, 30, 1000));
    }
    public string SelectedFileName
    {
        get => _selectedFileName;
        private set => SetField(ref _selectedFileName, value);
    }
    public string SelectedImageDetail
    {
        get => _selectedImageDetail;
        private set => SetField(ref _selectedImageDetail, value);
    }
    public double UploadProgress
    {
        get => _uploadProgress;
        private set => SetField(ref _uploadProgress, Math.Clamp(value, 0, 100));
    }
    public string UploadStatusText
    {
        get => _uploadStatusText;
        private set => SetField(ref _uploadStatusText, value);
    }
    public string UploadErrorText
    {
        get => _uploadErrorText;
        private set
        {
            if (!SetField(ref _uploadErrorText, value)) return;
            OnPropertyChanged(nameof(HasUploadError));
        }
    }
    public bool LiveSystemInfoEnabled
    {
        get => _liveSystemEnabled;
        set
        {
            if (_liveSystemEnabled == value) return;
            if (value && !CanToggleLiveSystemInfo)
            {
                OnPropertyChanged();
                return;
            }
            _liveSystemEnabled = value;
            OnPropertyChanged();
            _ = ChangeLiveSystemAsync(value);
        }
    }
    public string LiveSystemStatusText
    {
        get => _liveSystemStatusText;
        private set => SetField(ref _liveSystemStatusText, value);
    }
    public string LiveSystemErrorText
    {
        get => _liveSystemErrorText;
        private set
        {
            if (!SetField(ref _liveSystemErrorText, value)) return;
            OnPropertyChanged(nameof(HasLiveSystemError));
            OnPropertyChanged(nameof(LiveSystemErrorVisibility));
        }
    }
    public bool LiveAudioEnabled
    {
        get => _liveAudioEnabled;
        set
        {
            if (_liveAudioEnabled == value) return;
            if (value && !CanToggleLiveAudio)
            {
                OnPropertyChanged();
                return;
            }
            _liveAudioEnabled = value;
            OnPropertyChanged();
            _ = ChangeLiveAudioAsync(value);
        }
    }
    public string LiveAudioStatusText
    {
        get => _liveAudioStatusText;
        private set => SetField(ref _liveAudioStatusText, value);
    }
    public string LiveAudioErrorText
    {
        get => _liveAudioErrorText;
        private set
        {
            if (!SetField(ref _liveAudioErrorText, value)) return;
            OnPropertyChanged(nameof(HasLiveAudioError));
            OnPropertyChanged(nameof(LiveAudioErrorVisibility));
        }
    }

    internal void RefreshCapability()
    {
        if (_disposed) return;
        _capability = _getCapability();
        OnPropertyChanged(string.Empty);
        if (!_capability.Visible ||
            (_liveSystemEnabled &&
                (!_capability.CanEdit || !_capability.LiveSystemAvailable ||
                 !_capability.LiveSystemLayoutReady)))
        {
            if (_liveSystemEnabled)
            {
                _liveSystemEnabled = false;
                OnPropertyChanged(nameof(LiveSystemInfoEnabled));
                _ = StopLiveSystemAsync();
            }
        }
        if (!_capability.Visible ||
            (_liveAudioEnabled &&
                (!_capability.CanEdit || !_capability.AudioHardwareSupported ||
                 !_capability.AudioLayoutReady)))
        {
            if (_liveAudioEnabled)
            {
                _liveAudioEnabled = false;
                OnPropertyChanged(nameof(LiveAudioEnabled));
                _ = StopLiveAudioAsync();
            }
        }
    }

    internal async Task LoadSelectedFileAsync(StorageFile file)
    {
        if (_disposed || file is null) return;
        if (!_capability.Visible) return;
        try
        {
            var kind = SelectedKindIndex == 0
                ? RazerOledImageKind.HomeImage
                : RazerOledImageKind.Animation;
            var decoded = await OledImageContentDecoder.DecodeAsync(file, kind).ConfigureAwait(true);
            _selectedRaw = decoded.RawBinary;
            _selectedFrames = decoded.Frames;
            SelectedFileName = file.Name;
            SelectedImageDetail = decoded.Detail;
            if (kind == RazerOledImageKind.Animation && decoded.FrameIntervalMs is { } interval)
                FrameIntervalMs = interval;
            UploadErrorText = string.Empty;
            UploadStatusText = string.Empty;
            UploadProgress = 0;
            OnPropertyChanged(nameof(CanUpload));
        }
        catch (Exception exception)
        {
            ClearSelectedFile();
            UploadErrorText = exception.Message;
            UploadStatusText = string.Empty;
            _diagnostic?.Invoke($"OLED content decode failed: {exception.Message}");
        }
    }

    internal async Task UploadAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || !CanUpload) return;
        if (!_tryBeginOperation()) return;
        await _uploadGate.WaitAsync(cancellationToken).ConfigureAwait(true);
        try
        {
            if (_disposed || _selectedRaw is null || !_capability.UploadSupported) return;
            var service = _getContentService()
                ?? throw new NotSupportedException(
                    AppStrings.Text("OledFlashUnavailable"));
            if (!service.SupportsOledImageContent)
                throw new NotSupportedException(AppStrings.Text("OledFlashUnavailable"));
            IsBusy = true;
            UploadErrorText = string.Empty;
            UploadStatusText = AppStrings.Text("OledUploadInProgress");
            UploadProgress = 0;
            var progress = new DelegateProgress(value =>
                OnUi(() => UploadProgress = value));
            var kind = SelectedKindIndex == 0
                ? RazerOledImageKind.HomeImage
                : RazerOledImageKind.Animation;
            var request = new RazerOledContentUploadRequest(
                kind,
                SelectedSlotIndex,
                _selectedRaw.ToArray(),
                kind == RazerOledImageKind.Animation
                    ? checked((int)Math.Round(FrameIntervalMs))
                    : null);
            var result = await service.UploadOledContentAsync(
                request, progress, cancellationToken).ConfigureAwait(true);
            UploadProgress = 100;
            UploadStatusText = $"{AppStrings.Text("OledUploadComplete")} · " +
                $"slot {result.UserSlot + 1} · {result.PacketCount} packets";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            UploadStatusText = string.Empty;
        }
        catch (Exception exception)
        {
            UploadErrorText = exception.Message;
            UploadStatusText = AppStrings.Text("OledUploadFailed");
            _diagnostic?.Invoke($"OLED content upload failed: {exception.Message}");
        }
        finally
        {
            IsBusy = false;
            _endOperation();
            _uploadGate.Release();
        }
    }

    internal async Task StopAllAsync()
    {
        if (_liveSystemEnabled || _systemPublisher is not null)
        {
            _liveSystemEnabled = false;
            OnUi(() => OnPropertyChanged(nameof(LiveSystemInfoEnabled)));
            await StopLiveSystemAsync().ConfigureAwait(false);
        }
        if (_liveAudioEnabled || _audioPublisher is not null || _audioSource is not null)
        {
            _liveAudioEnabled = false;
            OnUi(() => OnPropertyChanged(nameof(LiveAudioEnabled)));
            await StopLiveAudioAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        await StopAllAsync().ConfigureAwait(false);
        _disposed = true;
    }

    private async Task ChangeLiveSystemAsync(bool enabled)
    {
        await _liveLifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                await StopLiveSystemLockedAsync().ConfigureAwait(false);
                var publisher = new RazerOledLivePublisher(
                    PublishSystemOnceAsync,
                    TimeSpan.FromSeconds(1),
                    status => OnUi(() => ApplySystemStatus(status)),
                    maxConsecutiveFailures: 5,
                    initialBackoff: TimeSpan.FromSeconds(1),
                    maximumBackoff: TimeSpan.FromSeconds(16),
                    diagnostic: _diagnostic);
                _systemPublisher = publisher;
                await publisher.StartAsync().ConfigureAwait(false);
            }
            else
            {
                await StopLiveSystemLockedAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"OLED live system start failed: {exception.Message}");
            OnUi(() =>
            {
                _liveSystemEnabled = false;
                LiveSystemErrorText = exception.Message;
                LiveSystemStatusText = AppStrings.Text("OledLiveStopped");
                OnPropertyChanged(nameof(LiveSystemInfoEnabled));
            });
        }
        finally
        {
            _liveLifecycle.Release();
        }
    }

    private async Task StopLiveSystemAsync()
    {
        await _liveLifecycle.WaitAsync().ConfigureAwait(false);
        try { await StopLiveSystemLockedAsync().ConfigureAwait(false); }
        finally { _liveLifecycle.Release(); }
    }

    private async Task StopLiveSystemLockedAsync()
    {
        var publisher = _systemPublisher;
        _systemPublisher = null;
        if (publisher is null) return;
        await publisher.StopAsync().ConfigureAwait(false);
        await publisher.DisposeAsync().ConfigureAwait(false);
    }

    private async Task ChangeLiveAudioAsync(bool enabled)
    {
        await _liveLifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (enabled)
            {
                await StopLiveAudioLockedAsync().ConfigureAwait(false);
                var source = new WindowsOledAudioMeterSource();
                await source.StartAsync(CancellationToken.None).ConfigureAwait(false);
                _audioSource = source;
                var publisher = new RazerOledLivePublisher(
                    PublishAudioOnceAsync,
                    TimeSpan.FromMilliseconds(40),
                    status => OnUi(() => ApplyAudioStatus(status)),
                    maxConsecutiveFailures: 5,
                    initialBackoff: TimeSpan.FromMilliseconds(200),
                    maximumBackoff: TimeSpan.FromSeconds(5),
                    diagnostic: _diagnostic);
                _audioPublisher = publisher;
                await publisher.StartAsync().ConfigureAwait(false);
            }
            else
            {
                await StopLiveAudioLockedAsync().ConfigureAwait(false);
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"OLED live audio start failed: {exception.Message}");
            await StopLiveAudioLockedAsync().ConfigureAwait(false);
            OnUi(() =>
            {
                _liveAudioEnabled = false;
                LiveAudioErrorText = exception.Message;
                LiveAudioStatusText = AppStrings.Text("OledLiveStopped");
                OnPropertyChanged(nameof(LiveAudioEnabled));
            });
        }
        finally
        {
            _liveLifecycle.Release();
        }
    }

    private async Task StopLiveAudioAsync()
    {
        await _liveLifecycle.WaitAsync().ConfigureAwait(false);
        try { await StopLiveAudioLockedAsync().ConfigureAwait(false); }
        finally { _liveLifecycle.Release(); }
    }

    private async Task StopLiveAudioLockedAsync()
    {
        var publisher = _audioPublisher;
        _audioPublisher = null;
        if (publisher is not null)
        {
            await publisher.StopAsync().ConfigureAwait(false);
            await publisher.DisposeAsync().ConfigureAwait(false);
        }
        var source = _audioSource;
        _audioSource = null;
        if (source is not null)
        {
            try { await source.StopAsync().ConfigureAwait(false); }
            catch (Exception exception) { _diagnostic?.Invoke($"OLED audio stop failed: {exception.Message}"); }
            await source.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async ValueTask PublishSystemOnceAsync(CancellationToken cancellationToken)
    {
        var capability = _getCapability();
        if (!capability.CanEdit || !capability.LiveSystemAvailable ||
            !capability.LiveSystemLayoutReady)
        {
            throw new InvalidOperationException(
                AppStrings.Text("OledLiveSystemInfoEnableLayout"));
        }
        var monitor = _getPerformanceMonitor()
            ?? throw new InvalidOperationException(
                AppStrings.Text("OledLiveSystemInfoUnavailable"));
        var setter = _setSystemInformation
            ?? throw new InvalidOperationException(
                AppStrings.Text("OledLiveSystemInfoUnavailable"));
        var snapshot = await monitor.SampleAsync(cancellationToken).ConfigureAwait(false);
        var battery = _getLaptopBatteryPercent();
        var temperatureUnit = _getTemperatureUnit();
        var timeFormat = _getTimeFormatWire();
        if (temperatureUnit > 1 || timeFormat is < 0 or > 2)
            throw new InvalidOperationException("OLED live system format is out of range.");
        var payload = RazerOledProfileCodec.BuildSystemInformation(
            snapshot,
            battery,
            temperatureUnit,
            checked((byte)timeFormat));
        await setter(payload, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask PublishAudioOnceAsync(CancellationToken cancellationToken)
    {
        var capability = _getCapability();
        if (!capability.CanEdit || !capability.AudioHardwareSupported ||
            !capability.AudioLayoutReady)
        {
            throw new InvalidOperationException(
                AppStrings.Text("OledLiveAudioEnableLayout"));
        }
        var source = _audioSource
            ?? throw new InvalidOperationException(
                AppStrings.Text("OledLiveAudioUnavailable"));
        var setter = _setAudioMeter
            ?? throw new InvalidOperationException(
                AppStrings.Text("OledLiveAudioUnavailable"));
        // The middleware rescales the visualizer whenever the audio layout changes, so
        // the range is re-read per publish instead of being fixed at start.
        source.MaximumAmplitude = WindowsOledAudioMeterSource.ResolveMaximumAmplitude(
            capability.MediaInformationEnabled);
        var amplitudes = source.ReadChangedAmplitudes();
        if (amplitudes is null) return;
        await setter(_getVisualizerType(), amplitudes, cancellationToken).ConfigureAwait(false);
    }

    private void ApplySystemStatus(RazerOledLiveStatus status)
    {
        switch (status.State)
        {
            case RazerOledLiveState.Running:
                LiveSystemStatusText = AppStrings.Text("OledLiveRunning");
                LiveSystemErrorText = string.Empty;
                break;
            case RazerOledLiveState.Retrying:
                LiveSystemStatusText = AppStrings.FormatText(
                    "OledLiveRetry",
                    Math.Max(1, (int)Math.Round(status.RetryDelay?.TotalSeconds ?? 1)));
                LiveSystemErrorText = status.Error ?? string.Empty;
                break;
            case RazerOledLiveState.Faulted:
                _liveSystemEnabled = false;
                LiveSystemStatusText = AppStrings.Text("OledLiveFailed");
                LiveSystemErrorText = status.Error ?? string.Empty;
                OnPropertyChanged(nameof(LiveSystemInfoEnabled));
                break;
            case RazerOledLiveState.Stopped:
                LiveSystemStatusText = AppStrings.Text("OledLiveStopped");
                LiveSystemErrorText = string.Empty;
                break;
        }
    }

    private void ApplyAudioStatus(RazerOledLiveStatus status)
    {
        switch (status.State)
        {
            case RazerOledLiveState.Running:
                LiveAudioStatusText = AppStrings.Text("OledLiveRunning");
                LiveAudioErrorText = string.Empty;
                break;
            case RazerOledLiveState.Retrying:
                LiveAudioStatusText = AppStrings.FormatText(
                    "OledLiveRetry",
                    Math.Max(1, (int)Math.Round(status.RetryDelay?.TotalSeconds ?? 1)));
                LiveAudioErrorText = status.Error ?? string.Empty;
                break;
            case RazerOledLiveState.Faulted:
                _liveAudioEnabled = false;
                LiveAudioStatusText = AppStrings.Text("OledLiveFailed");
                LiveAudioErrorText = status.Error ?? string.Empty;
                OnPropertyChanged(nameof(LiveAudioEnabled));
                break;
            case RazerOledLiveState.Stopped:
                LiveAudioStatusText = AppStrings.Text("OledLiveStopped");
                LiveAudioErrorText = string.Empty;
                break;
        }
    }

    private void ClearSelectedFile()
    {
        _selectedRaw = null;
        _selectedFrames = 0;
        SelectedFileName = string.Empty;
        SelectedImageDetail = string.Empty;
        OnPropertyChanged(nameof(CanUpload));
    }

    private void OnUi(Action action)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            action();
            return;
        }
        _dispatcher.TryEnqueue(() => action());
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
