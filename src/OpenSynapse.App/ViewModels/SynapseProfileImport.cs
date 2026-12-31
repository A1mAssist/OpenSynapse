using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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

    internal static SynapseProfileImport Read(string[] paths, RazerHidDeviceConnection[] devices,
        RazerKeyboardConnection[] keyboards, CancellationToken token)
    {
        if (paths.Length > 32) throw new InvalidDataException(AppStrings.Text("SynapseImportLimit"));
        var result = new SynapseProfileImport();
        var remaining = 128;
        foreach (var path in paths)
        {
            token.ThrowIfCancellationRequested();
            var file = Path.GetFileName(path);
            try
            {
                using var stream = File.OpenRead(path);
                if (stream.Length > 8 * 1024 * 1024) throw new InvalidDataException(AppStrings.Text("SynapseImportLimit"));
                using var json = JsonDocument.Parse(stream, new() { AllowDuplicateProperties = false });
                var root = json.RootElement;
                var profiles = Field(root, "profiles");
                if (profiles.ValueKind != JsonValueKind.Array || profiles.GetArrayLength() == 0 ||
                    Number(root, "productId") is not int product || product is <= 0 or > ushort.MaxValue ||
                    Text(root, "category") is not ("MOUSE" or "KEYBOARD"))
                {
                    result.Skipped.Add(file);
                    continue;
                }
                remaining -= profiles.GetArrayLength();
                if (remaining < 0) throw new InvalidDataException(AppStrings.Text("SynapseImportLimit"));
                var pid = RazerProductAliases.Canonical((ushort)product);
                var category = Text(root, "category") == "MOUSE" ? DeviceCategory.Mouse : DeviceCategory.Keyboard;
                var matches = devices.Where(d => d.Definition.Category == category && !d.IsDisconnected &&
                    RazerProductAliases.Canonical(d.Definition.ProductId) == pid).ToArray();
                var legacy = keyboards.Where(k => category == DeviceCategory.Keyboard &&
                    RazerProductAliases.Canonical(k.ProductId) == pid).ToArray();
                if (matches.Length + legacy.Length != 1 || matches is [{ IsReady: false }])
                {
                    result.Skipped.Add(AppStrings.FormatText("SynapseImportDevice", file, pid.ToString("X4")));
                    continue;
                }
                foreach (var item in profiles.EnumerateArray())
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        if (result.Add(item, matches.SingleOrDefault(), legacy.SingleOrDefault())) continue;
                    }
                    catch (Exception error) when (error is FormatException or JsonException or ArgumentException) { }
                    result.Skipped.Add(file + " · " + (Text(item, "name") is { Length: <= 64 } name ? name : "?"));
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                result.Skipped.Add(file);
            }
        }
        return result;
    }

    private bool Add(JsonElement item, RazerHidDeviceConnection? hid, RazerKeyboardConnection? keyboard)
    {
        if (Text(item, "payload") is not { } encoded || Text(item, "hash") is not { Length: 32 } checksum) return false;
        using var payload = JsonDocument.Parse(Convert.FromBase64String(encoded), new() { AllowDuplicateProperties = false });
        var source = payload.RootElement;
        if (source.ValueKind != JsonValueKind.Object || !MatchesChecksum(source, checksum)) return false;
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
        var title = Text(item, "name") ?? Text(source, "name") ?? "Synapse";
        var name = UniqueName(title, Document.Profiles.Keys);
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
