using System.Text.Json;

namespace OpenSynapse.Core.Profiles;

/// <summary>Chroma controls for devices that use the shared class 0x10 channel.</summary>
public sealed class ChromaProfileSettings
{
    public int? BrightnessPercent { get; set; }
    public string? Effect { get; set; }
    public string? PrimaryColor { get; set; }
    public string? SecondaryColor { get; set; }
    public Dictionary<string, string>? ArgbFrames { get; set; }
    public ChromaWirelessArgbProfileSettings? WirelessArgb { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidatePercent(BrightnessPercent, nameof(BrightnessPercent));
        ArgbFrames = ArgbFrames is null
            ? null
            : ProfileDictionary.Normalize(ArgbFrames);
        WirelessArgb?.ApplySafeDefaults();
    }

    internal ChromaProfileSettings Clone() => new()
    {
        BrightnessPercent = BrightnessPercent,
        Effect = Effect,
        PrimaryColor = PrimaryColor,
        SecondaryColor = SecondaryColor,
        ArgbFrames = ArgbFrames is null
            ? null
            : new Dictionary<string, string>(ArgbFrames, StringComparer.OrdinalIgnoreCase),
        WirelessArgb = WirelessArgb?.Clone(),
    };
}

/// <summary>
/// GlitterWireless (0F2C/0F2E) keeps separate strip and fan layouts. The shape mode is
/// a software slot selector; the hardware receives LED counts plus 381-byte RGB frames.
/// </summary>
public sealed class ChromaWirelessArgbProfileSettings
{
    /// <summary>
    /// Software-side selection between the 381-byte custom-frame layout and the
    /// regular class-0F effect saved on ChromaProfileSettings.Effect. Null means
    /// the layout was written by an older profile that predated this marker, so
    /// the custom layout remains active for compatibility.
    /// </summary>
    public bool? CustomFrameActive { get; set; }
    public bool? IsStripMode { get; set; }
    public ChromaWirelessArgbLayoutProfile? Strip { get; set; }
    public ChromaWirelessArgbLayoutProfile? Fan { get; set; }

    internal void ApplySafeDefaults()
    {
        Strip?.ApplySafeDefaults();
        Fan?.ApplySafeDefaults();
    }

    internal ChromaWirelessArgbProfileSettings Clone() => new()
    {
        CustomFrameActive = CustomFrameActive,
        IsStripMode = IsStripMode,
        Strip = Strip?.Clone(),
        Fan = Fan?.Clone(),
    };
}

public sealed class ChromaWirelessArgbLayoutProfile
{
    public const int PortCount = 3;
    public const int MaxLedsPerPort = 120;

    public List<int>? LedCounts { get; set; }
    public Dictionary<string, string>? Frames { get; set; }

    internal void ApplySafeDefaults()
    {
        if (LedCounts is { } counts)
        {
            if (counts.Count != PortCount || counts.Any(count => count is < 0 or > MaxLedsPerPort))
            {
                throw new InvalidDataException(
                    $"Wireless ARGB LED counts must contain {PortCount} values in 0..{MaxLedsPerPort}.");
            }
        }

        Frames = Frames is null ? null : ProfileDictionary.Normalize(Frames);
        if (Frames is { Count: 0 })
        {
            Frames = null;
        }
        if (Frames is null)
        {
            return;
        }

        foreach (var (portText, encoded) in Frames)
        {
            if (!int.TryParse(portText, out var port) || port is < 0 or >= PortCount)
            {
                throw new InvalidDataException("Wireless ARGB frame ports must be 0, 1 or 2.");
            }

            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(encoded);
            }
            catch (FormatException)
            {
                throw new InvalidDataException("A wireless ARGB frame is not valid base64.");
            }

            if (bytes.Length is 0 || bytes.Length % 3 != 0 ||
                bytes.Length / 3 > MaxLedsPerPort)
            {
                throw new InvalidDataException(
                    $"A wireless ARGB frame must contain 1..{MaxLedsPerPort} RGB colors.");
            }

            if (LedCounts is { } declared && bytes.Length / 3 != declared[port])
            {
                throw new InvalidDataException(
                    $"Wireless ARGB port {port} frame does not match its LED count.");
            }
        }
    }

    internal ChromaWirelessArgbLayoutProfile Clone() => new()
    {
        LedCounts = LedCounts?.ToList(),
        Frames = Frames is null
            ? null
            : new Dictionary<string, string>(Frames, StringComparer.OrdinalIgnoreCase),
    };
}

/// <summary>
/// Freyja (0F45) / Soma Sensa HD (0F6D) global and four-zone audio-haptics state.
/// Region keys are the protocol body ids 340, 325, 126 and 226.
/// </summary>
public sealed class HapticsProfileSettings
{
    internal static readonly string[] RegionIds = ["340", "325", "126", "226"];

    public bool? Enabled { get; set; }
    public int? Intensity { get; set; }
    public int? Gain { get; set; }
    public int? Perception { get; set; }
    public int? Transient { get; set; }
    public int? SignalGain { get; set; }
    public bool? ApplyToAllRegions { get; set; }
    public Dictionary<string, HapticsRegionProfileSettings>? Regions { get; set; }

    internal void ApplySafeDefaults()
    {
        if (Intensity is < 1 or > 6)
        {
            throw new InvalidDataException("Haptics intensity must be between 1 and 6.");
        }
        MouseProfileSettings.ValidatePercent(Gain, nameof(Gain));
        MouseProfileSettings.ValidatePercent(Perception, nameof(Perception));
        MouseProfileSettings.ValidatePercent(Transient, nameof(Transient));
        MouseProfileSettings.ValidatePercent(SignalGain, nameof(SignalGain));
        Regions = Regions is null ? null : ProfileDictionary.Normalize(Regions);
        if (Regions is { Count: 0 })
        {
            Regions = null;
        }
        if (Regions is null)
        {
            return;
        }

        foreach (var (regionId, region) in Regions)
        {
            if (!RegionIds.Contains(regionId, StringComparer.Ordinal))
            {
                throw new InvalidDataException($"Unknown haptics region id '{regionId}'.");
            }
            if (region is null)
            {
                throw new InvalidDataException("Haptics region settings cannot be null.");
            }
            region.ApplySafeDefaults();
        }
    }

    internal HapticsProfileSettings Clone() => new()
    {
        Enabled = Enabled,
        Intensity = Intensity,
        Gain = Gain,
        Perception = Perception,
        Transient = Transient,
        SignalGain = SignalGain,
        ApplyToAllRegions = ApplyToAllRegions,
        Regions = Regions?.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Clone(),
            StringComparer.Ordinal),
    };
}

public sealed class HapticsRegionProfileSettings
{
    public bool? Enabled { get; set; }
    public int? Percentage { get; set; }

    internal void ApplySafeDefaults() =>
        MouseProfileSettings.ValidatePercent(Percentage, nameof(Percentage));

    internal HapticsRegionProfileSettings Clone() => new()
    {
        Enabled = Enabled,
        Percentage = Percentage,
    };
}

/// <summary>The 053E mixer's persisted mute, brightness, routing and microphone EQ state.</summary>
public sealed class MixerProfileSettings
{
    public const int RoutingCellCount = 32;
    public const int MicEqBandCount = 10;

    public List<bool>? ChannelMutes { get; set; }
    public bool? MicMute { get; set; }
    public int? BrightnessPercent { get; set; }
    /// <summary>Flattened input-major 8 x 4 matrix: index = input * 4 + output.</summary>
    public List<bool>? Routing { get; set; }
    public bool? MicEqEnabled { get; set; }
    /// <summary>Ten band gains in dB, ordered 30 Hz through 16 kHz.</summary>
    public List<int>? MicEqBands { get; set; }

    internal void ApplySafeDefaults()
    {
        if (ChannelMutes is { Count: not 4 })
        {
            throw new InvalidDataException("Mixer channel mutes must contain exactly four channels.");
        }

        if (Routing is { Count: not RoutingCellCount })
        {
            throw new InvalidDataException("Mixer routing must contain exactly 32 input/output cells.");
        }

        if (MicEqBands is { } bands)
        {
            if (bands.Count != MicEqBandCount)
            {
                throw new InvalidDataException("Mixer microphone EQ must contain exactly ten bands.");
            }

            if (bands.Any(level => level is < -12 or > 12))
            {
                throw new InvalidDataException("Mixer microphone EQ levels must be between -12 and 12 dB.");
            }
        }

        MouseProfileSettings.ValidatePercent(BrightnessPercent, nameof(BrightnessPercent));
    }

    internal MixerProfileSettings Clone() => new()
    {
        ChannelMutes = ChannelMutes?.ToList(),
        MicMute = MicMute,
        BrightnessPercent = BrightnessPercent,
        Routing = Routing?.ToList(),
        MicEqEnabled = MicEqEnabled,
        MicEqBands = MicEqBands?.ToList(),
    };
}

/// <summary>
/// Raptor 27 native panel values. These are only applied through the optional
/// ScarlettNative 1.0.11 dependency; Chroma lighting stays in ChromaProfileSettings.
/// </summary>
public sealed class RaptorProfileSettings
{
    public int? DisplayMode { get; set; }
    public int? Brightness { get; set; }
    public int? Contrast { get; set; }
    public int? Overdrive { get; set; }
    public int? Gamma { get; set; }
    public int? ColorPreset { get; set; }
    public int? RedPercent { get; set; }
    public int? GreenPercent { get; set; }
    public int? BluePercent { get; set; }
    /// <summary>Raptor 27 (165 Hz), PID 0F28 only.</summary>
    public int? Gamut { get; set; }
    /// <summary>Raptor 27 (165 Hz), PID 0F28 only.</summary>
    public bool? ThxCinemaEnabled { get; set; }

    internal bool HasValues =>
        DisplayMode is not null || Brightness is not null || Contrast is not null ||
        Overdrive is not null || Gamma is not null || ColorPreset is not null ||
        RedPercent is not null || GreenPercent is not null || BluePercent is not null ||
        Gamut is not null || ThxCinemaEnabled is not null;

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidateRange(DisplayMode, 0, 5, nameof(DisplayMode));
        MouseProfileSettings.ValidatePercent(Brightness, nameof(Brightness));
        MouseProfileSettings.ValidatePercent(Contrast, nameof(Contrast));
        MouseProfileSettings.ValidateRange(Overdrive, 0, 2, nameof(Overdrive));
        MouseProfileSettings.ValidateRange(Gamma, 0, 2, nameof(Gamma));
        if (ColorPreset is { } preset && preset is not (1 or 4 or 5 or 8 or 11 or 12))
        {
            throw new InvalidDataException("Raptor color preset is not supported by the hardware.");
        }

        MouseProfileSettings.ValidatePercent(RedPercent, nameof(RedPercent));
        MouseProfileSettings.ValidatePercent(GreenPercent, nameof(GreenPercent));
        MouseProfileSettings.ValidatePercent(BluePercent, nameof(BluePercent));
        MouseProfileSettings.ValidateRange(Gamut, 0, 2, nameof(Gamut));
    }

    internal RaptorProfileSettings Clone() => new()
    {
        DisplayMode = DisplayMode,
        Brightness = Brightness,
        Contrast = Contrast,
        Overdrive = Overdrive,
        Gamma = Gamma,
        ColorPreset = ColorPreset,
        RedPercent = RedPercent,
        GreenPercent = GreenPercent,
        BluePercent = BluePercent,
        Gamut = Gamut,
        ThxCinemaEnabled = ThxCinemaEnabled,
    };
}

/// <summary>Kiyo image, white-balance and focus state written through its native camera DLL.</summary>
public sealed class KiyoProfileSettings
{
    public int? Brightness { get; set; }
    public int? Contrast { get; set; }
    public int? Saturation { get; set; }
    public bool? WhiteBalanceAuto { get; set; }
    public int? WhiteBalanceTemperature { get; set; }
    public bool? FocusAuto { get; set; }
    public int? FocusValue { get; set; }

    internal void ApplySafeDefaults()
    {
        if (WhiteBalanceTemperature is < 0)
        {
            throw new InvalidDataException("Kiyo white-balance temperature cannot be negative.");
        }
    }

    internal KiyoProfileSettings Clone() => new()
    {
        Brightness = Brightness,
        Contrast = Contrast,
        Saturation = Saturation,
        WhiteBalanceAuto = WhiteBalanceAuto,
        WhiteBalanceTemperature = WhiteBalanceTemperature,
        FocusAuto = FocusAuto,
        FocusValue = FocusValue,
    };
}

/// <summary>
/// One persisted gamepad button assignment. Data holds the encoded block without
/// padding: its count is the size byte the protocol writes.
/// </summary>
public sealed class GamepadButtonAssignmentProfile
{
    public byte ButtonId { get; set; }
    public byte Mode { get; set; }
    public byte Function { get; set; }
    public List<byte>? Data { get; set; }

    internal void ApplySafeDefaults()
    {
        if (ButtonId == 0)
        {
            throw new InvalidDataException("Gamepad button-assignment IDs start at 1.");
        }
        if (Mode > 1)
        {
            throw new InvalidDataException("Gamepad button-assignment mode must be 0 or 1.");
        }
        if (Data is { Count: > 5 })
        {
            throw new InvalidDataException("Gamepad button-assignment data is limited to five bytes.");
        }
    }

    internal GamepadButtonAssignmentProfile Clone() => new()
    {
        ButtonId = ButtonId,
        Mode = Mode,
        Function = Function,
        Data = Data?.ToList(),
    };
}

/// <summary>Per-trigger analog range or digital actuation state.</summary>
public sealed class GamepadTriggerProfileSettings
{
    public string? Mode { get; set; }
    public int? StartPercent { get; set; }
    public int? EndPercent { get; set; }
    public int? ActuationIndex { get; set; }
    public bool? RapidTrigger { get; set; }

    internal void ApplySafeDefaults()
    {
        MouseProfileSettings.ValidatePercent(StartPercent, nameof(StartPercent));
        MouseProfileSettings.ValidatePercent(EndPercent, nameof(EndPercent));
        if (StartPercent is { } start && EndPercent is { } end && start > end)
        {
            throw new InvalidDataException("Gamepad trigger range start must not exceed its end.");
        }
        MouseProfileSettings.ValidateRange(ActuationIndex, 0, 6, nameof(ActuationIndex));
    }

    internal GamepadTriggerProfileSettings Clone() => new()
    {
        Mode = Mode,
        StartPercent = StartPercent,
        EndPercent = EndPercent,
        ActuationIndex = ActuationIndex,
        RapidTrigger = RapidTrigger,
    };
}

/// <summary>
/// Complete 16-value analog calibration snapshot from the gamepad's 0C:99/0C:19 block.
/// Device-specific trigger limits are validated by the gamepad service during replay.
/// </summary>
public sealed class GamepadCalibrationProfileSettings
{
    public List<int>? Values { get; set; }

    internal void ApplySafeDefaults()
    {
        if (Values is null)
        {
            return;
        }

        if (Values.Count != 16)
        {
            throw new InvalidDataException("Gamepad calibration must contain 16 values.");
        }

        foreach (var value in Values)
        {
            if (value is < 0 or > 8192)
            {
                throw new InvalidDataException("Gamepad calibration values must be between 0 and 8192.");
            }
        }
    }

    internal GamepadCalibrationProfileSettings Clone() => new()
    {
        Values = Values?.ToList(),
    };
}

/// <summary>
/// Gamepad settings the native protocol-25 service actually exposes. TriggerMode
/// stays as the legacy both-sides fallback for profiles written before the
/// per-trigger objects.
/// </summary>
public sealed class GamepadProfileSettings
{
    public int? PollingRateHertz { get; set; }
    public int? PollingRateWirelessHertz { get; set; }
    public int? VibrationStrengthPercent { get; set; }
    public bool? AudioHapticsEnabled { get; set; }
    public int? AudioHapticsIntensityPercent { get; set; }
    public double? LeftStickDeadzone { get; set; }
    public double? RightStickDeadzone { get; set; }
    public int? LeftStickSensitivity { get; set; }
    public int? RightStickSensitivity { get; set; }
    public string? LeftStickCircularity { get; set; }
    public string? RightStickCircularity { get; set; }
    public bool? LeftStickPreventDoubleDeadzone { get; set; }
    public bool? RightStickPreventDoubleDeadzone { get; set; }
    public string? TriggerMode { get; set; }
    public GamepadTriggerProfileSettings? LeftTrigger { get; set; }
    public GamepadTriggerProfileSettings? RightTrigger { get; set; }
    public bool? IgnoreDpadDiagonals { get; set; }
    public int? SocdModeIndex { get; set; }
    public List<GamepadButtonAssignmentProfile>? ButtonAssignments { get; set; }
    public bool? LightingEnabled { get; set; }
    public string? LightingEffect { get; set; }
    public Dictionary<string, string>? LightingParameters { get; set; }
    public GamepadCalibrationProfileSettings? Calibration { get; set; }

    internal void ApplySafeDefaults()
    {
        if (PollingRateHertz is <= 0)
        {
            throw new InvalidDataException("Gamepad polling rate must be positive.");
        }
        if (PollingRateWirelessHertz is <= 0)
        {
            throw new InvalidDataException("Gamepad wireless polling rate must be positive.");
        }
        MouseProfileSettings.ValidatePercent(VibrationStrengthPercent, nameof(VibrationStrengthPercent));
        MouseProfileSettings.ValidatePercent(
            AudioHapticsIntensityPercent,
            nameof(AudioHapticsIntensityPercent));
        ValidateDeadzone(LeftStickDeadzone, nameof(LeftStickDeadzone));
        ValidateDeadzone(RightStickDeadzone, nameof(RightStickDeadzone));
        MouseProfileSettings.ValidatePercent(LeftStickSensitivity, nameof(LeftStickSensitivity));
        MouseProfileSettings.ValidatePercent(RightStickSensitivity, nameof(RightStickSensitivity));
        LeftTrigger?.ApplySafeDefaults();
        RightTrigger?.ApplySafeDefaults();
        MouseProfileSettings.ValidateRange(SocdModeIndex, 0, 4, nameof(SocdModeIndex));
        ValidateButtonAssignments(ButtonAssignments);
        LightingParameters = LightingParameters is null
            ? null
            : ProfileDictionary.Normalize(LightingParameters);
        Calibration?.ApplySafeDefaults();
    }

    private static void ValidateDeadzone(double? value, string name)
    {
        if (value is < 0 or > 100 || (value is { } finite && !double.IsFinite(finite)))
        {
            throw new InvalidDataException($"{name} must be between 0 and 100.");
        }
    }

    private static void ValidateButtonAssignments(List<GamepadButtonAssignmentProfile>? assignments)
    {
        if (assignments is null)
        {
            return;
        }
        foreach (var assignment in assignments)
        {
            if (assignment is null)
            {
                throw new InvalidDataException("Gamepad button assignments must not contain null entries.");
            }
            assignment.ApplySafeDefaults();
        }
        if (assignments.Select(item => (item.ButtonId, item.Mode)).Distinct().Count() != assignments.Count)
        {
            throw new InvalidDataException("Gamepad button assignments must use each button and mode at most once.");
        }
    }
}

/// <summary>
/// Saves one peripheral section and restores the complete device entry if the
/// profile store rejects the write. Keeping the entire entry preserves sections
/// owned by other device pages on the same VID/PID.
/// </summary>
public static class PeripheralProfileStore
{
    public static async Task<bool> SaveAsync(
        ProfileDocument? document,
        Func<CancellationToken, Task<bool>>? save,
        string deviceKey,
        Action<DeviceProfileSettings> mutate,
        CancellationToken cancellationToken)
    {
        if (document is null || save is null)
        {
            return true;
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        ArgumentNullException.ThrowIfNull(mutate);
        var profile = document.GetActiveProfileDefinition();
        if (ProfileDeviceBindings.IsExcluded(profile, deviceKey))
        {
            return false;
        }

        var devices = profile.Devices;
        var created = !devices.TryGetValue(deviceKey, out var device);
        device ??= new DeviceProfileSettings();
        var previous = JsonSerializer.SerializeToNode(device);
        mutate(device);
        if (created)
        {
            devices[deviceKey] = device;
        }

        try
        {
            if (await save(cancellationToken))
            {
                return true;
            }
        }
        catch
        {
            Restore();
            throw;
        }

        Restore();
        return false;

        void Restore()
        {
            var restored = created ? null : previous?.Deserialize<DeviceProfileSettings>() ?? new DeviceProfileSettings();
            foreach (var target in new[] { devices, profile.Devices })
            {
                if (restored is null) target.Remove(deviceKey);
                else target[deviceKey] = restored;
            }
        }
    }
}
