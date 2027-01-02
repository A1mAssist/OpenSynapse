using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>
    /// Some Kraken models expose their 37-byte lighting on a second collection. Those
    /// devices get one card that carries both the audio settings and that lighting.
    /// </summary>
    public RazerHidKrakenViewModel? Lighting { get; }

    public DownloadProgressState ThxProgress { get; } = new();

    public RazerMixer053EViewModel? Mixer053E { get; }
    public RazerRipsawViewModel? Ripsaw { get; }
    public RazerControlPodAccessoryViewModel? KrakenOled { get; }
    public Visibility RipsawVisibility => Ripsaw is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility Mixer053EVisibility => Mixer053E is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility KrakenOledVisibility => KrakenOled is null ? Visibility.Collapsed : Visibility.Visible;

    public Visibility GenericStatusVisibility =>
        _hasFirmware || _hasBattery || _hasCharging ? Visibility.Visible : Visibility.Collapsed;

    // Lighting is only attached when a matching lighting connection exists, so the card
    // follows the connection instead of a hard-coded model list.
    public Microsoft.UI.Xaml.Visibility LightingVisibility =>
        Lighting is not null ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    /// <summary>
    /// THX is an APO plus service on this headset, so the card only appears for the
    /// model whose installer we have pinned. Missing pieces get an install entry.
    /// </summary>
    public Visibility ThxVisibility => ThxHeadsetAdmission.IsSupported(_connection.ProductId)
        ? Visibility.Visible
        : Visibility.Collapsed;

    /// <summary>
    /// A stopped service or failed native initialization can require model-component repair.
    /// </summary>
    private bool NeedsThxInstall =>
        _thxStatus.Availability is not (ThxHeadsetAvailability.Available or
            ThxHeadsetAvailability.InstalledButInactive) ||
        (_thxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive &&
            _thxStatus.ErrorCode is "ThxServiceStopped" or "ThxNativeFailure");

    public Visibility ThxInstallerVisibility =>
        NeedsThxInstall && !_thxStatus.RebootRequired
            ? ThxVisibility
            : Visibility.Collapsed;

    public bool CanInstallThx =>
        !IsBusy && ThxVisibility == Visibility.Visible &&
        NeedsThxInstall &&
        !_thxStatus.RebootRequired;

    public string ThxStatusText => !string.IsNullOrEmpty(_thxErrorText)
        ? _thxErrorText
        : _thxStatus.ErrorCode switch
        {
            "ThxServiceMissing" => AppStrings.Text("RazerHeadsetThxServiceMissing"),
            "ThxServiceBroken" => AppStrings.Text("RazerHeadsetThxServiceBroken"),
            "ThxServiceStopped" => AppStrings.Text("RazerHeadsetThxServiceMissing"),
            "ThxNativeMissing" => AppStrings.Text("RazerHeadsetThxNativeMissing"),
            "ThxNativeFailure" => AppStrings.Text("RazerHeadsetThxInitializationFailed"),
            "ThxDownloadFailed" or "ThxDownloadVerificationFailed" =>
                AppStrings.Text("RazerHeadsetThxDownloadFailed"),
            "ThxRebootRequired" => AppStrings.Text("RazerHeadsetThxRebootRequired"),
            "ThxInstallerUnavailable" => AppStrings.Text("RazerHeadsetThxManifestUnavailable"),
            "ThxInstallerCancelled" => AppStrings.Text("RazerHeadsetThxInstallCancelled"),
            "ThxInstallerBusy" => AppStrings.Text("RazerHeadsetThxInstallBusy"),
            "ThxInstallerTimeout" => AppStrings.Text("RazerHeadsetThxInstallTimeout"),
            _ when _thxStatus.ErrorCode?.StartsWith("ThxInstallerExit", StringComparison.Ordinal) == true =>
                AppStrings.FormatText(
                    "RazerHeadsetThxInstallerExited",
                    _thxStatus.ErrorCode["ThxInstallerExit".Length..]),
            _ when _thxStatus.ErrorCode?.StartsWith("ThxInstaller", StringComparison.Ordinal) == true =>
                AppStrings.Text("RazerHeadsetThxDownloadFailed"),
            _ when _thxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive =>
                AppStrings.Text("RazerHeadsetThxRejectedInstalled"),
            _ when _thxStatus.Availability == ThxHeadsetAvailability.Available =>
                AppStrings.Text(_thxState is null ? "RazerHeadsetThxChecking" : "RazerHeadsetThxReady"),
            _ => string.Empty,
        };

    public Visibility ThxControlsVisibility =>
        _thxStatus.Availability == ThxHeadsetAvailability.Available
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>Synapse 3 baseline applies only to the two affected Kraken models.</summary>
    public Visibility ThxS3BaselineVisibility =>
        SupportsS3Baseline(_connection.ProductId) ? Visibility.Visible : Visibility.Collapsed;

    public bool CanApplyThx => !IsBusy && _thxState is { CanEdit: true } &&
        _thxStatus.Availability == ThxHeadsetAvailability.Available;

    public bool CanApplyThxEqualizer => CanApplyThx && _thxState?.SelectedPresetId is not null;

    public bool ThxSpatialEnabled
    {
        get => _thxSpatialEnabled;
        set => SetField(ref _thxSpatialEnabled, value);
    }

    public bool ThxEqualizerEnabled
    {
        get => _thxEqualizerEnabled;
        set => SetField(ref _thxEqualizerEnabled, value);
    }

    public IReadOnlyList<string> ThxPresetOptions => _thxPresetOptions;

    public int SelectedThxPresetIndex
    {
        get => _thxSelectedPresetIndex;
        set
        {
            if (value < 0) return; // Replacing ItemsSource temporarily clears the selection.
            SetField(ref _thxSelectedPresetIndex,
                Math.Clamp(value, 0, Math.Max(0, (_thxState?.Presets.Count ?? 0) - 1)));
        }
    }

    public ObservableCollection<RazerHeadsetThxBandViewModel> ThxBands { get; } = new();

    public Visibility ThxBandsVisibility =>
        _thxState is { EqualizerBands.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> LightingEffectOptions =>
        LightingEffectChoices.Select(choice => AppStrings.Text(choice.Key)).ToArray();

    private void ClearNariSavedStatus()
    {
        if (IsNariUltimate && !IsBusy) OperationStatusText = string.Empty;
    }

    public int SelectedLightingEffectIndex
    {
        get => _selectedEffectIndex;
        set
        {
            if (value < 0) return; // A ComboBox can clear selection while replacing its items.
            if (!SetField(ref _selectedEffectIndex, Math.Clamp(value, 0, LightingEffects.Length - 1))) return;
            ClearNariSavedStatus();
            OnPropertyChanged(nameof(PrimaryColorVisibility));
            OnPropertyChanged(nameof(SecondaryColorVisibility));
            OnPropertyChanged(nameof(WaveDirectionVisibility));
            OnPropertyChanged(nameof(WaveDirectionOptions));
            SelectedWaveDirectionIndex = Math.Clamp(_waveDirectionIndex, 0, DirectionOptionCount - 1);
            OnPropertyChanged(nameof(SelectedWaveDirectionIndex));
        }
    }

    public double Brightness
    {
        get => _brightness;
        set
        {
            if (!SetField(ref _brightness, Math.Clamp(value, 0, 100))) return;
            ClearNariSavedStatus();
            OnPropertyChanged(nameof(BrightnessText));
        }
    }

    public string BrightnessText => $"{Math.Round(Brightness)}%";

    public Color PrimaryColor
    {
        get => _primaryColor;
        set { if (SetField(ref _primaryColor, value)) ClearNariSavedStatus(); }
    }

    public Color SecondaryColor
    {
        get => _secondaryColor;
        set { if (SetField(ref _secondaryColor, value)) ClearNariSavedStatus(); }
    }

    public Visibility PrimaryColorVisibility =>
        !IsNariUltimate || LightingEffects[_selectedEffectIndex] is RazerChromaEffect.Static or RazerChromaEffect.Breathing
            ? Visibility.Visible : Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility SecondaryColorVisibility =>
        LightingEffects[_selectedEffectIndex] == RazerChromaEffect.Breathing
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public string Name => DeviceDisplayNames.ProductName(
        RazerProductEditions.DisplayName(_connection.ProductId, EditionId, _connection.Name),
        RazerHeadsetAudioService.GetCategory(_connection.ProductId));
    public string CategoryText => AppStrings.Text(
        RazerHeadsetAudioService.GetCategory(_connection.ProductId) switch
        {
            OpenSynapse.Core.Devices.DeviceCategory.Speaker => "RazerSpeakerCategory",
            OpenSynapse.Core.Devices.DeviceCategory.Microphone => "RazerMicrophoneCategory",
            OpenSynapse.Core.Devices.DeviceCategory.Accessory => "Text_71E692AA",
            _ => "BlackSharkHeadsetCategory",
        });
    public string Identity => $"VID_1532 / PID_{_connection.ProductId:X4}";
    public string DevicePath => _connection.DevicePath;
    internal ushort ProductId => _connection.ProductId;
    public string StatusText => _probeState switch
    {
        RazerHeadsetProbeState.Probing => AppStrings.Text("BlackSharkCapabilityReading"),
        RazerHeadsetProbeState.Partial => AppStrings.Text("BlackSharkStatusPartial"),
        RazerHeadsetProbeState.Failed => AppStrings.Text("BlackSharkCapabilityReadFailed"),
        RazerHeadsetProbeState.NotAvailable => AppStrings.Text("BlackSharkComponentRequired"),
        RazerHeadsetProbeState.ControlInterfaceMissing =>
            AppStrings.Text("RazerHeadsetControlInterfaceMissing"),
        _ => AppStrings.Text("BlackSharkStatusConnected"),
    };

    public string FirmwareText { get => _firmwareText; private set => SetField(ref _firmwareText, value); }
    public string BatteryText { get => _batteryText; private set => SetField(ref _batteryText, value); }
    public int? BatteryPercent { get; private set; }
    public string ChargingText { get => _chargingText; private set => SetField(ref _chargingText, value); }
    public IReadOnlyList<string> EqPresetOptions =>
        ActivePresets.Select(preset => RazerHeadsetEqCatalog.UsesPositionSlots(_connection.ProductId)
            ? $"{preset.Value + 1} · {AppStrings.Text(preset.Key)}" : AppStrings.Text(preset.Key)).ToArray();

    public int SelectedEqPresetIndex
    {
        get => _selectedEqPresetIndex;
        set
        {
            if (value < 0) return;
            SetField(ref _selectedEqPresetIndex, Math.Clamp(value, 0, ActivePresets.Length - 1));
        }
    }

    public ObservableCollection<RazerHeadsetEqBandViewModel> EqBands { get; } = new();

    public Visibility EqBandsVisibility => _hasEqBands && !IsSeirenV3Pro
        ? Visibility.Visible
        : Visibility.Collapsed;

    public Visibility EqPresetVisibility => _hasEqPreset &&
        !(IsMixer053E || IsKrakenBase || IsAvnera65 || IsSeirenV3Pro)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public double Bass
    {
        get => _bass;
        set
        {
            if (!SetField(ref _bass, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(BassText));
        }
    }

    public string BassText => $"{Math.Round(Bass)}";

    public Visibility BassVisibility => _hasBass ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MicCardVisibility =>
        _hasMicMuted || _hasMicVolume || MicDspVisibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
    public Visibility MicMuteVisibility => _hasMicMuted ? Visibility.Visible : Visibility.Collapsed;

    public bool MicMuted
    {
        get => _micMuted;
        set => SetField(ref _micMuted, value);
    }

    public double MicVolume
    {
        get => _micVolume;
        set
        {
            if (!SetField(ref _micVolume, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(MicVolumeText));
        }
    }

    public string MicVolumeText => $"{Math.Round(MicVolume)}";
    private bool UsesSystemMicrophone => IsMxic && RazerMxicHeadsetService.UsesSystemMicrophone(_connection.ProductId);
    private bool CanWriteMicrophoneVolume => IsSimpleServiceAudio || UsesSystemMicrophone || IsFeature91 ||
        (IsProtocol25 && RazerProtocol25FeatureProtocol.SupportsHidMicVolume(_connection.ProductId)) ||
        _connection.Transport == RazerHeadsetAudioTransport.CamyT1;
    public Visibility MicVolumeVisibility =>
        CanWriteMicrophoneVolume && _hasMicVolume
            ? Visibility.Visible
            : Visibility.Collapsed;

    public IReadOnlyList<string> AudioSourceOptions =>
    [
        AppStrings.Text("RazerHeadsetSourceNone"),
        AppStrings.Text("RazerHeadsetSourceSpdif"),
        AppStrings.Text("RazerHeadsetSourceAux"),
        AppStrings.Text("RazerHeadsetSourceBluetooth"),
        AppStrings.Text("RazerHeadsetSourceUsb"),
    ];

    public Visibility AudioSourceVisibility =>
        (IsFeature91 || IsProtocol25) && _hasAudioSource ? Visibility.Visible : Visibility.Collapsed;

    public int SelectedSourceIndex
    {
        get => _selectedSourceIndex;
        set
        {
            if (value < 0) return;
            SetField(ref _selectedSourceIndex, Math.Clamp(value, 0, Sources.Length - 1));
        }
    }

    public bool NoiseSuppression
    {
        get => _noiseSuppression;
        set => SetField(ref _noiseSuppression, value);
    }

    public Visibility NoiseSuppressionVisibility =>
        (IsFeature91 || IsProtocol25) && _hasNoiseSuppression ? Visibility.Visible : Visibility.Collapsed;
}
