namespace OpenSynapse.App.ViewModels;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Runtime;
using System.Runtime.InteropServices;

public sealed partial class RazerHidMappingViewModel
{
    private bool _visualCounted;
    private int _visualLoadVersion;
    private ImageSource? _keyboardBackgroundImage;
    private ImageSource? _keyboardScrollImage;
    private ImageSource? _keyboardDpadImage;

    internal ushort ProductId => _productId;

    public Visibility TklInputCountHintVisibility =>
        _productId == 0x02A7 ? Visibility.Visible : Visibility.Collapsed;

    public ImageSource? KeyboardBackgroundImage
    {
        get => _keyboardBackgroundImage;
        private set
        {
            if (ReferenceEquals(_keyboardBackgroundImage, value)) return;
            _keyboardBackgroundImage = value;
            OnPropertyChanged();
        }
    }

    public ImageSource? KeyboardScrollImage
    {
        get => _keyboardScrollImage;
        private set
        {
            if (ReferenceEquals(_keyboardScrollImage, value)) return;
            _keyboardScrollImage = value;
            OnPropertyChanged();
        }
    }

    public ImageSource? KeyboardDpadImage
    {
        get => _keyboardDpadImage;
        private set
        {
            if (ReferenceEquals(_keyboardDpadImage, value)) return;
            _keyboardDpadImage = value;
            OnPropertyChanged();
        }
    }

    public Visibility KeypadWidgetsVisibility =>
        _keyboardScrollImage is not null && _keyboardDpadImage is not null
            ? Visibility.Visible
            : Visibility.Collapsed;

    public bool ShowKeypadLabels => _productId == 0x02EB;

    internal void StartVisualLoad()
    {
        if (_visualLoadStarted || _productId == 0)
        {
            return;
        }

        _visualLoadStarted = true;
        _ = LoadVisualAsync(++_visualLoadVersion);
    }

    internal void ReleaseVisual()
    {
        ++_visualLoadVersion;
        if (_visualCounted)
        {
            _visualCounted = false;
            MemoryTrace.MappingVisualReleased();
        }

        _layout = null;
        _keyboardLayout = null;
        LayoutImage = null;
        KeyboardBackgroundImage = null;
        KeyboardScrollImage = null;
        KeyboardDpadImage = null;
        PopulateFallbackRows();
        OnPropertyChanged(nameof(KeypadWidgetsVisibility));
        _visualLoadStarted = false;
        OnPropertyChanged(nameof(Layout));
        OnPropertyChanged(nameof(StageVisibility));
        OnPropertyChanged(nameof(TableVisibility));
        OnPropertyChanged(nameof(KeyboardLayout));
        OnPropertyChanged(nameof(KeyboardStageVisibility));
        OnPropertyChanged(nameof(KeyboardWidth));
        OnPropertyChanged(nameof(KeyboardHeight));
    }

    private async Task LoadVisualAsync(int version)
    {
        var loaded = false;
        try
        {
            var editionId = await ReadEditionIdAsync().ConfigureAwait(true);
            if (version != _visualLoadVersion) return;
            var visual = await _assetService
                .GetAsync(_productId, _deviceKind, editionId)
                .ConfigureAwait(true);
            if (version != _visualLoadVersion) return;
            if (visual.Mouse is { } mouse)
            {
                var image = await RazerMappingImageLoader.LoadAsync(mouse.ImageUri).ConfigureAwait(true);
                if (version != _visualLoadVersion) return;
                if (image is null)
                {
                    _log?.Invoke($"mapping image decode failed: {mouse.ImageUri}");
                }
                else
                {
                    _layout = mouse;
                    LayoutImage = image;
                    OnPropertyChanged(nameof(Layout));
                    OnPropertyChanged(nameof(StageVisibility));
                    OnPropertyChanged(nameof(TableVisibility));
                    RazerHidMappingRowViewModel.ApplyButtonNames(Rows, mouse.ButtonNames, _productId);
                    PopulateStageRows();
                    MarkVisualLoaded();
                    loaded = true;
                }
            }

            if (visual.Keyboard is { } keyboard)
            {
                ImageSource? backgroundImage = null;
                ImageSource? scrollImage = null;
                ImageSource? dpadImage = null;
                if (keyboard.BackgroundImageData is { Length: > 0 } embedded)
                {
                    backgroundImage = await RazerMappingImageLoader
                        .LoadEmbeddedAsync(embedded, (int)Math.Ceiling(keyboard.Visual.Width))
                        .ConfigureAwait(true);
                }
                else if (keyboard.BackgroundImage is { } background)
                {
                    backgroundImage = await RazerMappingImageLoader
                        .LoadAsync(background, (int)Math.Ceiling(keyboard.Visual.Width))
                        .ConfigureAwait(true);
                }
                if (version != _visualLoadVersion) return;
                if (keyboard.ScrollImageData is { Length: > 0 } scroll)
                {
                    scrollImage = await RazerMappingImageLoader
                        .LoadEmbeddedAsync(scroll, 26)
                        .ConfigureAwait(true);
                }
                if (version != _visualLoadVersion) return;
                if (keyboard.DpadImageData is { Length: > 0 } dpad)
                {
                    dpadImage = await RazerMappingImageLoader
                        .LoadEmbeddedAsync(dpad, 50)
                        .ConfigureAwait(true);
                }
                if (version != _visualLoadVersion) return;
                KeyboardBackgroundImage = backgroundImage;
                KeyboardScrollImage = scrollImage;
                KeyboardDpadImage = dpadImage;
                OnPropertyChanged(nameof(KeypadWidgetsVisibility));

                _keyboardLayout = keyboard;
                OnPropertyChanged(nameof(KeyboardLayout));
                OnPropertyChanged(nameof(KeyboardStageVisibility));
                OnPropertyChanged(nameof(KeyboardWidth));
                OnPropertyChanged(nameof(KeyboardHeight));
                PopulateStageRows();
                MarkVisualLoaded();
                loaded = (backgroundImage is not null ||
                          keyboard.BackgroundImageData is not { Length: > 0 } && keyboard.BackgroundImage is null) &&
                         (scrollImage is not null || keyboard.ScrollImageData is not { Length: > 0 }) &&
                         (dpadImage is not null || keyboard.DpadImageData is not { Length: > 0 });
            }

            if (!string.IsNullOrWhiteSpace(visual.Error))
            {
                _log?.Invoke($"mapping visual unavailable: {visual.Error}");
            }
        }
        catch (Exception exception) when (IsExpected(exception) || exception is ArgumentException or COMException)
        {
            loaded = false;
            _log?.Invoke($"mapping visual failed: {exception.Message}");
        }
        finally
        {
            if (version == _visualLoadVersion)
            {
                _visualLoadStarted = loaded;
            }
        }
    }

    /// <summary>The device is the only source of its edition; unsupported firmware means standard.</summary>
    private async Task<int> ReadEditionIdAsync()
    {
        try
        {
            var edition = await _transport.ReadEditionAsync().ConfigureAwait(true);
            if (edition is not null)
            {
                _log?.Invoke($"mapping edition pid=0x{_productId:X4} edition={edition}");
            }

            return edition ?? 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private void MarkVisualLoaded()
    {
        if (_visualCounted)
        {
            return;
        }

        _visualCounted = true;
        MemoryTrace.MappingVisualLoaded();
    }
}
