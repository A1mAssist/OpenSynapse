using System.Text.Json;

namespace OpenSynapse.Core.Profiles;

/// <summary>Persisted lighting settings for one Razer IoT device/region.</summary>
public sealed class RazerIotLightingSettings
{
    public byte RegionId { get; set; }
    public int? BrightnessPercent { get; set; }
    public byte? EffectId { get; set; }
    public byte? Flags { get; set; }
    public byte? Rate { get; set; }
    public byte[]? Colors { get; set; }

    public RazerIotLightingSettings Clone() => new()
    {
        RegionId = RegionId,
        BrightnessPercent = BrightnessPercent,
        EffectId = EffectId,
        Flags = Flags,
        Rate = Rate,
        Colors = Colors?.ToArray(),
    };

    internal void Validate()
    {
        if (BrightnessPercent is < 0 or > 100)
        {
            throw new InvalidDataException("Razer IoT brightness must be between 0 and 100.");
        }

        if (Colors is { } colors && (colors.Length > 6 || colors.Length % 3 != 0))
        {
            throw new InvalidDataException("Razer IoT effect colors must be complete RGB triplets within 6 bytes.");
        }
    }
}

/// <summary>Persisted lighting settings for one ASRock Chroma channel.</summary>
public sealed class RazerASRockChannelSettings
{
    public int? BrightnessPercent { get; set; }
    public int? ChromaEffectId { get; set; }
    public byte Red { get; set; } = 255;
    public byte Green { get; set; }
    public byte Blue { get; set; }
    public int? Speed { get; set; } = 100;

    public RazerASRockChannelSettings Clone() => new()
    {
        BrightnessPercent = BrightnessPercent,
        ChromaEffectId = ChromaEffectId,
        Red = Red,
        Green = Green,
        Blue = Blue,
        Speed = Speed,
    };

    internal void Validate(int channel)
    {
        if (channel is < 0 or > 6)
        {
            throw new InvalidDataException($"ASRock Chroma channel {channel} is outside the verified 0..6 range.");
        }

        if (BrightnessPercent is < 0 or > 100)
        {
            throw new InvalidDataException("ASRock Chroma brightness must be between 0 and 100.");
        }

        if (ChromaEffectId is < 0 or > 14)
        {
            throw new InvalidDataException("ASRock Chroma effect must be between 0 and 14.");
        }

        if (Speed is < 0 or > 100)
        {
            throw new InvalidDataException("ASRock Chroma effect speed must be between 0 and 100.");
        }
    }
}

/// <summary>All persisted ASRock Chroma channel values for the 030A board.</summary>
public sealed class RazerASRockLightingSettings
{
    public Dictionary<int, RazerASRockChannelSettings> Channels { get; set; } = new();

    public RazerASRockLightingSettings Clone() => new()
    {
        Channels = Channels.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Clone()),
    };

    internal void Validate()
    {
        if (Channels is null)
        {
            throw new InvalidDataException("ASRock Chroma channel settings are missing.");
        }

        foreach (var (channel, settings) in Channels)
        {
            if (settings is null)
            {
                throw new InvalidDataException($"ASRock Chroma channel {channel} settings are missing.");
            }

            settings.Validate(channel);
        }
    }
}

/// <summary>
/// Stores IoT and ASRock lighting in the existing per-device Extras map so no
/// shared profile schema change is needed and ordinary HID profiles stay untouched.
/// </summary>
public static class RazerIotProfileStore
{
    public const string IotSettingKey = "razeriot.lighting";
    public const string AsRockSettingKey = "razerasrock.lighting";
    public const string AsRockDeviceKey = "asrock:030A";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    public static string IotDeviceKey(ushort productId, string identityKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(identityKey);
        return $"iot:{productId:X4}:{identityKey.Trim().ToUpperInvariant()}";
    }

    public static RazerIotLightingSettings? LoadIot(
        ProfileDocument document,
        string deviceKey)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        if (!TryGetExtra(document, deviceKey, IotSettingKey, out var raw))
        {
            return null;
        }

        RazerIotLightingSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<RazerIotLightingSettings>(raw, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The saved Razer IoT lighting for '{deviceKey}' is malformed: {exception.Message}",
                exception);
        }

        if (settings is null)
        {
            throw new InvalidDataException($"The saved Razer IoT lighting for '{deviceKey}' is empty.");
        }

        settings.Validate();
        return settings;
    }

    public static RazerASRockLightingSettings? LoadAsRock(ProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (!TryGetExtra(document, AsRockDeviceKey, AsRockSettingKey, out var raw))
        {
            return null;
        }

        RazerASRockLightingSettings? settings;
        try
        {
            settings = JsonSerializer.Deserialize<RazerASRockLightingSettings>(raw, JsonOptions);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The saved ASRock Chroma lighting is malformed: {exception.Message}",
                exception);
        }

        if (settings is null)
        {
            throw new InvalidDataException("The saved ASRock Chroma lighting is empty.");
        }

        settings.Validate();
        return settings;
    }

    public static RazerIotProfileTransaction WriteIot(
        ProfileDocument document,
        string deviceKey,
        RazerIotLightingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceKey);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        return WriteExtra(document, deviceKey, IotSettingKey, json, "json");
    }

    public static RazerIotProfileTransaction WriteAsRock(
        ProfileDocument document,
        RazerASRockLightingSettings settings)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);
        settings.Validate();
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        return WriteExtra(document, AsRockDeviceKey, AsRockSettingKey, json, "json");
    }

    private static bool TryGetExtra(
        ProfileDocument document,
        string deviceKey,
        string settingKey,
        out string value)
    {
        value = string.Empty;
        var profile = document.GetActiveProfileDefinition();
        if (!profile.Devices.TryGetValue(deviceKey, out var device) ||
            !device.Extras.TryGetValue(settingKey, out var extra) ||
            string.IsNullOrWhiteSpace(extra.Value))
        {
            return false;
        }

        value = extra.Value!;
        return true;
    }

    private static RazerIotProfileTransaction WriteExtra(
        ProfileDocument document,
        string deviceKey,
        string settingKey,
        string value,
        string kind)
    {
        var profile = document.GetActiveProfileDefinition();
        var createdDevice = !profile.Devices.TryGetValue(deviceKey, out var device);
        if (createdDevice)
        {
            device = new DeviceProfileSettings();
            profile.Devices[deviceKey] = device;
        }

        var hadPrevious = device!.Extras.TryGetValue(settingKey, out var previous);
        var previousCopy = previous is null
            ? null
            : new DeviceSettingValue { Kind = previous.Kind, Value = previous.Value };
        device.Extras[settingKey] = new DeviceSettingValue { Kind = kind, Value = value };
        return new RazerIotProfileTransaction(
            profile,
            deviceKey,
            settingKey,
            createdDevice,
            hadPrevious,
            previousCopy);
    }
}

/// <summary>Restores the exact in-memory Extras entry when a profile save fails.</summary>
public sealed class RazerIotProfileTransaction
{
    private readonly ProfileDefinition _profile;
    private readonly string _deviceKey;
    private readonly string _settingKey;
    private readonly bool _createdDevice;
    private readonly bool _hadPrevious;
    private readonly DeviceSettingValue? _previous;

    internal RazerIotProfileTransaction(
        ProfileDefinition profile,
        string deviceKey,
        string settingKey,
        bool createdDevice,
        bool hadPrevious,
        DeviceSettingValue? previous)
    {
        _profile = profile;
        _deviceKey = deviceKey;
        _settingKey = settingKey;
        _createdDevice = createdDevice;
        _hadPrevious = hadPrevious;
        _previous = previous;
    }

    public void Rollback()
    {
        if (_createdDevice)
        {
            _profile.Devices.Remove(_deviceKey);
            return;
        }

        if (!_profile.Devices.TryGetValue(_deviceKey, out var device))
        {
            return;
        }

        if (_hadPrevious && _previous is not null)
        {
            device.Extras[_settingKey] = _previous;
        }
        else
        {
            device.Extras.Remove(_settingKey);
        }
    }
}
