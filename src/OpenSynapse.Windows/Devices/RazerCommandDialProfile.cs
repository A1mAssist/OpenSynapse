using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

[Flags]
public enum RazerCommandDialModifiers
{
    None = 0,
    Control = 1,
    Shift = 2,
    Alt = 4,
    Windows = 8,
    All = Control | Shift | Alt | Windows,
}

public enum RazerCommandDialActionKind
{
    Disabled = 0,
    Keyboard = 1,
    MouseButton = 2,
    Media = 3,
    Macro = 4,
}

public enum RazerCommandDialMouseButton
{
    Left = 1,
    Right = 2,
    Middle = 3,
    Back = 4,
    Forward = 5,
}

public enum RazerCommandDialMediaKey
{
    Mute = 0,
    VolumeDown = 1,
    VolumeUp = 2,
    PlayPause = 3,
    NextTrack = 4,
    PreviousTrack = 5,
}

/// <summary>
/// One host action bound to a custom Command Dial rotation direction.
/// Only 028D's custom modes use this model; built-in firmware modes never do.
/// </summary>
public sealed record RazerCommandDialAction
{
    public RazerCommandDialActionKind Kind { get; init; } = RazerCommandDialActionKind.Disabled;
    public int VirtualKey { get; init; }
    public bool Extended { get; init; }
    public RazerCommandDialModifiers Modifiers { get; init; }
    public RazerCommandDialMouseButton MouseButton { get; init; } = RazerCommandDialMouseButton.Left;
    public RazerCommandDialMediaKey MediaKey { get; init; } = RazerCommandDialMediaKey.Mute;
    public string? MacroId { get; init; }

    public static RazerCommandDialAction Disabled { get; } = new();
    public static RazerCommandDialAction FromKeyboard(
        int virtualKey, RazerCommandDialModifiers modifiers = RazerCommandDialModifiers.None,
        bool extended = false) =>
        new()
        {
            Kind = RazerCommandDialActionKind.Keyboard,
            VirtualKey = virtualKey,
            Modifiers = modifiers,
            Extended = extended,
        };
    public static RazerCommandDialAction FromMouse(RazerCommandDialMouseButton button) =>
        new() { Kind = RazerCommandDialActionKind.MouseButton, MouseButton = button };
    public static RazerCommandDialAction FromMedia(RazerCommandDialMediaKey key) =>
        new() { Kind = RazerCommandDialActionKind.Media, MediaKey = key };
    public static RazerCommandDialAction FromMacro(string macroId) =>
        new() { Kind = RazerCommandDialActionKind.Macro, MacroId = macroId };
}

/// <summary>
/// One custom mode. The factory stores rotation mappings in the order
/// [ScrollRight, ScrollLeft] = right, left; this model names them explicitly.
/// Custom modes have no firmware modeId and are never projected into OBM rows.
/// </summary>
public sealed record RazerCommandDialCustomMode
{
    public string Uid { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public bool IsEnabled { get; init; } = true;
    public RazerCommandDialAction Left { get; init; } = RazerCommandDialAction.Disabled;
    public RazerCommandDialAction Right { get; init; } = RazerCommandDialAction.Disabled;

    public RazerCommandDialCustomMode Copy() => this with
    {
        Left = Left with { },
        Right = Right with { },
    };
}

public sealed class RazerCommandDialSettings
{
    public int Version { get; set; } = 1;
    public string ActiveModeUid { get; set; } = RazerCommandDialProfile.BuiltInUid(0);
    public List<RazerCommandDialCustomMode> CustomModes { get; set; } = [];

    public RazerCommandDialSettings Clone() => new()
    {
        Version = Version,
        ActiveModeUid = ActiveModeUid,
        CustomModes = CustomModes.Select(mode => mode.Copy()).ToList(),
    };
}

public readonly record struct RazerCommandDialBuiltInMode(
    byte ModeId,
    RazerKnobModeKind Kind,
    bool IsEnabled,
    RazerKnobStage Stage);

public readonly record struct RazerCommandDialHardwareTarget(
    RazerKnobStage Stage,
    byte ModeId,
    bool CustomSelected,
    bool CustomActive);

/// <summary>
/// Persists 028D custom dial modes in DeviceProfileSettings.Extras. OBM rows stay
/// built-in only: a custom mode never has a firmware mode id, and profile replay
/// sends a built-in fallback exactly like the factory bundle does.
/// </summary>
public static class RazerCommandDialProfile
{
    public const ushort SupportedProductId = 0x028D;
    public const string SettingKey = "keyboard.command-dial";
    public const string ValueKind = "command-dial-v1";
    public const int SchemaVersion = 1;
    public const int MaxCustomModes = 8;
    public const int MaxNameLength = 64;
    public const int MaxUidLength = 64;
    public const int MaxMacroIdLength = 128;
    public const string CustomUidPrefix = "custom:";
    public const string BuiltInUidPrefix = "builtin:";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    public static bool Supports(ushort productId) =>
        RazerProductAliases.Canonical(productId) == SupportedProductId;

    public static string BuiltInUid(byte modeId) =>
        BuiltInUidPrefix + modeId.ToString(CultureInfo.InvariantCulture);

    public static bool TryParseBuiltInModeId(string? uid, out byte modeId)
    {
        modeId = 0;
        if (string.IsNullOrWhiteSpace(uid) ||
            !uid.StartsWith(BuiltInUidPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var text = uid[BuiltInUidPrefix.Length..];
        return byte.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out modeId);
    }

    public static string CreateCustomUid() => CustomUidPrefix + Guid.NewGuid().ToString("N")[..12];

    public static RazerCommandDialSettings Defaults(byte fallbackBuiltInModeId = 0)
    {
        var table = RazerKnobProtocol.GetModeTable(SupportedProductId);
        var modeId = table?.Find(fallbackBuiltInModeId) is not null ? fallbackBuiltInModeId : (byte)0;
        return new RazerCommandDialSettings
        {
            ActiveModeUid = BuiltInUid(modeId),
        };
    }

    public static RazerCommandDialCustomMode? FindCustom(
        RazerCommandDialSettings settings, string? uid)
    {
        if (string.IsNullOrWhiteSpace(uid)) return null;
        return settings.CustomModes.FirstOrDefault(mode =>
            string.Equals(mode.Uid, uid, StringComparison.OrdinalIgnoreCase));
    }

    public static bool TryGetActiveCustom(
        RazerCommandDialSettings settings, out RazerCommandDialCustomMode? mode)
    {
        mode = FindCustom(settings, settings.ActiveModeUid);
        return mode is not null;
    }

    public static RazerCommandDialSettings NormalizeAndValidate(
        RazerCommandDialSettings settings, ushort productId = SupportedProductId)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (!Supports(productId))
            throw new NotSupportedException(
                "Custom Command Dial modes are enabled only for BlackWidow V4 Pro (028D).");
        if (settings.Version != SchemaVersion)
            throw new InvalidDataException(
                $"Custom Command Dial schema version {settings.Version} is not supported.");
        if (settings.CustomModes is null)
            throw new InvalidDataException("Custom Command Dial modes are missing.");
        if (settings.CustomModes.Count > MaxCustomModes)
            throw new InvalidDataException(
                $"At most {MaxCustomModes} custom Command Dial modes are supported.");
        var normalized = settings.Clone();
        normalized.ActiveModeUid = (normalized.ActiveModeUid ?? string.Empty).Trim();
        if (normalized.ActiveModeUid.Length == 0)
            throw new InvalidDataException("The active Command Dial mode is empty.");

        var table = RazerKnobProtocol.GetModeTable(SupportedProductId);
        var seenUids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mode in normalized.CustomModes)
        {
            if (mode is null)
                throw new InvalidDataException("Custom Command Dial mode entry is missing.");
            var uid = (mode.Uid ?? string.Empty).Trim();
            if (uid.Length <= CustomUidPrefix.Length || uid.Length > MaxUidLength ||
                !uid.StartsWith(CustomUidPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A custom Command Dial mode has an invalid identifier.");
            if (!seenUids.Add(uid))
                throw new InvalidDataException("Custom Command Dial mode identifiers must be unique.");
            if (uid != mode.Uid)
                throw new InvalidDataException("A custom Command Dial mode identifier has extra whitespace.");
            var name = (mode.Name ?? string.Empty).Trim();
            if (name.Length == 0 || name.Length > MaxNameLength)
                throw new InvalidDataException(
                    $"A custom Command Dial mode name must contain 1 to {MaxNameLength} characters.");
            if (!string.Equals(name, mode.Name, StringComparison.Ordinal))
                throw new InvalidDataException("A custom Command Dial mode name needs trimming.");
            ValidateAction(mode.Left, "left");
            ValidateAction(mode.Right, "right");
        }

        if (TryParseBuiltInModeId(normalized.ActiveModeUid, out var builtInModeId))
        {
            if (table?.Find(builtInModeId) is null)
                throw new InvalidDataException(
                    $"Built-in Command Dial mode {builtInModeId} is not available on this keyboard.");
        }
        else if (FindCustom(normalized, normalized.ActiveModeUid) is null)
        {
            throw new InvalidDataException(
                "The active Command Dial mode does not match a built-in or saved custom mode.");
        }
        return normalized;
    }

    public static bool TryRead(
        DeviceProfileSettings? deviceSettings,
        ushort productId,
        byte fallbackBuiltInModeId,
        out RazerCommandDialSettings? settings,
        out string? error)
        => TryReadExtras(deviceSettings?.Extras, productId, fallbackBuiltInModeId, out settings, out error);

    public static bool TryReadExtras(
        IReadOnlyDictionary<string, DeviceSettingValue>? extras,
        ushort productId,
        byte fallbackBuiltInModeId,
        out RazerCommandDialSettings? settings,
        out string? error)
    {
        settings = null;
        error = null;
        if (!Supports(productId)) return true;
        if (extras is null || !extras.TryGetValue(SettingKey, out var stored) || stored is null)
        {
            var table = RazerKnobProtocol.GetModeTable(SupportedProductId);
            var fallback = table?.Find(fallbackBuiltInModeId) is not null ? fallbackBuiltInModeId : (byte)0;
            settings = Defaults(fallback);
            return true;
        }
        if (!string.Equals(stored.Kind, ValueKind, StringComparison.OrdinalIgnoreCase))
        {
            error = $"Command dial profile kind '{stored.Kind}' is not supported.";
            return false;
        }
        try
        {
            var decoded = JsonSerializer.Deserialize<RazerCommandDialSettings>(
                stored.Value ?? "null", JsonOptions);
            if (decoded is null)
            {
                error = "Saved command dial settings are empty.";
                return false;
            }
            settings = NormalizeAndValidate(decoded, productId);
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or InvalidDataException or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
    }

    public static bool HasStoredSettings(
        IReadOnlyDictionary<string, DeviceSettingValue>? extras) =>
        extras is not null && extras.ContainsKey(SettingKey);

    public static RazerCommandDialSettings Read(
        ProfileDocument document,
        DeviceDescriptor device,
        PowerSourceKind powerSource,
        byte? fallbackBuiltInModeId = null)
    {
        var resolved = ProfileResolver.Resolve(document, device, powerSource);
        var extras = ProfileResolver.ResolveDeviceExtras(
            document, device, document.ActiveProfileName);
        var fallback = fallbackBuiltInModeId ?? (byte)(resolved.Keyboard.KnobMode ?? 0);
        if (!TryReadExtras(extras, device.ProductId, fallback, out var settings, out var error) ||
            settings is null)
            throw new InvalidDataException(error ?? "Custom Command Dial settings are invalid.");
        return settings;
    }

    public static RazerCommandDialSettings Write(
        DeviceProfileSettings deviceSettings,
        RazerCommandDialSettings settings,
        ushort productId = SupportedProductId)
    {
        ArgumentNullException.ThrowIfNull(deviceSettings);
        var normalized = NormalizeAndValidate(settings, productId);
        deviceSettings.Extras ??= new Dictionary<string, DeviceSettingValue>(
            StringComparer.OrdinalIgnoreCase);
        deviceSettings.Extras[SettingKey] = new DeviceSettingValue
        {
            Kind = ValueKind,
            Value = JsonSerializer.Serialize(normalized, JsonOptions),
        };
        return normalized;
    }

    public static DeviceSettingValue? Capture(DeviceProfileSettings? deviceSettings)
    {
        if (deviceSettings?.Extras is null ||
            !deviceSettings.Extras.TryGetValue(SettingKey, out var stored) ||
            stored is null)
            return null;
        return new DeviceSettingValue { Kind = stored.Kind, Value = stored.Value };
    }

    public static void Restore(
        DeviceProfileSettings deviceSettings, DeviceSettingValue? previous)
    {
        ArgumentNullException.ThrowIfNull(deviceSettings);
        if (previous is null)
        {
            deviceSettings.Extras?.Remove(SettingKey);
            return;
        }
        deviceSettings.Extras ??= new Dictionary<string, DeviceSettingValue>(
            StringComparer.OrdinalIgnoreCase);
        deviceSettings.Extras[SettingKey] = new DeviceSettingValue
        {
            Kind = previous.Kind,
            Value = previous.Value,
        };
    }

    public static async Task<bool> SaveAsync(
        ProfileDocument document,
        DeviceDescriptor device,
        PowerSourceKind powerSource,
        RazerCommandDialSettings settings,
        Func<CancellationToken, Task<bool>> save,
        CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(save);
        var normalized = NormalizeAndValidate(settings, device.ProductId);
        _ = ProfileResolver.Resolve(document, device, powerSource);
        if (!document.Profiles.TryGetValue(document.ActiveProfileName, out var profile) ||
            profile is null)
            throw new KeyNotFoundException(
                $"Profile '{document.ActiveProfileName}' does not exist.");
        var key = ProfileResolver.GetDeviceKey(device);
        var existed = profile.Devices.TryGetValue(key, out var deviceSettings);
        deviceSettings ??= new DeviceProfileSettings();
        var previous = Capture(deviceSettings);
        _ = Write(deviceSettings, normalized, device.ProductId);
        if (!existed) profile.Devices[key] = deviceSettings;
        var saved = false;
        try
        {
            saved = await save(token).ConfigureAwait(false);
            return saved;
        }
        finally
        {
            if (!saved)
            {
                if (previous is null) deviceSettings.Extras?.Remove(SettingKey);
                else Restore(deviceSettings, previous);
                if (!existed) profile.Devices.Remove(key);
            }
        }
    }

    public static IReadOnlyList<RazerCommandDialBuiltInMode> GetBuiltInModes(
        RazerKnobModeTable table, IReadOnlyList<RazerKnobStage>? stages)
    {
        ArgumentNullException.ThrowIfNull(table);
        stages ??= [];
        var result = new List<RazerCommandDialBuiltInMode>(table.Modes.Count);
        foreach (var definition in table.Modes)
        {
            RazerKnobStage? stage = null;
            foreach (var row in stages.OrderBy(row => row.Stage))
            {
                if (row.ModeId == definition.ModeId)
                {
                    stage = row;
                    break;
                }
            }
            var present = stage is { } value;
            result.Add(new RazerCommandDialBuiltInMode(
                definition.ModeId,
                definition.Kind,
                present && stage!.Value.Disabled == 0,
                present ? stage!.Value : new RazerKnobStage(1, 0, definition.ModeId, 0, 0, 0)));
        }
        return result;
    }

    /// <summary>
    /// Resolves the hardware knob row for an active software profile mode.
    /// A custom mode never becomes a firmware modeId: hardware receives the first
    /// enabled built-in stage, or mode 0 when no default mode is enabled.
    /// </summary>
    public static RazerCommandDialHardwareTarget ResolveHardwareTarget(
        RazerKnobConfiguration configuration,
        RazerKnobModeTable table,
        RazerCommandDialSettings settings,
        RazerKnobStage currentStage)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(settings);
        var stages = configuration.Stages;
        if (TryParseBuiltInModeId(settings.ActiveModeUid, out var builtInModeId))
        {
            if (table.Find(builtInModeId) is null)
                throw new InvalidDataException(
                    $"Built-in Command Dial mode {builtInModeId} is not available.");
            var stage = stages
                .Where(row => row.ModeId == builtInModeId && row.Disabled == 0)
                .OrderBy(row => row.Stage)
                .Select(row => (RazerKnobStage?)row)
                .FirstOrDefault()
                ?? stages
                    .Where(row => row.ModeId == builtInModeId)
                    .OrderBy(row => row.Stage)
                    .Select(row => (RazerKnobStage?)row)
                    .FirstOrDefault()
                ?? (currentStage with { ModeId = builtInModeId });
            stage = stage with { Disabled = 0 };
            return new RazerCommandDialHardwareTarget(stage, builtInModeId, false, false);
        }

        var custom = FindCustom(settings, settings.ActiveModeUid)
            ?? throw new InvalidDataException(
                "The active Command Dial mode does not match a saved custom mode.");
        RazerKnobStage fallback = stages
            .Where(row => row.Disabled == 0 && table.Find(row.ModeId) is not null)
            .OrderBy(row => row.Stage)
            .FirstOrDefault();
        if (stages.Count == 0 || table.Find(fallback.ModeId) is null)
            fallback = stages.FirstOrDefault(row => row.ModeId == 0);
        if (table.Find(fallback.ModeId) is null)
            fallback = new RazerKnobStage(0, 0, 0, 0, 0, 0);
        fallback = fallback with { Disabled = 0 };
        return new RazerCommandDialHardwareTarget(
            fallback, fallback.ModeId, true, custom.IsEnabled);
    }

    public static string CycleActiveMode(
        RazerCommandDialSettings settings,
        RazerKnobModeTable table,
        IReadOnlyList<RazerKnobStage> stages,
        bool previous)
    {
        var enabled = new List<string>();
        foreach (var builtIn in GetBuiltInModes(table, stages))
        {
            if (builtIn.IsEnabled) enabled.Add(BuiltInUid(builtIn.ModeId));
        }
        foreach (var mode in settings.CustomModes)
        {
            if (mode.IsEnabled) enabled.Add(mode.Uid);
        }
        if (enabled.Count == 0) return settings.ActiveModeUid;
        var index = enabled.FindIndex(uid =>
            string.Equals(uid, settings.ActiveModeUid, StringComparison.OrdinalIgnoreCase));
        var next = index < 0
            ? (previous ? enabled.Count - 1 : 0)
            : (previous
                ? (index - 1 + enabled.Count) % enabled.Count
                : (index + 1) % enabled.Count);
        return enabled[next];
    }

    private static void ValidateAction(RazerCommandDialAction? action, string direction)
    {
        if (action is null)
            throw new InvalidDataException(
                $"The Command Dial {direction} action is missing.");
        if (!Enum.IsDefined(action.Kind))
            throw new InvalidDataException(
                $"The Command Dial {direction} action kind is not supported.");
        switch (action.Kind)
        {
            case RazerCommandDialActionKind.Disabled:
                return;
            case RazerCommandDialActionKind.Keyboard:
                if (action.VirtualKey is < 0x08 or > 0xFE)
                    throw new InvalidDataException(
                        $"The Command Dial {direction} keyboard key is outside the valid range.");
                if ((action.Modifiers & ~RazerCommandDialModifiers.All) != 0)
                    throw new InvalidDataException(
                        $"The Command Dial {direction} modifiers are not supported.");
                return;
            case RazerCommandDialActionKind.MouseButton:
                if (!Enum.IsDefined(action.MouseButton) ||
                    action.MouseButton is < RazerCommandDialMouseButton.Left or
                        > RazerCommandDialMouseButton.Forward)
                    throw new InvalidDataException(
                        $"The Command Dial {direction} mouse button is not supported.");
                return;
            case RazerCommandDialActionKind.Media:
                if (!Enum.IsDefined(action.MediaKey))
                    throw new InvalidDataException(
                        $"The Command Dial {direction} media key is not supported.");
                return;
            case RazerCommandDialActionKind.Macro:
                var macroId = (action.MacroId ?? string.Empty).Trim();
                if (macroId.Length == 0 || macroId.Length > MaxMacroIdLength)
                    throw new InvalidDataException(
                        $"The Command Dial {direction} macro binding is invalid.");
                if (!string.Equals(macroId, action.MacroId, StringComparison.Ordinal))
                    throw new InvalidDataException(
                        $"The Command Dial {direction} macro id needs trimming.");
                return;
        }
    }
}
