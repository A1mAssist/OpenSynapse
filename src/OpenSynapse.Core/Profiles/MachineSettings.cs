using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.Profiles;

// A soundbar excluded from profile switching can still lose its manual settings on USB power loss.
public sealed record LeviathanV2XPreferences(
    string? EqPreset = null, Dictionary<string, int>? EqBands = null, int? Bass = null, bool? AutoSleepEnabled = null);

public enum CapsLockLightMode { Follow, Dark, Solid }
public sealed record CapsLockLight(CapsLockLightMode Mode = CapsLockLightMode.Follow,
    byte Red = 255, byte Green = 255, byte Blue = 255);

/// <summary>
/// Machine-level values that must not move with a profile: GPU routing, the Fn
/// key row, startup, overlay and language/update preferences.
/// </summary>
public sealed class MachineSettings
{
    public BladeGpuMode? GpuMode { get; set; }
    public bool? FnKeyPrimary { get; set; }
    public bool? StartWithWindows { get; set; }
    [JsonPropertyName("startupEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyStartupEnabled
    {
        get => null;
        set => StartWithWindows ??= value;
    }
    public bool? OverlayEnabled { get; set; }
    public bool? TaskbarStripEnabled { get; set; }
    public string? Language { get; set; }
    public string? UpdateChannel { get; set; }
    public bool? AutoUpdateEnabled { get; set; }
    // PID ("02A7") -> the per-key setting last applied on that device.
    public Dictionary<string, int> RazerHidAnalogKeyLastModified { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> RazerHidChromaFrameRateLimits { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, CapsLockLight> CapsLockLights { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> RazerHidKeyboardStartupMappingDevices { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> RazerHidKeyboardMappingLogons { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, LeviathanV2XPreferences> LeviathanV2XAudio { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> MouseSerialsByDeviceKey { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);

    internal void ApplySafeDefaults()
    {
        if (GpuMode is BladeGpuMode mode && !Enum.IsDefined(mode))
        {
            throw new InvalidDataException($"Unsupported GPU mode: {mode}.");
        }

        var analogKeys = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (RazerHidAnalogKeyLastModified is { } entries)
        {
            foreach (var (productId, keyId) in entries)
            {
                if (productId is { Length: 4 } &&
                    productId.All(char.IsAsciiHexDigit) &&
                    keyId is >= 1 and <= byte.MaxValue)
                {
                    analogKeys[productId] = keyId;
                }
            }
        }
        RazerHidAnalogKeyLastModified = analogKeys;

        var frameRates = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (RazerHidChromaFrameRateLimits is { } limits)
        {
            foreach (var (instanceId, framesPerSecond) in limits)
            {
                if (!string.IsNullOrWhiteSpace(instanceId) && framesPerSecond is >= 10 and <= 60)
                    frameRates[instanceId] = framesPerSecond;
            }
        }
        RazerHidChromaFrameRateLimits = frameRates;
        CapsLockLights = ProfileDictionary.Normalize(CapsLockLights);
        RazerHidKeyboardStartupMappingDevices = new(
            (RazerHidKeyboardStartupMappingDevices ?? []).Where(id => !string.IsNullOrWhiteSpace(id)),
            StringComparer.OrdinalIgnoreCase);
        var logons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (instanceId, logon) in RazerHidKeyboardMappingLogons ?? [])
            if (!string.IsNullOrWhiteSpace(instanceId) && !string.IsNullOrWhiteSpace(logon)) logons[instanceId] = logon;
        RazerHidKeyboardMappingLogons = logons;
        LeviathanV2XAudio = ProfileDictionary.Normalize(LeviathanV2XAudio);
        MouseSerialsByDeviceKey = ProfileDictionary.Normalize(MouseSerialsByDeviceKey);
    }

    internal void ApplyLoadDefaults()
    {
        // Loading is forgiving: one unsupported enum value must not wipe every
        // other machine setting. Saving still uses ApplySafeDefaults and rejects it.
        if (GpuMode is BladeGpuMode mode && !Enum.IsDefined(mode))
        {
            GpuMode = null;
        }

        ApplySafeDefaults();
    }
}

public sealed class MachineSettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public MachineSettingsStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? AppDataPaths.Combine("machine-settings.json")
            : Path.GetFullPath(filePath);
    }

    public string FilePath { get; }
    public SettingsLoadStatus LastLoadStatus { get; private set; }
    public string? LastQuarantinedPath { get; private set; }

    public async Task<MachineSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        LastQuarantinedPath = null;
        LastLoadStatus = SettingsLoadStatus.Failed;
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            MachineSettings? settings;
            await using (var stream = new FileStream(
                FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                options: FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                settings = await JsonSerializer.DeserializeAsync<MachineSettings>(
                    stream,
                    SerializerOptions,
                    cancellationToken);
            }
            if (settings is null)
            {
                return QuarantineUnreadable();
            }
            try
            {
                settings.ApplyLoadDefaults();
            }
            catch (InvalidDataException)
            {
                // One unsupported value only resets this document's defaults.
                settings = new MachineSettings();
            }
            LastLoadStatus = SettingsLoadStatus.Loaded;
            return settings;
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            LastLoadStatus = SettingsLoadStatus.Missing;
            return new MachineSettings();
        }
        catch (Exception exception) when (
            exception is JsonException or NotSupportedException)
        {
            return QuarantineUnreadable();
        }
    }

    private MachineSettings QuarantineUnreadable()
    {
        try
        {
            var path = $"{FilePath}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            File.Move(FilePath, path);
            LastQuarantinedPath = path;
            LastLoadStatus = SettingsLoadStatus.Quarantined;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new IOException("The unreadable machine settings could not be moved aside. The existing file is protected.", exception);
        }

        return new MachineSettings();
    }

    public async Task SaveAsync(MachineSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (LastLoadStatus == SettingsLoadStatus.Failed)
            throw new IOException("Machine settings were not loaded. Reload successfully before saving; the existing file is protected.");
        settings.ApplySafeDefaults();
        var directory = Path.GetDirectoryName(FilePath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new ArgumentException("Machine settings path must include a directory.", nameof(FilePath));
        }

        Directory.CreateDirectory(directory);
        var temporaryPath = $"{FilePath}.tmp-{Guid.NewGuid():N}";
        try
        {
            await using (var stream = new FileStream(
                temporaryPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                options: FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await JsonSerializer.SerializeAsync(
                    stream, settings, SerializerOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(FilePath))
            {
                File.Replace(
                    temporaryPath,
                    FilePath,
                    destinationBackupFileName: null,
                    ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporaryPath, FilePath);
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch (IOException)
            {
                // The durable target has already been committed.
            }
        }
    }
}
