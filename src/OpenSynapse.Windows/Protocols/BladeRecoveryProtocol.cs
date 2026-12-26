using System.Globalization;
using System.Text;
using System.Text.Json;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed record BladeRecoveryMarker(
    int Version,
    int OwnerPid,
    string DevicePath,
    string FilterDevicePath,
    DateTimeOffset StartedAtUtc,
    string Hooks = "",
    string MouseHooks = "",
    bool RestoreDeviceMode = true,
    ulong LegacyKeypadIdentity = 0,
    string LegacyMouseMappings = "",
    string LegacyMouseOwnedMappings = "",
    string LegacyMouseHardwareMappings = "");

public static class BladeRecoveryProtocol
{
    public const int CurrentMarkerVersion = 7;
    private const int LegacyMouseMarkerVersion = 6;
    private const int LegacyKeypadMarkerVersion = 5;
    private const int MouseMarkerVersion = 4;
    private const int HookMarkerVersion = 3;
    private const int LegacyMarkerVersion = 2;
    public const int MaximumMarkerBytes = 16 * 1024;
    private const int MaximumHooks = 64;
    private const int MaximumKeyboardHooks = 128;
    private const string BladeDevicePathPrefix = @"\\?\hid#vid_1532&pid_";
    private const string FilterDevicePathPrefix = @"\\?\RZCONTROL#VID_1532&PID_";

    public static BladeRecoveryMarker ParseMarker(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (Encoding.UTF8.GetByteCount(json) > MaximumMarkerBytes)
            throw new ArgumentException("Recovery marker is too large.", nameof(json));

        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow,
                MaxDepth = 8,
            });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new ArgumentException("Recovery marker root must be an object.", nameof(json));

            if (!root.TryGetProperty("version", out var versionElement) ||
                !versionElement.TryGetInt32(out var version) ||
                version is not (LegacyMarkerVersion or HookMarkerVersion or MouseMarkerVersion or LegacyKeypadMarkerVersion or LegacyMouseMarkerVersion or CurrentMarkerVersion))
            {
                throw new ArgumentException("Unsupported recovery marker version.", nameof(json));
            }
            var expected = new HashSet<string>(StringComparer.Ordinal)
                { "version", "ownerPid", "devicePath", "filterDevicePath", "startedAtUtc" };
            if (version >= HookMarkerVersion)
                expected.Add("hooks");
            if (version >= MouseMarkerVersion)
            {
                expected.Add("mouseHooks");
                expected.Add("restoreDeviceMode");
            }
            if (version >= LegacyKeypadMarkerVersion) expected.Add("legacyKeypadIdentity");
            if (version >= LegacyMouseMarkerVersion)
            {
                expected.Add("legacyMouseMappings");
                expected.Add("legacyMouseOwnedMappings");
            }
            if (version >= CurrentMarkerVersion) expected.Add("legacyMouseHardwareMappings");
            foreach (var property in root.EnumerateObject())
            {
                if (!expected.Remove(property.Name))
                    throw new ArgumentException($"Unknown or duplicate recovery marker field: {property.Name}.", nameof(json));
            }
            if (expected.Count != 0)
                throw new ArgumentException("Recovery marker is missing required fields.", nameof(json));

            if (!root.GetProperty("ownerPid").TryGetInt32(out var ownerPid) || ownerPid <= 0)
                throw new ArgumentException("Recovery marker ownerPid must be positive.", nameof(json));
            var hooks = version >= HookMarkerVersion
                ? root.GetProperty("hooks").GetString() is { Length: > 0 } value ? value : string.Empty
                : string.Empty;
            if (version >= HookMarkerVersion && hooks.Length != 0)
                ParseHooks(hooks);
            var mouseHooks = version >= MouseMarkerVersion
                ? root.GetProperty("mouseHooks").GetString() ?? string.Empty
                : string.Empty;
            ParseMouseHooks(mouseHooks);
            var restoreDeviceMode = version < MouseMarkerVersion ||
                root.GetProperty("restoreDeviceMode").GetBoolean();
            var devicePath = root.GetProperty("devicePath").GetString();
            ValidateBladeDevicePath(devicePath);
            var filterDevicePath = root.GetProperty("filterDevicePath").GetString();
            var legacyKeypadIdentity = version >= LegacyKeypadMarkerVersion
                ? root.GetProperty("legacyKeypadIdentity").GetUInt64() : 0;
            var legacyMouseMappings = version >= LegacyMouseMarkerVersion
                ? root.GetProperty("legacyMouseMappings").GetString() ?? string.Empty : string.Empty;
            var legacyMouseOwnedMappings = version >= LegacyMouseMarkerVersion
                ? root.GetProperty("legacyMouseOwnedMappings").GetString() ?? string.Empty : string.Empty;
            var legacyMouseHardwareMappings = version >= CurrentMarkerVersion
                ? root.GetProperty("legacyMouseHardwareMappings").GetString() ?? string.Empty : string.Empty;
            var timestampText = root.GetProperty("startedAtUtc").GetString();
            if (!DateTimeOffset.TryParse(
                    timestampText,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind,
                    out var startedAtUtc) ||
                startedAtUtc.Offset != TimeSpan.Zero)
            {
                throw new ArgumentException("Recovery marker startedAtUtc must be a UTC timestamp.", nameof(json));
            }

            var marker = new BladeRecoveryMarker(version, ownerPid, devicePath!, filterDevicePath!, startedAtUtc,
                hooks, mouseHooks, restoreDeviceMode, legacyKeypadIdentity, legacyMouseMappings, legacyMouseOwnedMappings,
                legacyMouseHardwareMappings);
            ValidateMarker(marker);
            return marker;
        }
        catch (JsonException exception)
        {
            throw new ArgumentException("Recovery marker is not valid JSON.", nameof(json), exception);
        }
        catch (InvalidOperationException exception)
        {
            throw new ArgumentException("Recovery marker field type is invalid.", nameof(json), exception);
        }
    }

    public static string SerializeMarker(BladeRecoveryMarker marker)
    {
        ValidateMarker(marker);
        if (marker.Version < HookMarkerVersion)
        {
            return JsonSerializer.Serialize(new
            {
                version = marker.Version,
                ownerPid = marker.OwnerPid,
                devicePath = marker.DevicePath,
                filterDevicePath = marker.FilterDevicePath,
                startedAtUtc = marker.StartedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            });
        }
        if (marker.Version < MouseMarkerVersion)
        {
            return JsonSerializer.Serialize(new
            {
                version = marker.Version,
                ownerPid = marker.OwnerPid,
                devicePath = marker.DevicePath,
                filterDevicePath = marker.FilterDevicePath,
                startedAtUtc = marker.StartedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                hooks = marker.Hooks,
            });
        }
        if (marker.Version < LegacyKeypadMarkerVersion) return JsonSerializer.Serialize(new
        {
            version = marker.Version,
            ownerPid = marker.OwnerPid,
            devicePath = marker.DevicePath,
            filterDevicePath = marker.FilterDevicePath,
            startedAtUtc = marker.StartedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            hooks = marker.Hooks,
            mouseHooks = marker.MouseHooks,
            restoreDeviceMode = marker.RestoreDeviceMode,
        });
        var fields = new Dictionary<string, object>
        {
            ["version"] = marker.Version,
            ["ownerPid"] = marker.OwnerPid,
            ["devicePath"] = marker.DevicePath,
            ["filterDevicePath"] = marker.FilterDevicePath,
            ["startedAtUtc"] = marker.StartedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ["hooks"] = marker.Hooks,
            ["mouseHooks"] = marker.MouseHooks,
            ["restoreDeviceMode"] = marker.RestoreDeviceMode,
            ["legacyKeypadIdentity"] = marker.LegacyKeypadIdentity,
        };
        if (marker.Version >= LegacyMouseMarkerVersion)
        {
            fields["legacyMouseMappings"] = marker.LegacyMouseMappings;
            fields["legacyMouseOwnedMappings"] = marker.LegacyMouseOwnedMappings;
        }
        if (marker.Version >= CurrentMarkerVersion) fields["legacyMouseHardwareMappings"] = marker.LegacyMouseHardwareMappings;
        return JsonSerializer.Serialize(fields);
    }

    public static bool IsSameSession(BladeRecoveryMarker expected, BladeRecoveryMarker current) =>
        expected == current || expected.LegacyMouseMappings.Length != 0 &&
        (expected with { LegacyMouseOwnedMappings = current.LegacyMouseOwnedMappings }) == current;

    public static string FormatMouseHooks(IReadOnlyList<uint> hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        var value = string.Join(';', hooks.Select(static hook => hook.ToString("X8", CultureInfo.InvariantCulture)));
        ParseMouseHooks(value);
        return value;
    }

    public static IReadOnlyList<uint> ParseMouseHooks(string hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        if (hooks.Length == 0) return [];
        var parts = hooks.Split(';');
        if (parts.Length > MaximumHooks)
            throw new ArgumentException("Recovery mouse hook count is out of range.", nameof(hooks));
        var parsed = new List<uint>(parts.Length);
        foreach (var part in parts)
        {
            if (part.Length != 8 ||
                !uint.TryParse(part, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var buttons) ||
                parsed.Contains(buttons))
                throw new ArgumentException("Recovery mouse hook is invalid.", nameof(hooks));
            _ = RazerFilterInputProtocol.CreateMouseHook(buttons);
            parsed.Add(buttons);
        }
        return parsed;
    }

    public static string FormatHooks(IReadOnlyList<(ushort ScanCode, ushort Flag)> hooks)
    {
        ArgumentNullException.ThrowIfNull(hooks);
        if (hooks.Count is 0 or > MaximumKeyboardHooks)
            throw new ArgumentOutOfRangeException(nameof(hooks), "Recovery hook count is out of range.");
        return string.Join(';', hooks.Select(static hook => $"{hook.ScanCode:X4}:{hook.Flag}"));
    }

    public static IReadOnlyList<(ushort ScanCode, ushort Flag)> ParseHooks(string hooks)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hooks);
        var parts = hooks.Split(';');
        if (parts.Length is 0 or > MaximumKeyboardHooks)
            throw new ArgumentException("Recovery hook count is out of range.", nameof(hooks));
        var parsed = new List<(ushort ScanCode, ushort Flag)>(parts.Length);
        var seen = new HashSet<(ushort ScanCode, ushort Flag)>();
        foreach (var part in parts)
        {
            if (part.Length != 6 || part[4] != ':' ||
                !ushort.TryParse(part.AsSpan(0, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var scanCode) ||
                !byte.TryParse(part.AsSpan(5, 1), NumberStyles.None, CultureInfo.InvariantCulture, out var flag) ||
                flag > 3 ||
                !seen.Add((scanCode, flag)))
            {
                throw new ArgumentException($"Recovery hook '{part}' is invalid.", nameof(hooks));
            }

            parsed.Add((scanCode, flag));
        }

        return parsed;
    }

    public static async Task<BladeRecoveryMarker> ReadMarkerAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        await using var stream = new FileStream(
            Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length is <= 0 or > MaximumMarkerBytes)
            throw new InvalidDataException("Recovery marker length is invalid.");
        using var reader = new StreamReader(stream, Encoding.UTF8, true, 4096, leaveOpen: false);
        return ParseMarker(await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false));
    }

    public static Task WriteMarkerAtomicAsync(
        string path,
        BladeRecoveryMarker marker,
        CancellationToken cancellationToken = default) =>
        WriteMarkerAtomicCoreAsync(path, marker, false, cancellationToken);

    internal static Task ReplaceMarkerAtomicAsync(string path, BladeRecoveryMarker marker,
        CancellationToken cancellationToken) => WriteMarkerAtomicCoreAsync(path, marker, true, cancellationToken);

    private static async Task WriteMarkerAtomicCoreAsync(string path, BladeRecoveryMarker marker,
        bool overwrite, CancellationToken cancellationToken)
    {
        ValidateMarker(marker);
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Recovery marker path has no directory.", nameof(path));
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            var bytes = Encoding.UTF8.GetBytes(SerializeMarker(marker));
            await using (var stream = new FileStream(
                temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                4096, FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }
            // Ownership creation is exclusive; only an owner checked under the marker gate may update its journal.
            File.Move(temporary, fullPath, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    public static string CreateObjectName(string purpose, Guid id)
    {
        if (purpose is not ("RecoveryReady" or "RecoveryShutdown" or "RecoveryKeys") || id == Guid.Empty)
            throw new ArgumentException("Unsupported recovery object purpose or id.");
        return $"Local\\OpenSynapse.{purpose}.{id:D}";
    }

    public static void ValidateObjectName(string name, string purpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var prefix = $"Local\\OpenSynapse.{purpose}.";
        if (purpose is not ("RecoveryReady" or "RecoveryShutdown" or "RecoveryKeys") ||
            !name.StartsWith(prefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(name[prefix.Length..], "D", out var id) || id == Guid.Empty)
        {
            throw new ArgumentException("Recovery object name is outside the current-session namespace.", nameof(name));
        }
    }

    internal static BladeRecoveryMarker RebaseToCurrentEndpoints(
        BladeRecoveryMarker marker,
        string devicePath,
        string filterDevicePath)
    {
        ArgumentNullException.ThrowIfNull(marker);
        if (marker.LegacyKeypadIdentity != 0) return marker;
        if (IsAnalogKeyboard(marker) && filterDevicePath == string.Empty &&
            TryGetProductId(devicePath, BladeDevicePathPrefix, out var pid) &&
            pid == OpenSynapse.Core.Devices.RazerAnalogHostOptions.ProductId)
            return marker with { DevicePath = devicePath };
        if (!TryGetProductId(marker.DevicePath, BladeDevicePathPrefix, out var markerPid) ||
            !TryGetProductId(devicePath, BladeDevicePathPrefix, out var devicePid) ||
            markerPid != devicePid ||
            !TryGetProductId(marker.FilterDevicePath, FilterDevicePathPrefix, out markerPid) ||
            !TryGetProductId(filterDevicePath, FilterDevicePathPrefix, out devicePid) ||
            markerPid != devicePid)
        {
            return marker;
        }

        return marker with
        {
            DevicePath = devicePath,
            FilterDevicePath = filterDevicePath,
        };
    }

    // The 0266 streams depth directly over HID. There is no filter or hook to restore.
    internal static bool IsAnalogKeyboard(BladeRecoveryMarker marker) =>
        marker.Version == CurrentMarkerVersion && marker.RestoreDeviceMode &&
        marker.FilterDevicePath == string.Empty && marker.Hooks.Length == 0 && marker.MouseHooks.Length == 0 &&
        marker.LegacyKeypadIdentity == 0 && marker.LegacyMouseMappings.Length == 0 &&
        marker.LegacyMouseOwnedMappings.Length == 0 && marker.LegacyMouseHardwareMappings.Length == 0 &&
        TryGetProductId(marker.DevicePath, BladeDevicePathPrefix, out var pid) &&
        pid == OpenSynapse.Core.Devices.RazerAnalogHostOptions.ProductId;

    private static void ValidateMarker(BladeRecoveryMarker marker)
    {
        ArgumentNullException.ThrowIfNull(marker);
        if (marker.Version is not (LegacyMarkerVersion or HookMarkerVersion or MouseMarkerVersion or LegacyKeypadMarkerVersion or LegacyMouseMarkerVersion or CurrentMarkerVersion) ||
            marker.OwnerPid <= 0 || marker.StartedAtUtc.Offset != TimeSpan.Zero)
            throw new ArgumentException("Recovery marker values are invalid.", nameof(marker));
        if (marker.Version >= HookMarkerVersion && marker.Hooks.Length != 0)
            ParseHooks(marker.Hooks);
        else if (marker.Hooks.Length != 0)
            throw new ArgumentException("Legacy recovery markers cannot carry hooks.", nameof(marker));
        ParseMouseHooks(marker.MouseHooks);
        if (IsAnalogKeyboard(marker)) return;
        if (marker.Version >= HookMarkerVersion && marker.Hooks.Length == 0 && marker.LegacyMouseMappings.Length == 0 &&
            (marker.MouseHooks.Length == 0 || marker.RestoreDeviceMode))
            throw new ArgumentException("Empty keyboard hooks require a mouse-only recovery session.", nameof(marker));
        if (marker.Version < MouseMarkerVersion &&
            (marker.MouseHooks.Length != 0 || !marker.RestoreDeviceMode))
            throw new ArgumentException("Legacy recovery markers cannot carry mouse or mode options.", nameof(marker));
        ValidateBladeDevicePath(marker.DevicePath);
        if (marker.LegacyMouseOwnedMappings.Length != 0 && marker.LegacyMouseMappings.Length == 0)
            throw new ArgumentException("Legacy mouse ownership requires an original mapping snapshot.", nameof(marker));
        if (marker.LegacyMouseHardwareMappings.Length != 0 &&
            (marker.Version < CurrentMarkerVersion || marker.LegacyMouseMappings.Length == 0))
            throw new ArgumentException("Hardware recovery requires a current legacy mouse snapshot.", nameof(marker));
        if (marker.LegacyMouseMappings.Length != 0)
        {
            if (marker.Version < LegacyMouseMarkerVersion || marker.LegacyKeypadIdentity == 0 ||
                marker.RestoreDeviceMode || marker.Hooks.Length != 0 || marker.MouseHooks.Length != 0 ||
                !TryGetProductId(marker.DevicePath, BladeDevicePathPrefix, out var mousePid) ||
                RazerLegacyMouseMappingCatalog.Find(mousePid) is null ||
                !StringComparer.OrdinalIgnoreCase.Equals(marker.FilterDevicePath,
                    new RazerLegacyKeypadIdentity(marker.LegacyKeypadIdentity, mousePid).Path))
                throw new ArgumentException("Recovery marker legacy mouse identity is invalid.", nameof(marker));
            var protocol = RazerLegacyMouseMappingProtocol.ForProduct(mousePid);
            _ = protocol.DecodeSnapshot(marker.LegacyMouseMappings);
            _ = protocol.DecodeOwnedMappings(marker.LegacyMouseOwnedMappings);
            if (marker.LegacyMouseHardwareMappings.Length != 0)
            {
                var hardware = RazerLegacyMouseHardwareProtocol.DecodeSnapshot(marker.LegacyMouseHardwareMappings);
                if (hardware.ProductId != mousePid || !RazerLegacyMouseHardwareProtocol.IsOrochi(mousePid))
                    throw new ArgumentException("Hardware recovery snapshot belongs to a different mouse.", nameof(marker));
            }
            else if (marker.Version >= CurrentMarkerVersion && RazerLegacyMouseHardwareProtocol.IsOrochi(mousePid))
                throw new ArgumentException("Orochi recovery requires its original firmware mappings.", nameof(marker));
            return;
        }
        if (marker.LegacyKeypadIdentity == 0)
            ValidateFilterDevicePath(marker.FilterDevicePath);
        else
        {
            if (marker.Version < LegacyKeypadMarkerVersion || marker.RestoreDeviceMode ||
                !TryGetProductId(marker.DevicePath, BladeDevicePathPrefix, out var productId) ||
                !RazerKeypadInputCatalog.IsLegacy(productId) ||
                (productId != 0x0111 && marker.MouseHooks.Length != 0) ||
                !StringComparer.OrdinalIgnoreCase.Equals(marker.FilterDevicePath,
                    new RazerLegacyKeypadIdentity(marker.LegacyKeypadIdentity, productId).Path))
                throw new ArgumentException("Recovery marker legacy keypad identity is invalid.", nameof(marker));
        }
    }

    internal static RazerLegacyKeypadIdentity GetLegacyKeypadIdentity(BladeRecoveryMarker marker)
    {
        ValidateMarker(marker);
        if (marker.LegacyKeypadIdentity == 0) throw new ArgumentException("No legacy keypad identity.", nameof(marker));
        TryGetProductId(marker.DevicePath, BladeDevicePathPrefix, out var productId);
        return new(marker.LegacyKeypadIdentity, productId);
    }

    private static void ValidateBladeDevicePath(string? devicePath)
    {
        if (!TryGetProductId(devicePath, BladeDevicePathPrefix, out _))
        {
            throw new ArgumentException("Recovery marker devicePath is not a Razer HID path.", nameof(devicePath));
        }
    }

    private static void ValidateFilterDevicePath(string? devicePath)
    {
        if (!TryGetProductId(devicePath, FilterDevicePathPrefix, out _))
        {
            throw new ArgumentException("Recovery marker filterDevicePath is not a Razer filter endpoint.", nameof(devicePath));
        }
    }

    private static bool TryGetProductId(string? devicePath, string prefix, out ushort productId)
    {
        productId = 0;
        return !string.IsNullOrWhiteSpace(devicePath) &&
            devicePath.Length > prefix.Length + 5 &&
            devicePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
            devicePath[prefix.Length + 4] == '&' &&
            ushort.TryParse(
                devicePath.AsSpan(prefix.Length, 4),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out productId);
    }
}
