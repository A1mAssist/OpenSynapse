using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LevelDbManaged;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Cap = OpenSynapse.Windows.Devices.RazerHidBackendCapability;

namespace OpenSynapse.App.ViewModels;

internal sealed class SynapseProfileImport
{
    internal ProfileDocument Document { get; } = new();
    internal Dictionary<string, string> Details { get; } = new();
    internal List<string> Skipped { get; } = [];
    internal bool IsLocal { get; private init; }
    internal string? StoreError { get; private set; }
    private int _remaining = 128;
    private const int MaxBytes = 8 * 1024 * 1024;

    internal static SynapseProfileImport ReadLocal(RazerHidDeviceConnection[] devices,
        RazerKeyboardConnection[] keyboards, CancellationToken token, string? directory = null)
    {
        var result = new SynapseProfileImport { IsLocal = true };
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Razer", "RazerAppEngine", "User Data", "Default", "Local Storage", "leveldb");
        var products = devices.Where(d => !d.IsDisconnected && d.Definition.Category is DeviceCategory.Mouse or DeviceCategory.Keyboard)
            .Select(d => d.Definition.ProductId).Concat(keyboards.Select(k => k.DisplayProductId))
            .SelectMany(id => new[] { RazerProductAliases.Canonical(id), id }).Distinct().ToArray();
        if (products.Length == 0 || !Directory.Exists(directory)) return result;
        token.ThrowIfCancellationRequested();
        try
        {
            // OpenReadOnly materializes the live database, not just the requested keys.
            if (Directory.EnumerateFiles(directory).Where(p => Path.GetExtension(p) is ".ldb" or ".log" or ".sst")
                .Sum(p => new FileInfo(p).Length) > 256L * 1024 * 1024)
                throw new InvalidDataException();
            using var db = LevelDb.OpenReadOnly(directory);
            foreach (var product in products)
            {
                token.ThrowIfCancellationRequested();
                // Chromium DOM storage: exact origin, NUL, Latin-1 key, decimal DeviceInfo.productId.
                var key = Encoding.ASCII.GetBytes($"_https://apps.razer.com\0\u0001synapse_{product}");
                if (db.Get(key) is not { } bytes) continue;
                var label = $"PID {product:X4}";
                try
                {
                    if (bytes.Length is < 2 or > MaxBytes) throw new JsonException();
                    var encoding = bytes[0] switch
                    {
                        0 => new UnicodeEncoding(false, false, true),
                        1 => Encoding.Latin1,
                        _ => throw new JsonException(),
                    };
                    using var json = JsonDocument.Parse(encoding.GetString(bytes, 1, bytes.Length - 1),
                        new() { AllowDuplicateProperties = false });
                    result.AddDevice(json.RootElement, label, devices, keyboards, token, product);
                }
                catch (Exception ex) when (ex is JsonException or DecoderFallbackException)
                {
                    result.Skipped.Add(label);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or LevelDbCorruptionException or InvalidDataException)
        {
            result.StoreError = AppStrings.Text("SynapseImportStoreError");
        }
        return result;
    }

    internal static SynapseProfileImport Read(string[] paths, RazerHidDeviceConnection[] devices,
        RazerKeyboardConnection[] keyboards, CancellationToken token)
    {
        if (paths.Length > 32) throw new InvalidDataException(AppStrings.Text("SynapseImportLimit"));
        var result = new SynapseProfileImport();
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var file = Path.GetFileName(path);
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length > MaxBytes) throw new InvalidDataException(AppStrings.Text("SynapseImportLimit"));
                using var json = JsonDocument.Parse(stream, new() { AllowDuplicateProperties = false });
                result.AddDevice(json.RootElement, file, devices, keyboards, token);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                result.Skipped.Add(file);
            }
        }
        return result;
    }

    private void AddDevice(JsonElement root, string label, RazerHidDeviceConnection[] devices,
        RazerKeyboardConnection[] keyboards, CancellationToken token, ushort? localProduct = null)
    {
        if (Number(root, "productId") is not int product || product is <= 0 or > ushort.MaxValue ||
            Text(root, "category") is not ("MOUSE" or "KEYBOARD") ||
            IsLocal && (product != localProduct || Number(root, "vendorId") != 0x1532))
        {
            Skipped.Add(label);
            return;
        }
        var pid = RazerProductAliases.Canonical((ushort)product);
        var category = Text(root, "category") == "MOUSE" ? DeviceCategory.Mouse : DeviceCategory.Keyboard;
        var matches = devices.Where(d => d.Definition.Category == category && !d.IsDisconnected &&
            RazerProductAliases.Canonical(d.Definition.ProductId) == pid).ToArray();
        var legacy = keyboards.Where(k => category == DeviceCategory.Keyboard &&
            RazerProductAliases.Canonical(k.ProductId) == pid).ToArray();
        if (matches.Length + legacy.Length != 1 || matches is [{ IsReady: false }])
        {
            Skipped.Add(AppStrings.FormatText("SynapseImportDevice", label, pid.ToString("X4")));
            return;
        }
        var hid = matches.SingleOrDefault();
        var keyboard = legacy.SingleOrDefault();
        var profiles = Field(root, "profiles");
        if (IsLocal && Field(root, "profileData") is { ValueKind: JsonValueKind.Object } bySerial)
            profiles = hid?.MouseSerial is { Length: > 0 } serial ? Field(Field(bySerial, serial), "profiles") : default;
        if (profiles.ValueKind != JsonValueKind.Array || profiles.GetArrayLength() == 0)
        {
            Skipped.Add(label);
            return;
        }
        if (profiles.GetArrayLength() > _remaining)
        {
            if (!IsLocal) throw new InvalidDataException(AppStrings.Text("SynapseImportLimit"));
            Skipped.Add(label + " · " + AppStrings.Text("SynapseImportLimit"));
            return;
        }
        _remaining -= profiles.GetArrayLength();
        foreach (var item in profiles.EnumerateArray())
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (IsLocal ? Add(item, null, hid, keyboard) : AddExport(item, hid, keyboard)) continue;
            }
            catch (Exception error) when (error is FormatException or JsonException or ArgumentException) { }
            Skipped.Add(label + " · " + (Text(item, "name") is { Length: <= 64 } name ? name : "?"));
        }
    }

    private bool AddExport(JsonElement item, RazerHidDeviceConnection? hid, RazerKeyboardConnection? keyboard)
    {
        if (Text(item, "payload") is not { } encoded || Text(item, "hash") is not { Length: 32 } checksum) return false;
        using var payload = JsonDocument.Parse(Convert.FromBase64String(encoded), new() { AllowDuplicateProperties = false });
        var source = payload.RootElement;
        if (source.ValueKind != JsonValueKind.Object || !MatchesChecksum(source, checksum)) return false;
        return Add(source, Text(item, "name"), hid, keyboard);
    }

    private bool Add(JsonElement source, string? title, RazerHidDeviceConnection? hid, RazerKeyboardConnection? keyboard)
    {
        var profile = new ProfileDefinition();
        var settings = new DeviceProfileSettings();
        var key = hid is null ? $"1532:{RazerProductAliases.Canonical(keyboard!.ProductId):X4}" :
            ProfileResolver.GetDeviceKey(hid.ToDescriptor());
        var fields = new List<string>();
        var wireless = hid?.DpiTransport is "receiver" or "linked-receiver" ||
            keyboard is not null && RazerProductAliases.IsWirelessAlias(keyboard.DisplayProductId);
        var rate = (wireless ? Number(source, "pollingRateWireless") : null) ?? Number(source, "pollingRate");
        if (rate is > 0 && (hid?.EffectivePollingRates ?? keyboard!.SupportedPollingRates).Contains(rate.Value) &&
            (hid is null || hid.EffectiveCapabilities.Contains(Cap.PollingRateWrite)))
        {
            if (hid?.Definition.Category == DeviceCategory.Mouse) settings.Viper.PollingRateHertz = rate;
            else settings.Keyboard.PollingRateHertz = rate;
            fields.Add($"{rate} Hz");
        }
        if (hid?.Definition.Category == DeviceCategory.Mouse)
        {
            var mouse = hid.PairedDpiKey is null ? settings.Viper : new MouseProfileSettings();
            if (ReadDpi(source, hid, mouse))
            {
                if (hid.PairedDpiKey is { } paired) profile.Devices[paired] = new() { Viper = mouse };
                fields.Add($"{mouse.DpiX} × {mouse.DpiY} DPI" + (mouse.DpiStages is { } table
                    ? $" ({table.ActiveStage}/{table.Stages.Count})" : ""));
            }
        }
        else if (keyboard is not null)
        {
            var game = Field(source, "gamingMode");
            if (RazerKeyboardService.GameModeLedProducts.Contains(keyboard.ProductId) &&
                Number(game, "state") is 0 or 1 && Flag(game, "enableInGame") != true)
            {
                settings.Keyboard.GamingModeEnabled = Number(game, "state") == 1;
                if (RazerKeyboardService.SupportsCustomGameModeOptions(keyboard.ProductId))
                {
                    settings.Keyboard.GameModeDisableAltTab = Flag(game, "isAltTabDisabled");
                    settings.Keyboard.GameModeDisableAltF4 = Flag(game, "isAltF4Disabled");
                }
                fields.Add(AppStrings.Text("ProfileSummary_Item_GamingMode"));
            }
        }
        else if (hid is not null)
        {
            var caps = hid.EffectiveCapabilities;
            if (caps.Contains(Cap.ModTapRead) && caps.Contains(Cap.ModTapWrite) && Flag(source, "modTap") is bool mod)
            {
                settings.Keyboard.ModTapEnabled = mod;
                fields.Add("Mod Tap");
            }
            if (caps.Contains(Cap.AnalogKeyRead) && caps.Contains(Cap.AnalogKeyWrite) &&
                caps.Contains(Cap.OnboardProfileRead) && !AnalogKeyboardLayouts.IsSnapTapOnly(hid.Definition.ProductId) &&
                !RazerAnalogActuationCatalog.IsFirstGeneration(hid.Definition.ProductId) &&
                Flag(source, "continuousRapidTrigger") is bool rapid)
            {
                settings.Keyboard.AnalogKeyEnabled = rapid;
                fields.Add(AppStrings.Text("RazerHidAnalogContinuousRapidTrigger/Text"));
            }
        }
        if (ReadLighting(source, hid, settings)) fields.Add(AppStrings.Text("ProfileSummary_Item_Lighting"));
        if (fields.Count == 0) return false;
        profile.Devices[key] = settings;
        var name = UniqueName(title ?? Text(source, "name") ?? "Synapse", Document.Profiles.Keys);
        Document.Profiles.Add(name, profile);
        Details.Add(name, $"{hid?.DisplayName ?? keyboard!.Name} · {string.Join(" · ", fields)}");
        return true;
    }

    internal static string UniqueName(string title, IEnumerable<string> names)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = string.Concat(title.Trim().Take(64).Select(c => char.IsControl(c) || invalid.Contains(c) ? '_' : c));
        if (clean.Length == 0) clean = "Synapse";
        for (var n = 1; ; n++)
        {
            var suffix = n == 1 ? "" : $" ({n})";
            var length = Math.Min(clean.Length, 64 - suffix.Length);
            if (char.IsHighSurrogate(clean[length - 1])) length--;
            var candidate = clean[..length].TrimEnd() + suffix;
            if (!names.Contains(candidate, StringComparer.OrdinalIgnoreCase)) return candidate;
        }
    }

    private static bool ReadDpi(JsonElement source, RazerHidDeviceConnection hid, MouseProfileSettings mouse)
    {
        var definition = hid.Definition;
        var max = definition.MaximumDpi ?? 45000;
        // The editor's spin increment isn't a wire constraint (e.g. 1250 DPI on Viper V4 Pro).
        bool Valid(int value) => value >= 100 && value <= max;
        var caps = hid.EffectiveCapabilities;
        if (!caps.Contains(Cap.DpiWrite)) return false;
        var table = Field(source, "dpiStages");
        if (table.ValueKind == JsonValueKind.Undefined)
        {
            var dpi = Field(source, "dpi");
            if (Number(dpi, "x") is not int x || Number(dpi, "y") is not int y || !Valid(x) || !Valid(y) ||
                x != y && !definition.SupportsIndependentDpi) return false;
            mouse.DpiX = x;
            mouse.DpiY = y;
            return true;
        }
        var rows = Field(table, "stages");
        if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > 5 ||
            Number(table, "active") is not int index || index < 1 || index > rows.GetArrayLength() ||
            Flag(table, "enable") is not bool enabled) return false;
        var stages = new List<RazerHidDpiStage>();
        byte active = 0;
        foreach (var row in rows.EnumerateArray())
        {
            index--;
            if (Flag(row, "visible") != true) continue;
            if (Number(row, "x") is not int x || Number(row, "y") is not int y || !Valid(x) || !Valid(y) ||
                x != y && !definition.SupportsIndependentDpi) return false;
            stages.Add(new((byte)(stages.Count + 1), x, y));
            if (index == 0) active = (byte)stages.Count;
        }
        if (active == 0) return false;
        var selected = stages[active - 1];
        mouse.DpiX = selected.X;
        mouse.DpiY = selected.Y;
        if (caps.Contains(Cap.DpiStagesRead) && caps.Contains(Cap.DpiStagesWrite))
        {
            var all = new RazerHidDpiStages(active, stages);
            mouse.DpiStages = enabled || stages.Count == 1 ? RazerDpiTable.ToProfile(all, null, true) :
                RazerDpiTable.ToProfile(new(1, [new(1, selected.X, selected.Y)]), all, true);
        }
        return true;
    }

    private static bool ReadLighting(JsonElement source, RazerHidDeviceConnection? hid, DeviceProfileSettings settings)
    {
        var quick = Field(source, "quickEffects");
        var value = Field(quick, "selectedEffectSetting");
        var first = Color("color1");
        var second = Color("color2");
        var effect = Number(quick, "selectedEffectId") switch
        {
            1 when first != null => RazerHidLightingEffect.Static,
            2 when first != null && second != null => RazerHidLightingEffect.BreathingDual,
            3 => RazerHidLightingEffect.Spectrum,
            _ => (RazerHidLightingEffect?)null,
        };
        var brightness = Field(source, "brightness");
        if (hid is null)
        {
            if (Flag(brightness, "isEnabled") == true && Number(brightness, "value") is >= 0 and <= 100)
                settings.Chroma.BrightnessPercent = Number(brightness, "value");
            settings.Chroma.Effect = effect == RazerHidLightingEffect.BreathingDual ? "Breathing" : effect?.ToString();
            settings.Chroma.PrimaryColor = first;
            settings.Chroma.SecondaryColor = second;
            return effect.HasValue || settings.Chroma.BrightnessPercent.HasValue;
        }
        if (effect is null || !hid.LightingZones.TryGetValue(hid.Definition.DefaultLedZone, out var zone) ||
            !zone.CanWriteEffect || !zone.LightingEffects.Contains(effect.Value)) return false;
        settings.Lighting.Effect = effect.Value.ToString();
        if (first != null) settings.Lighting.Parameters["color"] = first;
        if (second != null) settings.Lighting.Parameters["color2"] = second;
        return true;

        string? Color(string key) => Text(value, key) is { Length: 7 } rgb && rgb[0] == '#' &&
            rgb.Skip(1).All(char.IsAsciiHexDigit) ? rgb[1..] : null;
    }

    private static JsonElement Field(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(key, out var value) ? value : default;
    private static string? Text(JsonElement obj, string key) =>
        Field(obj, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static int? Number(JsonElement obj, string key) =>
        Field(obj, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var n) ? n : null;
    private static bool? Flag(JsonElement obj, string key) =>
        Field(obj, key).ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };

    // Synapse 4 checksums sorted JSON, excluding two transient root fields. This is not authentication.
    private static bool MatchesChecksum(JsonElement root, string expected)
    {
        using var output = new MemoryStream();
        using (var writer = new Utf8JsonWriter(output, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(root, writer);
        var json = Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        return Matches(json) || json.Contains('<') && Matches(json.Replace("<", @"\u003C"));

        bool Matches(string value) => Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(value)))
            .Equals(expected, StringComparison.OrdinalIgnoreCase);
        static void Write(JsonElement element, Utf8JsonWriter writer)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                writer.WriteStartObject();
                foreach (var property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (writer.CurrentDepth == 1 && property.Name is "hash" or "gamemode") continue;
                    writer.WritePropertyName(property.Name);
                    Write(property.Value, writer);
                }
                writer.WriteEndObject();
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                writer.WriteStartArray();
                foreach (var child in element.EnumerateArray()) Write(child, writer);
                writer.WriteEndArray();
            }
            else writer.WriteRawValue(element.GetRawText(), skipInputValidation: true);
        }
    }
}
