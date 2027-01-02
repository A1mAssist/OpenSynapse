using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public enum RazerHeadsetProbeState
{
    NotProbed,
    Probing,
    Ready,
    Partial,
    Failed,
    NotAvailable,
    ControlInterfaceMissing,
}

public sealed partial class RazerHeadsetAudioViewModel
{
    private enum HeadsetCapability
    {
        Firmware,
        Serial,
        Edition,
        Link,
        Battery,
        Charging,
        EqPreset,
        EqBands,
        Bass,
        MicMuted,
        MicVolume,
        AudioSource,
        NoiseSuppression,
        Anc,
        Lighting,
        Haptics,
        ParametricEq,
        MicCompressor,
        MicMonitoring,
        Dnd,
        AutoPause,
        GestureControl,
        TapSpeed,
        Dolby,
        NightMode,
        VoicePrompts,
        MicDeEsser,
        MicLimiter,
        MicHpf,
        MicLimiterEnabled,
        MicReverb,
        Dock,
        MicEqBands,
        AutoSleep,
        ExternalPower,
        SpatialMode,
        AudioOutputSource,
    }

    private static readonly HeadsetCapability[] Feature91Capabilities =
    [
        HeadsetCapability.Firmware,
        HeadsetCapability.Battery,
        HeadsetCapability.Charging,
        HeadsetCapability.EqPreset,
        HeadsetCapability.EqBands,
        HeadsetCapability.Bass,
        HeadsetCapability.MicMuted,
        HeadsetCapability.MicVolume,
        HeadsetCapability.AudioSource,
        HeadsetCapability.NoiseSuppression,
        HeadsetCapability.Anc,
        HeadsetCapability.Lighting,
        HeadsetCapability.Haptics,
        HeadsetCapability.ParametricEq,
        HeadsetCapability.MicCompressor,
        HeadsetCapability.MicMonitoring,
        HeadsetCapability.Dnd,
        HeadsetCapability.AutoPause,
        HeadsetCapability.GestureControl,
        HeadsetCapability.Dolby,
        HeadsetCapability.NightMode,
        HeadsetCapability.VoicePrompts,
        HeadsetCapability.MicDeEsser,
        HeadsetCapability.MicLimiter,
        HeadsetCapability.MicReverb,
    ];

    private static readonly HeadsetCapability[] AvneraCapabilities =
    [
        HeadsetCapability.Firmware,
        HeadsetCapability.Serial,
        HeadsetCapability.Edition,
        HeadsetCapability.Link,
        HeadsetCapability.Battery,
        HeadsetCapability.Charging,
        HeadsetCapability.MicMonitoring,
        HeadsetCapability.AutoPause,
        HeadsetCapability.Haptics,
        HeadsetCapability.Lighting,
        HeadsetCapability.Dock,
    ];

    private static readonly HeadsetCapability[] KrakenBaseCapabilities =
    [
        HeadsetCapability.Firmware,
        HeadsetCapability.Serial,
    ];

    private HeadsetCapability[] KrakenBaseProductCapabilities =>
        IsKrakenHaptics
            ? [.. KrakenBaseCapabilities, HeadsetCapability.Haptics]
            : KrakenBaseCapabilities;

    private static readonly HeadsetCapability[] NxpCapabilities =
    [
        HeadsetCapability.Firmware, HeadsetCapability.Serial, HeadsetCapability.Edition,
        HeadsetCapability.Link, HeadsetCapability.Battery, HeadsetCapability.Charging,
        HeadsetCapability.MicMonitoring, HeadsetCapability.AutoPause, HeadsetCapability.Haptics,
        HeadsetCapability.Dock,
    ];

    // Seiren V2 Pro/X expose mic gain, mute, HPF and limiter over the eight-byte
    // CamyT1 report; the 91-byte headset surface is not present on these PIDs.
    private static readonly HeadsetCapability[] CamyT1Capabilities =
    [
        HeadsetCapability.MicMuted,
        HeadsetCapability.MicVolume,
        HeadsetCapability.MicHpf,
        HeadsetCapability.MicLimiterEnabled,
    ];

    private static readonly HeadsetCapability[] MxicCapabilities =
    [
        HeadsetCapability.Firmware,
        HeadsetCapability.Battery,
        HeadsetCapability.Charging,
        HeadsetCapability.EqPreset,
        HeadsetCapability.EqBands,
        HeadsetCapability.MicMuted,
    ];

    private static readonly HeadsetCapability[] ValkyrieCapabilities =
    [
        HeadsetCapability.Battery,
        HeadsetCapability.Charging,
        HeadsetCapability.EqPreset,
        HeadsetCapability.EqBands,
        HeadsetCapability.MicMuted,
        HeadsetCapability.MicEqBands,
    ];

    private static readonly HeadsetCapability[] ValkyrieT3Capabilities =
    [
        HeadsetCapability.EqPreset,
        HeadsetCapability.EqBands,
        HeadsetCapability.MicMuted,
        HeadsetCapability.MicMonitoring,
    ];

    private HeadsetCapability[] ValkyrieT3ProductCapabilities =>
        _connection.ProductId == 0x05B3
            ? [HeadsetCapability.Battery, .. ValkyrieT3Capabilities]
            : ValkyrieT3Capabilities;

    private HeadsetCapability[] Protocol40ProductCapabilities =>
        _connection.ProductId switch
        {
            0x05B9 =>
            [
                HeadsetCapability.Battery,
                HeadsetCapability.Charging,
                HeadsetCapability.EqPreset,
                HeadsetCapability.EqBands,
                HeadsetCapability.MicMuted,
                HeadsetCapability.MicMonitoring,
                HeadsetCapability.Dnd,
            ],
            0x0A61 =>
            [
                HeadsetCapability.Battery,
                HeadsetCapability.Charging,
                HeadsetCapability.EqPreset,
                HeadsetCapability.EqBands,
                HeadsetCapability.Dnd,
                HeadsetCapability.GestureControl,
                HeadsetCapability.TapSpeed,
            ],
            0x0A64 or 0x0A68 or 0x0A6C or 0x0A81 =>
            [
                HeadsetCapability.Battery,
                HeadsetCapability.Charging,
                HeadsetCapability.EqPreset,
                HeadsetCapability.EqBands,
                HeadsetCapability.Dnd,
            ],
            _ =>
            [
                HeadsetCapability.Battery,
                HeadsetCapability.Charging,
            ],
        };

    private HeadsetCapability[] GipProductCapabilities
    {
        get
        {
            var productId = _connection.ProductId;
            var commands = RazerGipHeadsetProtocol.Commands(productId);
            var capabilities = new List<HeadsetCapability>
            {
                HeadsetCapability.Firmware,
                HeadsetCapability.Battery,
            };
            if (commands.Charging != 0) capabilities.Add(HeadsetCapability.Charging);
            if (commands.Link != 0) capabilities.Add(HeadsetCapability.Link);
            if (RazerGipHeadsetProtocol.SupportsEqPreset(productId))
            {
                capabilities.Add(HeadsetCapability.EqPreset);
            }
            if (RazerGipHeadsetProtocol.SupportsEqBands(productId))
            {
                capabilities.Add(HeadsetCapability.EqBands);
            }
            if (RazerGipHeadsetProtocol.SupportsSidetone(productId))
            {
                capabilities.Add(HeadsetCapability.MicMonitoring);
            }
            if (RazerGipHeadsetProtocol.SupportsMicEq(productId)) capabilities.Add(HeadsetCapability.MicEqBands);
            if (RazerGipHeadsetProtocol.SupportsAnc(productId))
            {
                capabilities.Add(HeadsetCapability.Anc);
            }
            if (RazerGipHeadsetProtocol.SupportsDnd(productId))
            {
                capabilities.Add(HeadsetCapability.Dnd);
            }
            return capabilities.ToArray();
        }
    }

    // Each GIP bundle carries its own preset ids; the MXIC 0/7/8/9/255 list does not apply.
    private (byte Value, string Key)[] GipPresets => _connection.ProductId switch
    {
        0x0A25 or 0x0A27 =>
        [
            (0x00, "RazerHeadsetPresetDefault"),
            (0x05, "RazerHeadsetPresetBass"),
            (0x06, "RazerHeadsetPresetFps"),
            (0x10, "RazerHeadsetPresetCustom"),
        ],
        0x0A30 or 0x0A32 =>
        [
            (0x00, "RazerHeadsetPresetDefault"),
            (0x01, "RazerHeadsetPresetAmplified"),
            (0x03, "RazerHeadsetPresetBass"),
            (0x06, "RazerHeadsetPresetFps"),
            (0xFF, "RazerHeadsetPresetCustom"),
        ],
        0x0A41 =>
        [
            (0x07, "RazerHeadsetPresetGame"),
            (0x08, "RazerHeadsetPresetMusic"),
            (0x09, "RazerHeadsetPresetMovie"),
            (0xFF, "RazerHeadsetPresetCustom"),
        ],
        0x0A53 =>
        [
            (0x00, "RazerHeadsetPresetDefault"),
            (0x01, "RazerHeadsetPresetGame"),
            (0x02, "RazerHeadsetPresetMusic"),
            (0x03, "RazerHeadsetPresetMovie"),
        ],
        0x0A69 =>
        [
            (0x01, "RazerHeadsetPresetGame"),
            (0x02, "RazerHeadsetPresetMusic"),
            (0x03, "RazerHeadsetPresetMovie"),
            (0x1F, "RazerHeadsetPresetCustom"),
        ],
        _ => MxicPresets,
    };

    private HeadsetCapability[] Protocol25Capabilities
    {
        get
        {
            var capabilities = new List<HeadsetCapability>
            {
                HeadsetCapability.Firmware,
                HeadsetCapability.Serial,
                HeadsetCapability.Edition,
            };
            if (RazerProtocol25FeatureProtocol.SupportsHidEqualizer(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.EqPreset);
                capabilities.Add(HeadsetCapability.EqBands);
            }
            if (RazerProtocol25FeatureProtocol.SupportsHidBass(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.Bass);
            }
            if (RazerProtocol25FeatureProtocol.SupportsHidMicrophone(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.MicMuted);
            }
            if (RazerProtocol25FeatureProtocol.SupportsHidMicVolume(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.MicVolume);
            }
            if (RazerProtocol25FeatureProtocol.SupportsHidAudioInput(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.NoiseSuppression);
            }
            if (IsCarol)
            {
                capabilities.Add(HeadsetCapability.Link);
                capabilities.Add(HeadsetCapability.AutoSleep);
                if (_connection.ProductId == 0x05A2) capabilities.Add(HeadsetCapability.ExternalPower);
                if (RazerCarolAudioProtocol.HasBattery(_connection.ProductId))
                {
                    capabilities.Add(HeadsetCapability.Battery);
                    capabilities.Add(HeadsetCapability.Charging);
                }
            }

            if (_connection.ProductId == 0x0548)
            {
                capabilities.Add(HeadsetCapability.SpatialMode);
                capabilities.Add(HeadsetCapability.AudioOutputSource);
            }
            if (IsSeirenV3Pro) capabilities.Add(HeadsetCapability.ParametricEq);

            return capabilities.ToArray();
        }
    }

    private RazerHeadsetProbeState _probeState;
    private bool _hasEqPreset;

    public RazerHeadsetProbeState ProbeState => _probeState;
    public bool HasCapabilityProbe => _probeState is RazerHeadsetProbeState.Ready or RazerHeadsetProbeState.Partial;
    public int ProtocolTotalCount => IsSeirenMini ? 3 : IsRipsaw ? 8 : SupportedCapabilities.Length;
    public int ProtocolAvailableCount => IsSeirenMini ? _seirenMiniState is not null ? 3 : _hasMicMuted ? 1 : 0 : IsRipsaw
        ? Ripsaw?.HasState == true ? 8 : 0
        : SupportedCapabilities.Count(IsCapabilityAvailable);

    public string CapabilityText => _probeState switch
    {
        RazerHeadsetProbeState.Probing => AppStrings.Text("BlackSharkCapabilityReading"),
        RazerHeadsetProbeState.Failed => AppStrings.Text("BlackSharkCapabilityReadFailed"),
        RazerHeadsetProbeState.NotAvailable => AppStrings.Text("BlackSharkComponentRequired"),
        RazerHeadsetProbeState.ControlInterfaceMissing =>
            AppStrings.Text("RazerHeadsetControlInterfaceMissing"),
        RazerHeadsetProbeState.Partial => AppStrings.FormatText(
            "ProtocolAvailableCountPartial", ProtocolAvailableCount, ProtocolTotalCount),
        _ => AppStrings.FormatText("ProtocolAvailableCount", ProtocolAvailableCount, ProtocolTotalCount),
    };

    private HeadsetCapability[] SupportedCapabilities =>
        IsProtocol40 ? Protocol40ProductCapabilities : _connection.Transport switch
        {
            RazerHeadsetAudioTransport.AvneraFeature65 => AvneraCapabilities,
            RazerHeadsetAudioTransport.NxpSerial => NxpCapabilities,
            RazerHeadsetAudioTransport.KrakenBase37 => KrakenBaseProductCapabilities,
            RazerHeadsetAudioTransport.CamyT1 => CamyT1Capabilities,
            RazerHeadsetAudioTransport.Protocol25Feature65 => Protocol25Capabilities,
            RazerHeadsetAudioTransport.Mxic64 => MxicProductCapabilities,
            RazerHeadsetAudioTransport.Valkyrie64 => ValkyrieProductCapabilities,
            RazerHeadsetAudioTransport.Billie64 => BillieProductCapabilities,
            RazerHeadsetAudioTransport.ValkyrieT3Feature64 => ValkyrieT3ProductCapabilities,
            RazerHeadsetAudioTransport.Feature91 => Feature91ProductCapabilities,
            RazerHeadsetAudioTransport.Gip60 => GipProductCapabilities,
            _ => [],
        };

    // AudioMxicDevice proves sidetone for its six identities; none of them expose ANC.
    private HeadsetCapability[] MxicProductCapabilities
    {
        get
        {
            var capabilities = new List<HeadsetCapability>(MxicCapabilities);
            if (UsesSystemMicrophone) capabilities.Add(HeadsetCapability.MicVolume);
            if (RazerMxicHeadsetProtocol.SupportsSidetone(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.MicMonitoring);
            }
            if (RazerMxicHeadsetProtocol.SupportsAnc(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.Anc);
            }
            if (_connection.ProductId == 0x059F)
            {
                // 059F microphone volume and sidetone are provided by Simple Service
                // on the headset's own "- Chat" / "- Game" Windows audio endpoints.
                capabilities.Add(HeadsetCapability.MicVolume);
                capabilities.Add(HeadsetCapability.MicMonitoring);
            }

            return capabilities.ToArray();
        }
    }

    private HeadsetCapability[] ValkyrieProductCapabilities
    {
        get
        {
            var capabilities = new List<HeadsetCapability>(ValkyrieCapabilities);
            if (RazerValkyrieHeadsetProtocol.SupportsSidetone.Contains(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.MicMonitoring);
            }
            if (RazerValkyrieHeadsetProtocol.SupportsAnc.Contains(_connection.ProductId))
            {
                capabilities.Add(HeadsetCapability.Anc);
            }

            return capabilities.ToArray();
        }
    }

    private HeadsetCapability[] BillieProductCapabilities
    {
        get
        {
            var capabilities = new List<HeadsetCapability>(ValkyrieCapabilities);
            if (_connection.ProductId is 0x0567 or 0x0568)
            {
                capabilities.Add(HeadsetCapability.Haptics);
            }

            return capabilities.ToArray();
        }
    }

    private bool IsCapabilityAvailable(HeadsetCapability capability) => capability switch
    {
        HeadsetCapability.Firmware => _hasFirmware,
        HeadsetCapability.Serial => _hasSerial,
        HeadsetCapability.Edition => _hasEdition,
        HeadsetCapability.Link => _hasLink,
        HeadsetCapability.Battery => _hasBattery,
        HeadsetCapability.Charging => _hasCharging,
        HeadsetCapability.EqPreset => _hasEqPreset,
        HeadsetCapability.EqBands => _hasEqBands,
        HeadsetCapability.Bass => _hasBass,
        HeadsetCapability.MicMuted => _hasMicMuted,
        HeadsetCapability.MicVolume => _hasMicVolume,
        HeadsetCapability.AudioSource => _hasAudioSource,
        HeadsetCapability.NoiseSuppression => _hasNoiseSuppression,
        HeadsetCapability.Anc => _hasAnc,
        HeadsetCapability.Lighting => _hasLighting,
        HeadsetCapability.Haptics => _hasHaptics,
        HeadsetCapability.ParametricEq => _hasParametricEq || _hasSeirenV3ProParametricEq,
        HeadsetCapability.MicCompressor => _hasMicCompressor,
        HeadsetCapability.MicMonitoring => _hasMicMonitoring,
        HeadsetCapability.Dnd => _hasDnd,
        HeadsetCapability.AutoPause => _hasAutoPause,
        HeadsetCapability.GestureControl => _hasGestureControl,
        HeadsetCapability.TapSpeed => _hasTapSpeed,
        HeadsetCapability.Dolby => _hasDolby,
        HeadsetCapability.NightMode => _hasNightMode,
        HeadsetCapability.VoicePrompts => _hasVoicePrompts,
        HeadsetCapability.MicDeEsser => _hasMicDeEsser,
        HeadsetCapability.MicLimiter => _hasMicLimiter,
        HeadsetCapability.MicHpf => _hasMicHpf,
        HeadsetCapability.MicLimiterEnabled => _hasMicLimiterEnabled,
        HeadsetCapability.MicReverb => _hasMicReverb,
        HeadsetCapability.Dock => _hasDock,
        HeadsetCapability.MicEqBands => _hasMicEqBands,
        HeadsetCapability.AutoSleep => _hasCarolPower,
        HeadsetCapability.ExternalPower => _carolExternalPowerStatus is not null,
        HeadsetCapability.SpatialMode => _spatialMode is not null,
        HeadsetCapability.AudioOutputSource => _audioOutputSource is not null &&
            _audioIoStatus is not null && _connection.ProductId == 0x0548,
        _ => false,
    };

    private void ClearCapabilityFlags()
    {
        _hasFirmware = false;
        _hasSerial = false;
        _hasEdition = false;
        _hasLink = false;
        _hasBattery = false;
        _hasCharging = false;
        _hasEqPreset = false;
        _hasEqBands = false;
        _spatialMode = null;
        _audioOutputSource = null;
        _audioIoStatus = null;
        _hasBass = false;
        _hasMicMuted = false;
        _hasMicVolume = false;
        _hasAudioSource = false;
        _hasNoiseSuppression = false;
        _hasAnc = false;
        _hasLighting = false;
        _hasHaptics = false;
        _hasParametricEq = false;
        ClearSeirenV3ProParametricEqState();
        _hasMicCompressor = false;
        _hasMicMonitoring = false;
        _hasSimpleServiceSidetone = false;
        _hasDnd = false;
        _hasAutoPause = false;
        _hasGestureControl = false;
        _tapSpeed = null;
        _hasTapSpeed = false;
        _hasDolby = false;
        _hasNightMode = false;
        _hasVoicePrompts = false;
        _hasMicDeEsser = false;
        _hasMicLimiter = false;
        _hasMicHpf = false;
        _hasMicLimiterEnabled = false;
        _hasMicReverb = false;
        _hasDock = false;
        _hasMicEqBands = false;
        _gipMicPreset = null;
        _hasCarolPower = false;
        ApplyCarolExternalPower(null);
        ApplyBatteryPercent(null);
        FirmwareText = ChargingText = SerialText = EditionText = LinkStatusText = "--";
        DockFirmwareText = DockSerialText = DockEditionText = "--";
        foreach (var group in new[] { GipAudioControls, GipMicControls, GipPowerControls, GipLightingControls, GipOtherControls })
            group.Clear();
        // A failed item never visits ApplyState's success branches to hide its old control.
        OnPropertyChanged(string.Empty);
    }

    private void SetProbeState(RazerHeadsetProbeState state)
    {
        _probeState = state;
        OnPropertyChanged(nameof(ProbeState));
        OnPropertyChanged(nameof(HasCapabilityProbe));
        OnPropertyChanged(nameof(CapabilityText));
        OnPropertyChanged(nameof(ProtocolTotalCount));
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(CanEditSpatialMode));
        OnPropertyChanged(nameof(CanEditAudioOutputSource));
        OnPropertyChanged(nameof(CanEditTapSpeed));
        OnPropertyChanged(nameof(CanRefresh));
        OnPropertyChanged(nameof(CanApplyLighting));
        OnPropertyChanged(nameof(CanApplySeirenV3Pro));
        OnPropertyChanged(nameof(EqPresetVisibility));
        OnPropertyChanged(nameof(GenericStatusVisibility));
        OnPropertyChanged(nameof(LightingVisibility));
    }

    private static bool HasAnyValue(RazerHeadsetAudioState state) =>
        state.Firmware is not null || state.BatteryPercent is not null || state.Charging is not null ||
        state.EqPreset is not null || state.EqBands is not null || state.MicBands is not null ||
        state.Bass is not null || state.MicMuted is not null || state.MicVolume is not null ||
        state.AudioSource is not null || state.SpatialMode is not null || state.OutputSource is not null ||
        state.AudioIoStatus is not null || state.NoiseSuppression is not null || state.AncState is not null ||
        state.AncLevel is not null || state.ParametricEq is not null || state.MicCompressor is not null ||
        state.MicDeEsser is not null || state.MicReverb is not null || state.MicLimiter is not null ||
        state.MicHpf is not null || state.MicLimiterEnabled is not null ||
        state.Dnd is not null || state.VoicePrompts is not null || state.AutoPause is not null ||
        state.GestureControl is not null || state.TapSpeed is not null ||
        state.Dolby is not null || state.NightMode is not null ||
        state.Haptics is not null || state.MicReturnSwitch is not null || state.SidetonePercent is not null ||
        state.SerialNumber is not null || state.Edition is not null || state.LinkStatus is not null ||
        state.DockFirmware is not null || state.DockSerialNumber is not null || state.DockEdition is not null ||
        state.ChromaEffect is not null || state.ChromaBrightness is not null ||
        state.GipControls is { Count: > 0 } || state.GipMicPreset is not null ||
        state.CarolPower is not null || state.ExternalPowerStatus is not null;
}
