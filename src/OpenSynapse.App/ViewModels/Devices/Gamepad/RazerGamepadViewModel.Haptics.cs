using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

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
        if (!RazerGamepadService.SupportsAudioHaptics(_connection.ProductId)) return;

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

    [ProfileSetting("gamepad.haptics", DeviceCategory.Gamepad)]
    public async Task ApplyAudioHapticsAsync(CancellationToken cancellationToken = default)
    {
        if (!BeginOperation()) return;
        if (!RazerGamepadService.SupportsAudioHaptics(_connection.ProductId))
        {
            IsBusy = false;
            return;
        }

        RazerGamepadHapticsState? previous = null;
        var intensity = (byte)Math.Round(AudioHapticsIntensity);
        try
        {
            previous = await _service.ReadHapticsAsync(cancellationToken);
            await _service.SetHapticsAsync(
                AudioHapticsEnabled,
                intensity,
                cancellationToken);
            if (!await SaveProfileAsync(profile =>
                {
                    profile.AudioHapticsEnabled = AudioHapticsEnabled;
                    profile.AudioHapticsIntensityPercent = intensity;
                }, cancellationToken))
            {
                if (previous.Enabled is { } previousEnabled &&
                    previous.Intensity is { } previousIntensity)
                {
                    AudioHapticsEnabled = previousEnabled;
                    AudioHapticsIntensity = previousIntensity;
                    try
                    {
                        await _service.SetHapticsAsync(
                            previousEnabled,
                            previousIntensity,
                            CancellationToken.None);
                    }
                    catch (Exception exception) when (IsExpectedException(exception))
                    {
                        // The save failure is what the caller must see; rollback is best effort.
                    }
                }

                ErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
                OperationStatusText = string.Empty;
                return;
            }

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
