using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.Displays;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.Core.Profiles;

public sealed class ProfileStore
{
    public const int CurrentVersion = 4;
    private readonly MachineSettingsStore _machineSettings;

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.General)
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        // The performance mode is written by name, so it needs a converter that still
        // reads the name the older builds wrote. It goes first because the converters
        // are tried in order and the generic one would take it.
        Converters =
        {
            new BladePerformanceModeJsonConverter(),
            new JsonStringEnumConverter(),
        },
    };

    public ProfileStore(string? filePath = null, MachineSettingsStore? machineSettings = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? AppDataPaths.Combine("profiles.json")
            : Path.GetFullPath(filePath);
        _machineSettings = machineSettings ?? new MachineSettingsStore(Path.Combine(
            Path.GetDirectoryName(FilePath) ?? AppDataPaths.Root,
            "machine-settings.json"));
    }

    public string FilePath { get; }
    public SettingsLoadStatus LastLoadStatus { get; private set; }

    /// <summary>
    /// Where the last unreadable profile was moved. The app starts on defaults and can
    /// save them without destroying the original file.
    /// </summary>
    public string? LastQuarantinedPath { get; private set; }

    public static Task ExportAsync(
        ProfileDocument document,
        string filePath,
        CancellationToken cancellationToken = default) =>
        new ProfileStore(filePath).SaveAsync(document, cancellationToken);

    public static async Task<ProfileDocument> ImportAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        try
        {
            await using var stream = new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                options: FileOptions.SequentialScan | FileOptions.Asynchronous);
            var document = await JsonSerializer.DeserializeAsync<ProfileDocument>(
                stream,
                SerializerOptions,
                cancellationToken);
            if (document is null)
            {
                throw new InvalidDataException("Profile file is empty.");
            }
            MacroLibrary.ValidateCapacity(document);
            if (!TryUpgrade(document, moveLegacyMachineSettings: false, out _))
            {
                throw new InvalidDataException(
                    $"Profile version {document.Version} is not supported; expected {CurrentVersion}.");
            }

            document.ApplySafeDefaults();
            MacroLibrary.NormalizeOnLoad(document);
            return document;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Profile file contains invalid JSON.", exception);
        }
        catch (NotSupportedException exception)
        {
            throw new InvalidDataException("Profile file contains unsupported data.", exception);
        }
    }

    public async Task<ProfileDocument> LoadAsync(CancellationToken cancellationToken = default)
    {
        LastQuarantinedPath = null;
        LastLoadStatus = SettingsLoadStatus.Failed;
        cancellationToken.ThrowIfCancellationRequested();

        ProfileDocument document;
        try
        {
            ProfileDocument? parsed = null;
            await using (var stream = new FileStream(
                FilePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 4096,
                options: FileOptions.SequentialScan | FileOptions.Asynchronous))
            {
                using var json = await JsonDocument.ParseAsync(
                    stream,
                    cancellationToken: cancellationToken);
                if (json.RootElement.ValueKind is JsonValueKind.Object)
                {
                    // The returned document may retain extension-data elements;
                    // clone the root so they stay valid after this document closes.
                    parsed = ReadDocument(json.RootElement.Clone());
                }
            }

            if (parsed is null)
            {
                return QuarantineUnreadable();
            }
            document = parsed;
            if (document.Version is not (1 or 2 or 3 or CurrentVersion))
            {
                return QuarantineUnreadable();
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            LastLoadStatus = SettingsLoadStatus.Missing;
            return ProfileDocument.CreateDefault();
        }
        catch (JsonException)
        {
            return QuarantineUnreadable();
        }
        catch (NotSupportedException)
        {
            return QuarantineUnreadable();
        }

        var sourceVersion = document.Version;
        MacroLibrary.ValidateCapacity(document);
        document.ApplyLoadDefaults();
        if (!TryUpgrade(document, moveLegacyMachineSettings: true, out var legacyGpuMode))
        {
            return QuarantineUnreadable();
        }

        document.ApplyLoadDefaults();
        MacroLibrary.NormalizeOnLoad(document);
        LastLoadStatus = SettingsLoadStatus.Loaded;
        if (sourceVersion == 3)
        {
            await CompleteV3MigrationAsync(document, legacyGpuMode, cancellationToken);
        }

        return document;
    }

    private static ProfileDocument ReadDocument(JsonElement root)
    {
        var document = new ProfileDocument
        {
            Version = ReadVersion(root),
            ActiveProfileName = ReadString(root, "activeProfileName") ??
                ProfileCatalog.DefaultProfileName,
        };

        if (TryGetProperty(root, "profiles", out var profiles) &&
            profiles.ValueKind is JsonValueKind.Object)
        {
            foreach (var property in profiles.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name))
                {
                    continue;
                }

                // A malformed profile is dropped on its own; the readable
                // profiles in the same file are still returned.
                if (TryRead<ProfileDefinition>(property.Value) is { } profile)
                {
                    document.Profiles[property.Name] = profile;
                }
            }
        }

        if (TryRead<ProfileSettings>(FindProperty(root, "global")) is { } global)
        {
            document.Global = global;
        }
        if (TryGetProperty(root, "devices", out var devices) &&
            devices.ValueKind is JsonValueKind.Object)
        {
            foreach (var property in devices.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name))
                {
                    continue;
                }

                // Drop only the malformed device; the readable entries remain.
                if (TryRead<DeviceProfileSettings>(property.Value) is { } settings)
                {
                    document.Devices[property.Name] = settings;
                }
            }
        }
        if (TryRead<PowerProfileOverrides>(FindProperty(root, "pluggedIn")) is { } pluggedIn)
        {
            document.PluggedIn = pluggedIn;
        }
        if (TryRead<PowerProfileOverrides>(FindProperty(root, "lowPowerAdapter")) is { } lowPower)
        {
            document.LowPowerAdapter = lowPower;
        }
        if (TryRead<PowerProfileOverrides>(FindProperty(root, "onBattery")) is { } onBattery)
        {
            document.OnBattery = onBattery;
        }
        if (TryGetProperty(root, "applicationBindings", out var bindings) &&
            bindings.ValueKind is JsonValueKind.Object)
        {
            foreach (var property in bindings.EnumerateObject())
            {
                if (string.IsNullOrWhiteSpace(property.Name) ||
                    property.Value.ValueKind is not JsonValueKind.String ||
                    property.Value.GetString() is not { } profileName ||
                    string.IsNullOrWhiteSpace(profileName))
                {
                    continue;
                }

                document.ApplicationBindings[property.Name] = profileName;
            }
        }

        if (FindProperty(root, "macroLibrary") is { } macroLibrary &&
            macroLibrary.ValueKind is JsonValueKind.Array)
        {
            foreach (var element in macroLibrary.EnumerateArray())
            {
                if (TryRead<MacroDefinition>(element) is { } macro)
                {
                    document.MacroLibrary.Add(macro);
                }
            }
        }

        return document;
    }

    private static int ReadVersion(JsonElement root)
    {
        if (FindProperty(root, "version") is not { } version)
        {
            // Files written before the version field existed are still readable.
            return CurrentVersion;
        }

        if (version.ValueKind is JsonValueKind.Number &&
            version.TryGetInt32(out var value))
        {
            return value;
        }

        // A present but unreadable version is a version-upgrade failure, not a
        // reason to reinterpret the document as the current schema.
        return -1;
    }

    private static string? ReadString(JsonElement root, string name) =>
        FindProperty(root, name) is { } value &&
        value.ValueKind is JsonValueKind.String
            ? value.GetString()
            : null;

    private static JsonElement? FindProperty(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(property.Name, name))
            {
                return property.Value;
            }
        }

        return null;
    }

    private static bool TryGetProperty(JsonElement root, string name, out JsonElement value)
    {
        if (FindProperty(root, name) is { } found)
        {
            value = found;
            return true;
        }

        value = default;
        return false;
    }

    private static T? TryRead<T>(JsonElement? element)
    {
        if (element is not { } value || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return default;
        }

        try
        {
            return value.Deserialize<T>(SerializerOptions);
        }
        catch (JsonException)
        {
            return default;
        }
        catch (NotSupportedException)
        {
            return default;
        }
    }

    /// <summary>
    /// A profile the loader cannot read is moved aside instead of being silently replaced
    /// by the defaults on the next save. The user keeps the original bytes to inspect or
    /// recover; the app keeps working on a clean document.
    /// </summary>
    private ProfileDocument QuarantineUnreadable()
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
            throw new IOException("The unreadable profile could not be moved aside. The existing file is protected.", exception);
        }

        return ProfileDocument.CreateDefault();
    }

    public async Task SaveAsync(ProfileDocument document, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (LastLoadStatus == SettingsLoadStatus.Failed)
            throw new IOException("Profiles were not loaded. Reload successfully before saving; the existing file is protected.");
        if (document.Version != CurrentVersion)
        {
            throw new ArgumentException($"Profile version must be {CurrentVersion}.", nameof(document));
        }

        MacroLibrary.ValidateCapacity(document);
        document.ApplySafeDefaults();
        MacroLibrary.NormalizeOnSave(document);
        var directory = Path.GetDirectoryName(FilePath);
        if (string.IsNullOrEmpty(directory))
        {
            throw new ArgumentException("Profile path must include a directory.", nameof(FilePath));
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
                await JsonSerializer.SerializeAsync(stream, document, SerializerOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            if (File.Exists(FilePath))
            {
                File.Replace(temporaryPath, FilePath, destinationBackupFileName: null, ignoreMetadataErrors: true);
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
                // The durable target has already been committed; a stale temp is harmless.
            }
        }
    }

    private async Task CompleteV3MigrationAsync(
        ProfileDocument document,
        BladeGpuMode? legacyGpuMode,
        CancellationToken cancellationToken)
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var backupPath = $"{FilePath}.v3-backup-{DateTime.Now:yyyyMMddHHmmss}";
                File.Copy(FilePath, backupPath, overwrite: true);
            }

            if (legacyGpuMode is BladeGpuMode gpuMode)
            {
                var machine = await _machineSettings.LoadAsync(cancellationToken);
                if (machine.GpuMode is null)
                {
                    machine.GpuMode = gpuMode;
                    await _machineSettings.SaveAsync(machine, cancellationToken);
                }
            }

            await SaveAsync(document, cancellationToken);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            // The v3 file is still intact and the migrated document is usable in memory.
        }
    }

    private static bool TryUpgrade(
        ProfileDocument document,
        bool moveLegacyMachineSettings,
        out BladeGpuMode? legacyGpuMode)
    {
        legacyGpuMode = null;
        if (document.Version == CurrentVersion)
        {
            return true;
        }

        if (document.Version is 1 or 2)
        {
            document.Version = CurrentVersion;
            return true;
        }

        if (document.Version == 3)
        {
            foreach (var profile in document.Profiles?.Values ?? Enumerable.Empty<ProfileDefinition>())
            {
                if (profile is null)
                {
                    continue;
                }
                MigrateLegacyLightingZones(profile);
            }
            if (moveLegacyMachineSettings)
            {
                foreach (var profile in document.Profiles?.Values ?? Enumerable.Empty<ProfileDefinition>())
                {
                    if (profile is null)
                    {
                        continue;
                    }
                    var blade = profile.Global?.Blade;
                    if (blade is null)
                    {
                        continue;
                    }
                    if (blade.GpuMode is not BladeGpuMode mode)
                    {
                        continue;
                    }
                    legacyGpuMode ??= mode;
                    blade.GpuMode = null;
                }
            }
            document.Version = CurrentVersion;
            return true;
        }

        return false;
    }

    private static void MigrateLegacyLightingZones(ProfileDefinition profile)
    {
        MergeLegacyRazerHidLighting(profile.PluggedIn);
        MergeLegacyRazerHidLighting(profile.LowPowerAdapter);
        MergeLegacyRazerHidLighting(profile.OnBattery);
        MigratePower(profile.PluggedIn);
        MigratePower(profile.LowPowerAdapter);
        MigratePower(profile.OnBattery);
        if (profile.Devices is not null)
        {
            foreach (var settings in profile.Devices.Values)
            {
                if (settings is null)
                {
                    continue;
                }

                var lighting = settings.Lighting;
                if (lighting is null || lighting.Parameters is null ||
                    !lighting.Parameters.TryGetValue("zone", out var zone) ||
                    string.IsNullOrWhiteSpace(zone))
                {
                    continue;
                }

                settings.LightingZones ??= new Dictionary<string, LightingProfile>(
                    StringComparer.OrdinalIgnoreCase);
                settings.LightingZones.TryAdd(zone, lighting);
                settings.Lighting = new LightingProfile();
            }
        }

        static void MigratePower(PowerProfileOverrides? power)
        {
            if (power?.RazerHidLighting is null)
            {
                return;
            }

            foreach (var (key, lighting) in power.RazerHidLighting.ToArray())
            {
                if (lighting?.Parameters is null ||
                    !lighting.Parameters.TryGetValue("zone", out var zone) ||
                    string.IsNullOrWhiteSpace(zone))
                {
                    continue;
                }

                power.RazerHidLightingZones ??= new Dictionary<string, Dictionary<string, LightingProfile>>(
                    StringComparer.OrdinalIgnoreCase);
                if (!power.RazerHidLightingZones.TryGetValue(key, out var zones))
                {
                    zones = new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase);
                    power.RazerHidLightingZones[key] = zones;
                }
                zones.TryAdd(zone, lighting);
                power.RazerHidLighting.Remove(key);
            }
        }
    }

    private static void MergeLegacyRazerHidLighting(PowerProfileOverrides? power)
    {
        if (power?.LegacyRazerHidLighting is null)
        {
            return;
        }

        power.RazerHidLighting ??= new Dictionary<string, LightingProfile>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in power.LegacyRazerHidLighting)
        {
            if (!string.IsNullOrWhiteSpace(key) && value is not null)
            {
                power.RazerHidLighting.TryAdd(key, value);
            }
        }
        power.LegacyRazerHidLighting = null;
    }
}
