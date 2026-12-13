using Microsoft.UI.Xaml;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerGamepadViewModel
{
    private bool _hasAudioHaptics;
    private bool _audioHapticsEnabled = true;
    private double _audioHapticsIntensity = 100;

    public Visibility AudioHapticsVisibility =>
        _hasAudioHaptics ? Visibility.Visible : Visibility.Collapsed;

    public bool AudioHapticsEnabled
    {
        get => _audioHapticsEnabled;
        set => SetField(ref _audioHapticsEnabled, value);
    }

    public double AudioHapticsIntensity
    {
        get => _audioHapticsIntensity;
        set
        {
            if (!SetField(ref _audioHapticsIntensity, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(AudioHapticsIntensityText));
        }
    }

    public string AudioHapticsIntensityText => $"{Math.Round(AudioHapticsIntensity)}";

    private async Task LoadAudioHapticsAsync(CancellationToken cancellationToken)
    {
        // Only the Wolverine V3 Pro bundle declares the Interhaptics block.
        if (_connection.ProductId != 0x0A4C) return;

        try
        {
            var state = await _service.ReadHapticsAsync(cancellationToken);
            _hasAudioHaptics = state.Enabled is not null;
            if (state.Enabled is { } enabled) AudioHapticsEnabled = enabled;
            if (state.Intensity is { } intensity) AudioHapticsIntensity = intensity;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _hasAudioHaptics = false;
        }

        OnPropertyChanged(nameof(AudioHapticsVisibility));
        OnPropertyChanged(nameof(AudioHapticsIntensityText));
    }

    public async Task ApplyAudioHapticsAsync(CancellationToken cancellationToken = default)
    {
        if (!BeginOperation()) return;
        try
        {
            await _service.SetHapticsAsync(
                AudioHapticsEnabled,
                (byte)Math.Round(AudioHapticsIntensity),
                cancellationToken);
            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
