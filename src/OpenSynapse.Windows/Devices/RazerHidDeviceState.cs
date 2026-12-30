using System.Collections.Frozen;
using System.Collections.Immutable;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public enum RazerHidEndpointState
{
    Resolved,
    RecognizedButUnresolved,
    BusyOrUnavailable,
    RestartRequired,
    PairedButDisconnected,
}

public enum RazerSmartTrackingMode
{
    Unknown = -1,
    Adaptive,
    Adjustable,
}

public readonly record struct RazerSmartTrackingState(
    RazerSmartTrackingMode Mode,
    int TrackingDistance,
    int LiftOffDistance,
    int LandingDistance)
{
    public byte? RawLiftMode { get; init; }
}

/// <summary>Onboard button-assignment function ids used by the middleware.</summary>
public static class RazerHidMappingFunctions
{
    public const byte Off = 0x00;
    public const byte ButtonCode = 0x01;
    public const byte KeyCode = 0x02;
    public const byte MacroTypeI = 0x03;
    public const byte MacroTypeII = 0x04;
    public const byte MacroTypeIII = 0x05;
    public const byte Dpi = 0x06;
    public const byte Profile = 0x07;
    public const byte Lighting = 0x08;
    public const byte PowerKeys = 0x09;
    public const byte MediaKeys = 0x0A;
    public const byte DoubleClick = 0x0B;
    public const byte ModeButtonkey = 0x0C;
    public const byte TurboModeKey = 0x0D;
    public const byte TurboModeButton = 0x0E;
    public const byte MacroTypeIV = 0x0F;
    public const byte Controller = 0x10;
    public const byte RazerKey = 0x11;
    public const byte ScrollWheelMode = 0x12;
    public const byte Win8ShortcutsKey = 0x15;
    public const byte Perfect180 = 0x16;
}

public enum RazerHidBackendCapability
{
    FirmwareRead,
    SerialRead,
    DeviceModeRead,
    DeviceModeWrite,
    BatteryRead,
    ChargingRead,
    PollingRateRead,
    PollingRateWrite,
    DpiRead,
    DpiWrite,
    DpiStagesRead,
    DpiStagesWrite,
    IdleTimeoutRead,
    IdleTimeoutWrite,
    LowBatteryThresholdRead,
    LowBatteryThresholdWrite,
    AutoSleepRead,
    AutoSleepWrite,
    BatteryChargeLimiterRead,
    BatteryChargeLimiterWrite,
    TimeToDimRead,
    TimeToDimWrite,
    IndicatorLedConfigurationRead,
    IndicatorLedConfigurationWrite,
    IndicatorLedConfigurationV2Read,
    IndicatorLedConfigurationV2Write,
    GpuCardDetectionRead,
    GpuCardDetectionWrite,
    ForceChromaCtrlRead,
    ForceChromaCtrlWrite,
    ProfileDebounceTimeRead,
    ProfileDebounceTimeWrite,
    ChromaTapRead,
    ChromaTapWrite,
    BatteryDischargeCurveRead,
    BatteryDischargeCurveWrite,
    MacroStorageInfoRead,
    MacroStorageDataWrite,
    MacroStorageNameWrite,
    LkScrollWheelModeRead,
    LkScrollWheelModeWrite,
    BrightnessRead,
    BrightnessWrite,
    LedStateRead,
    LedStateWrite,
    LedEffectRead,
    LedEffectWrite,
    LedColorWrite,
    LedBlinkingWrite,
    LightingEffectWrite,
    MatrixFrameWrite,
    ReactiveTriggerWrite,
    ScrollModeRead,
    ScrollModeWrite,
    MappingRead,
    MappingWrite,
    /// <summary>Host-owned physical accessory button mapping; no firmware table.</summary>
    HostButtonMapping,
    ScrollAccelerationRead,
    ScrollAccelerationWrite,
    SmartReelRead,
    SmartReelWrite,
    SmartReelThresholdRead,
    SmartReelThresholdWrite,
    FnPrimaryWrite,
    KeyswitchOptimizationRead,
    KeyswitchOptimizationWrite,
    HyperPollingIndicatorWrite,
    HyperPollingPairWrite,
    HyperPollingUnpairWrite,
    ScrollFreeNotchedModeRead,
    ScrollFreeNotchedModeWrite,
    ScrollAccelerationLevelRead,
    ScrollAccelerationLevelWrite,
    OnboardProfileRead,
    OnboardProfileWrite,
    WirelessPairingWrite,
    WirelessConnectionStateRead,
    ProximitySensorRead,
    ProximitySensorWrite,
    SensorRotationRead,
    SensorRotationWrite,
    KnobRead,
    KnobWrite,
    GameModeRead,
    GameModeWrite,
    AnalogKeyRead,
    AnalogKeyWrite,
    ModTapRead,
    ModTapWrite,
    OledRead,
    OledWrite,
    HapticScrollRead,
    HapticScrollWrite,
    HapticBrowserModeRead,
    HapticBrowserModeWrite,
    AnalogJoystickRead,
    AnalogJoystickWrite,
    ScrollTactileModeRead,
    ScrollTactileModeWrite,
    DynamicSensitivityRead,
    DynamicSensitivityWrite,
    SmartDimmingRead,
    SmartDimmingWrite,
}

public sealed record RazerHidLightingZoneCapabilities(
    RazerHidLedZone Zone,
    bool CanReadBrightness,
    bool CanWriteBrightness,
    bool CanReadState,
    bool CanWriteState,
    bool CanReadEffect,
    bool CanWriteEffect,
    bool CanReadColor,
    bool CanWriteColor,
    bool CanWriteBlinking,
    IReadOnlySet<RazerHidLightingEffect> LightingEffects);

public sealed record RazerHidCapabilitySnapshot(
    IReadOnlySet<RazerHidBackendCapability> Protocols,
    RazerHidLayoutSupport LayoutSupport,
    RazerHidMatrixDimensions? MatrixDimensions,
    bool SupportsFirmwareLighting,
    bool SupportsZoneLighting,
    bool SupportsMatrixFrames,
    bool SupportsNamedKeyEffects)
{
    public bool Has(RazerHidBackendCapability capability) => Protocols.Contains(capability);

    internal static RazerHidCapabilitySnapshot Create(
        RazerHidDeviceDefinition definition,
        IReadOnlySet<RazerHidBackendCapability> protocols,
        IReadOnlyDictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities> lightingZones)
    {
        var supportsFirmwareLighting = lightingZones.Values.Any(zone =>
            zone.LightingEffects.Count > 0 || zone.CanWriteBrightness || zone.CanWriteState);
        var supportsZoneLighting = lightingZones.Count > 1 ||
            lightingZones.Values.Any(zone => zone.Zone != definition.DefaultLedZone);
        var supportsMatrixFrames = protocols.Contains(RazerHidBackendCapability.MatrixFrameWrite) &&
            definition.MatrixDimensions is not null;
        return new(
            protocols.ToFrozenSet(),
            definition.LayoutSupport,
            definition.MatrixDimensions,
            supportsFirmwareLighting,
            supportsZoneLighting,
            supportsMatrixFrames,
            definition.LayoutSupport == RazerHidLayoutSupport.Verified &&
                supportsMatrixFrames &&
                protocols.Contains(RazerHidBackendCapability.ReactiveTriggerWrite));
    }
}

public sealed class RazerHidDeviceConnection
{
    internal RazerHidDeviceConnection(
        RazerHidDeviceDefinition definition,
        string? devicePath,
        string? physicalDeviceKey,
        RazerHidEndpointState endpointState,
        IReadOnlySet<RazerHidBackendCapability> capabilities,
        IReadOnlyDictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities> lightingZones,
        string? error)
    {
        definition = RazerMousePollingPolicy.ForConnection(definition, devicePath: devicePath);
        Definition = definition;
        DevicePath = devicePath;
        InstanceId = ResolveInstanceId(definition, devicePath, physicalDeviceKey);
        if (!string.IsNullOrWhiteSpace(devicePath))
            RazerPeripheralFirmwareMaintenance.RegisterEndpoint(definition.ProductId, devicePath, InstanceId);
        EndpointState = endpointState;
        // Optional and dock probes can contribute paired writes after the middleware result has been merged.
        if (RazerHidDeviceCatalog.IsMiddlewareMouseReadOnly(definition.ProductId))
            capabilities = capabilities.Where(c => c.ToString().EndsWith("Read", StringComparison.Ordinal)).ToFrozenSet();
        _effectiveCapabilities = Capabilities = capabilities;
        LightingZones = lightingZones;
        SupportedLedZones = lightingZones.Keys.ToFrozenSet();
        SupportedLightingEffects = lightingZones.Values
            .SelectMany(zone => zone.LightingEffects)
            .ToFrozenSet();
        CapabilitySnapshot = RazerHidCapabilitySnapshot.Create(definition, capabilities, lightingZones);
        Error = error;
    }

    private static string ResolveInstanceId(
        RazerHidDeviceDefinition definition,
        string? devicePath,
        string? physicalDeviceKey)
    {
        if (!string.IsNullOrWhiteSpace(physicalDeviceKey))
        {
            return physicalDeviceKey;
        }

        // The container key is preferred; without one the endpoint path is the only
        // stable discriminator. A bare PID merges two same-model devices into one output.
        return string.IsNullOrWhiteSpace(devicePath)
            ? $"1532:{definition.ProductId:X4}"
            : WindowsHidDiscovery.GetPhysicalDeviceKey(devicePath);
    }

    public RazerHidDeviceDefinition Definition { get; }
    internal int? EditionId { get; set; }
    internal bool UsesHostKeyboard { get; set; }
    internal byte? LayoutId { get; set; }
    internal bool LayoutIdProbed { get; set; }
    // Keep Definition intact for endpoint grouping, profile identity and command selection.
    public string DisplayName => RazerProductEditions.DisplayName(Definition.ProductId, EditionId, Definition.DisplayName);
    public RazerHidEndpointState EndpointState { get; }
    public IReadOnlySet<RazerHidBackendCapability> Capabilities { get; }

    // Discovery compares the declared set. Keep firmware exclusions on this connection so
    // switching tabs does not reprobe them or make the next scan look like a new device.
    private IReadOnlySet<RazerHidBackendCapability> _effectiveCapabilities;
    internal IReadOnlySet<RazerHidBackendCapability> EffectiveCapabilities => Volatile.Read(ref _effectiveCapabilities);

    internal void ExcludeUnsupportedRead(RazerHidBackendCapability read) =>
        ImmutableInterlocked.Update(ref _effectiveCapabilities, static (current, rejected) =>
            current.Where(item => item != rejected &&
                (rejected != RazerHidBackendCapability.SensorRotationRead || item != RazerHidBackendCapability.SensorRotationWrite))
                .ToFrozenSet(), read);

    internal void ResetUnsupportedReads() => Volatile.Write(ref _effectiveCapabilities, Capabilities);

    internal IEnumerable<RazerHidBackendCapability> UnavailableCapabilities(
        IReadOnlySet<RazerHidBackendCapability>? unsupported, IReadOnlyDictionary<string, string>? errors) =>
        EffectiveCapabilities.Where(item => unsupported?.Contains(item) == true ||
            errors is { Count: > 0 } && errors.ContainsKey(item.ToString()));

    public IReadOnlyDictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities> LightingZones { get; }
    public IReadOnlySet<RazerHidLedZone> SupportedLedZones { get; }
    public IReadOnlySet<RazerHidLightingEffect> SupportedLightingEffects { get; }
    public RazerHidCapabilitySnapshot CapabilitySnapshot { get; }
    public string? Error { get; }
    public bool IsReady => EndpointState == RazerHidEndpointState.Resolved;

    internal volatile bool IsDisconnected;
    internal string? MouseSerial { get; set; }
    internal string? PairedDpiKey { get; set; }
    internal string? DpiSiblingKey { get; set; }
    internal string DpiTransport => InstanceId.Contains("#linked-", StringComparison.OrdinalIgnoreCase) ? "linked-receiver" :
        RazerProductAliases.IsWirelessAlias(Definition.ProductId) || Definition.HasReceiverIndicator ? "receiver" : "hid";
    internal string? LastDpiReplaySkip { get; set; }
    private sealed record DpiAck(byte Slot, int X, int Y);
    private volatile DpiAck? _dpiAck;
    private RazerHidDpiStage? _lastDpiStage;

    internal (int X, int Y)? GetAcknowledgedDpi(byte profileId) =>
        !IsDisconnected && _dpiAck is { } ack && ack.Slot == profileId ? (ack.X, ack.Y) : null;

    internal void NoteDpiWrite(byte slot, int x, int y) => _dpiAck = new(slot, x, y);
    internal void ForgetDpi() => _dpiAck = null;

    internal void ObserveDpiStage(RazerHidDpiStages table)
    {
        var stage = table.Active;
        if (_lastDpiStage is { } old && (old.Number, old.X, old.Y) != (stage.Number, stage.X, stage.Y)) ForgetDpi();
        _lastDpiStage = stage;
    }

    /// <summary>
    /// Whether the native RazerHid page will render a card for this connection.
    /// A resolved accessory such as the 00F1 dock can answer discovery without
    /// exposing any native controls; its Chroma card must then remain visible.
    /// </summary>
    public bool ShowsDeviceCard =>
        IsReady
            ? Capabilities.Count > 0
            : Definition.Category == DeviceCategory.Keyboard || IsPlaceholder ||
              EndpointState is RazerHidEndpointState.RestartRequired or RazerHidEndpointState.BusyOrUnavailable;

    /// <summary>
    /// A row kept only so a device whose link is gone stays visible and recoverable.
    /// It is not usable, but hiding it would leave the user with no explanation.
    /// </summary>
    public bool IsPlaceholder { get; init; }

    public string InstanceId { get; }
    internal string? DevicePath { get; }

    // 054A lighting commands target the region the device reports. The physical
    // link owns that mapping; a rescan rebuilds the connection after reconnecting.
    internal byte? LeviathanRegionId { get; set; }

    /// <summary>
    /// The polling-rate command family the firmware accepted on this connection. A
    /// dual-link dongle uses the high-speed pair only while docked, so the catalog
    /// preference is a starting point, not a guarantee. A rescan rebuilds the connection
    /// object and a re-dock changes the endpoint, so this cache never outlives the
    /// physical link it was learned on.
    /// </summary>
    internal bool? PollingRateUsesHighRate { get; set; }

    /// <summary>
    /// The model ladder resolved for the physical connection. The command family
    /// accepted by a read does not establish a higher supported rate.
    /// </summary>
    public IReadOnlyList<int> EffectivePollingRates => Definition.PollingRates;

    /// <summary>
    /// A rescan rebuilds the connection object even when the endpoint did not change.
    /// Dedup state must follow the endpoint, not the object identity.
    /// </summary>
    internal bool IsSameEndpoint(RazerHidDeviceConnection other) =>
        StringComparer.OrdinalIgnoreCase.Equals(InstanceId, other.InstanceId) &&
        StringComparer.OrdinalIgnoreCase.Equals(DevicePath, other.DevicePath);

    public DeviceDescriptor ToDescriptor() => new(
        DevicePath ?? $"opensynapse://1532/{Definition.ProductId:X4}/{Uri.EscapeDataString(InstanceId)}",
        DisplayName,
        RazerHidDeviceDefinition.VendorId,
        Definition.ProductId,
        EndpointState == RazerHidEndpointState.Resolved
            ? DeviceAccessState.Available
            : DeviceAccessState.BusyOrUnavailable,
        EndpointState == RazerHidEndpointState.Resolved
            ? DeviceCapabilityState.PendingValidation
            : DeviceCapabilityState.Blocked,
        91,
        0,
        0,
        "razer-hid-standard",
        Definition.Category,
        InstanceId);
}

public sealed record RazerHidBasicState(
    Version? Firmware,
    string? Serial,
    bool? SoftwareMode,
    int? BatteryPercent,
    bool? IsCharging,
    int? PollingRate,
    int? DpiX,
    int? DpiY,
    int? IdleTimeoutSeconds,
    int? LowBatteryThresholdPercent,
    bool? AutoSleepEnabled,
    bool? BatteryChargeLimiterEnabled,
    int? BatteryChargeLimiterPercent,
    bool? TimeToDimEnabled,
    int? TimeToDimSeconds,
    byte? TimeToDimPercent,
    byte? IndicatorLedConfiguration,
    bool? GpuCardDetectionEnabled,
    bool? ForceChromaCtrlEnabled,
    RazerHidProfileDebounce? ProfileDebounce,
    RazerHidChromaTap? ChromaTap,
    byte? BatteryDischargeCurve,
    RazerHidMacroStorageInfo? MacroStorageInfo,
    byte? LkScrollWheelModeMask,
    byte? Brightness,
    IReadOnlyDictionary<string, string> Errors,
    IReadOnlySet<RazerHidBackendCapability> UnsupportedCapabilities,
    RazerHidIndicatorLedConfigurationV2? IndicatorLedConfigurationV2 = null,
    RazerHidSensorRotation? SensorRotation = null,
    RazerHidDynamicSensitivity? DynamicSensitivity = null);
