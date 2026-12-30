using System.IO.Compression;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Core.DevicePacks;

public static class DevicePackArchive
{
    private const string Manifest = "manifest.json";
    private const string Capabilities = "capabilities.json";
    private const string Protocol = "protocol.json";
    internal const int MaxArchiveBytes = 8 * 1024 * 1024;
    private const int MaxJsonBytes = 1024 * 1024;
    private const int MaxExpandedBytes = 32 * 1024 * 1024;
    private const int MaxItems = 128;

    internal static string LocalPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!fullPath.EndsWith(".osdevice", StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(@"\\", StringComparison.Ordinal) || fullPath.AsSpan(Path.GetPathRoot(fullPath)!.Length).Contains(':'))
            throw new InvalidDataException("archive: local-osdevice-required");
        return fullPath;
    }

    public static DevicePack Read(string path)
    {
        var fullPath = LocalPath(path);
        using var file = File.OpenRead(fullPath);
        if (file.Length is < 1 or > MaxArchiveBytes) throw new InvalidDataException("archive: size");
        var bytes = new byte[file.Length];
        file.ReadExactly(bytes);
        return Parse(bytes) with { Archive = bytes };
    }

    internal static DevicePack Parse(byte[] bytes)
    {
        if (bytes.Length is < 1 or > MaxArchiveBytes) throw new InvalidDataException("archive: size");
        try { return ParseZip(bytes); }
        catch (PackFormatException error) { throw new InvalidDataException(error.Message); }
        catch (Exception error) when (error is InvalidDataException or IOException or NotSupportedException or ArgumentException)
        {
            throw new InvalidDataException("archive: malformed-zip");
        }
        catch (InvalidOperationException)
        {
            // Invalid UTF-8 and lone surrogate escapes can fail when JSON strings are materialized.
            throw new InvalidDataException("archive: invalid-text");
        }
    }

    private static DevicePack ParseZip(byte[] bytes)
    {
        using var source = new MemoryStream(bytes, writable: false);
        using var zip = new ZipArchive(source, ZipArchiveMode.Read);
        if (zip.Entries.Count > MaxItems) throw new PackFormatException("archive: entry-count");
        var files = new Dictionary<string, PackJson>(StringComparer.Ordinal);
        var images = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var remaining = MaxExpandedBytes;
        foreach (var entry in zip.Entries)
        {
            var name = entry.FullName;
            var image = PackPresentation.IsPngPath(name);
            if (name is not (Manifest or Capabilities or Protocol or "assets.json" or "layout.json" or "lighting.json") &&
                !image && !PackPresentation.IsLocalePath(name) && !PackFixture.IsPath(name) ||
                ((entry.ExternalAttributes >> 16) & 0xf000) is not (0 or 0x8000) ||
                ((FileAttributes)entry.ExternalAttributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                throw new PackFormatException("archive: unsupported-entry");
            if (!names.Add(name)) throw new PackFormatException($"{name}: duplicate");
            if (entry.Length < 1 || entry.Length > remaining || entry.Length > (image ? 4 * MaxJsonBytes : MaxJsonBytes))
                throw new PackFormatException($"{name}: size");
            using var stream = entry.Open();
            var data = new byte[entry.Length];
            var read = stream.ReadAtLeast(data, data.Length, throwOnEndOfStream: false);
            if (read != data.Length || stream.ReadByte() != -1) throw new PackFormatException($"{name}: length");
            remaining -= read;
            if (image) images.Add(name, data);
            else files.Add(name, PackJson.Read(name, data));
        }
        if (!files.TryGetValue(Manifest, out var manifest)) throw new PackFormatException($"{Manifest}: required");
        if (!files.TryGetValue(Capabilities, out var capabilities)) throw new PackFormatException($"{Capabilities}: required");
        var pack = ParseDefinition(manifest, capabilities, files.TryGetValue(Protocol, out var protocol) ? protocol : null);
        var vectors = files.Where(entry => PackFixture.IsPath(entry.Key)).OrderBy(entry => entry.Key, StringComparer.Ordinal).ToArray();
        if (vectors.Length > 32) throw new PackFormatException("fixtures: count");
        if (pack.Keyboard is not null && files.ContainsKey("lighting.json")) throw files["lighting.json"].Error("offline-keyboard");
        var fields = PackFixture.Fields(capabilities);
        if (files.TryGetValue("lighting.json", out var light))
            foreach (var (key, value) in PackFixture.Fields(light)) fields.Add(key, value);
        if (files.ContainsKey(Protocol)) foreach (var (key, value) in PackFixture.Fields(protocol)) fields.Add(key, value);
        return pack with
        {
            Presentation = PackPresentation.Read(files, images, pack.Matches.Count), Template = fields,
            Views = files.TryGetValue("layout.json", out var layout) ? PackView.Read(layout) : [],
            Lighting = files.ContainsKey("lighting.json") ? PackLighting.Read(light) : null,
            Fixtures = Array.AsReadOnly(vectors.Select(v => PackFixture.Verify(v.Value, pack)).ToArray()),
        };
    }

    private static DevicePack ParseDefinition(PackJson manifest, PackJson capabilities, PackJson? offline)
    {
        manifest.Object("schemaVersion", "id", "version", "name", "category", "protocol", "match");
        manifest["schemaVersion"].Integer(1, 1);
        var keyboard = manifest["category"].Text() == "keyboard";
        if (!keyboard) manifest["category"].Require("mouse");
        var versionText = manifest["version"].Text();
        if (!Version.TryParse(versionText, out var version) || version.Build < 0 || version.Revision >= 0 ||
            version.ToString() != versionText) throw manifest["version"].Error("expected-x.y.z");
        var protocol = manifest["protocol"].Object("id", "major");
        var protocolId = protocol["id"].Identifier();
        var major = protocol["major"].Integer(1, ushort.MaxValue);
        var matches = manifest["match"].Array(1, 32).Select(ParseMatch).ToArray();
        if (matches.Distinct().Count() != matches.Length || matches.Any(m => m.Transport != matches[0].Transport))
            throw manifest["match"].Error("duplicate-or-mixed-transport");
        if (offline is { } declared && declared.Element.ValueKind == System.Text.Json.JsonValueKind.Object && declared.Has("schema"))
        {
            declared.Object("schema", "id", "major", "operations")["schema"].Require("hid-report-v1");
            declared["id"].Require(protocolId);
            declared["major"].Integer(major, major);
            if (major != 1) throw declared["major"].Error("unsupported-version");
            if (keyboard) capabilities.Object(CapabilityIds.BatteryGet);
            else capabilities.Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
                CapabilityIds.DpiStagesGet, CapabilityIds.DpiStagesSet, CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
            var declaredCaps = ParseCapabilities(capabilities, allowOfflineDpiEncoder: true, fixture: false);
            if (declaredCaps.Battery && declaredCaps.BatteryUnit != PackBatteryUnit.Percent)
                throw capabilities[CapabilityIds.BatteryGet]["unit"].Error("unsupported-value");
            var reader = DeclarativeHidProtocol.Parse(declared["operations"], declaredCaps);
            var pack = new DevicePack(manifest["id"].Identifier(), manifest["name"].Text(), version, protocolId, major,
                Array.AsReadOnly(matches), declaredCaps, keyboard ? null : reader);
            return keyboard ? pack with { Keyboard = reader } : pack;
        }
        if (keyboard)
        {
            if (offline is not { } spec || matches[0].Transport != "fixture" || major != 1)
                throw protocol.Error("offline-keyboard-required");
            IOfflineKeyboardProtocol reader = protocolId switch
            {
                "asus.rog-keyboard" => AsusKeyboardProtocol.Parse(spec, capabilities),
                "qmk.via" => ViaKeyboardProtocol.Parse(spec, capabilities),
                "compx.power" or "mchose.keyboard-power" => ReceiverPowerProtocol.Parse(spec, protocolId, major, capabilities),
                _ => throw protocol.Error("unsupported-keyboard"),
            };
            spec["id"].Require(protocolId);
            spec["major"].Integer(1, 1);
            return new(manifest["id"].Identifier(), manifest["name"].Text(), version, protocolId, major,
                Array.AsReadOnly(matches), new(capabilities.Has(CapabilityIds.BatteryGet) ? PackBatteryUnit.Percent : PackBatteryUnit.None,
                    null, PackStageSwitch.None, false, [])) { Keyboard = reader };
        }
        var declarations = ParseCapabilities(capabilities, offline.HasValue && protocolId == "logitech.hidpp",
            offline is null && protocolId == "fixture.mouse" && matches[0].Model is "xy" or "dual" or "ack");
        IOfflineMouseProtocol? codec = offline is not { } definition ? null : protocolId switch
        {
            "compx.power" => ReceiverPowerProtocol.Parse(definition, protocolId, major, capabilities),
            "mchose.l7" => MchoseMouseProtocol.Parse(definition, protocolId, major, declarations, "inverted-feature"),
            "mchose.g3" => MchoseMouseProtocol.Parse(definition, protocolId, major, declarations, "interrupt"),
            "asus.rog-xy" or "asus.rog-scalar" => AsusRogProtocol.Parse(definition, protocolId, major, declarations),
            "logitech.hidpp" => LogitechHidPlusProtocol.Parse(definition, major, declarations),
            _ => OfflineBatteryProtocol.Parse(definition, protocolId, major, declarations),
        };
        return new(manifest["id"].Identifier(), manifest["name"].Text(), version, protocolId, major,
            Array.AsReadOnly(matches), declarations, codec);
    }

    private static PackMatch ParseMatch(PackJson match)
    {
        match.Object("transport", "model", "vid", "pid", "usagePage", "usage", "featureReportLength", "reportId", "interfaceNumber");
        var transport = match["transport"].Text();
        if (transport == "fixture")
        {
            match.Object("transport", "model");
            return new(transport, match["model"].Identifier());
        }
        if (transport != "usb-hid" || match.Has("model")) throw match.Error("unsupported-transport");
        return new(transport, null, match["vid"].HexId(), match["pid"].HexId(), match["usagePage"].HexId(),
            match["usage"].HexId(), (ushort)match["featureReportLength"].Integer(1, ushort.MaxValue),
            match["reportId"].Byte(), match.Has("interfaceNumber") ? match["interfaceNumber"].Byte() : null);
    }

    private static PackDpiLimits ParseLimits(PackJson dpi)
    {
        var min = dpi["minDpi"].Integer(1, ushort.MaxValue);
        var max = dpi["maxDpi"].Integer(min, ushort.MaxValue);
        var step = dpi["stepDpi"].Integer(1, ushort.MaxValue);
        if ((max - min) % step != 0) throw dpi["stepDpi"].Error("misaligned-range");
        return new(min, max, step, dpi["independentAxes"].Boolean());
    }

    private static PackCapabilities ParseCapabilities(PackJson capabilities, bool allowOfflineDpiEncoder, bool fixture)
    {
        capabilities.Object(CapabilityIds.BatteryGet, CapabilityIds.CurrentDpiGet, CapabilityIds.CurrentDpiSet,
            CapabilityIds.DpiStagesGet, CapabilityIds.DpiStagesSet, CapabilityIds.PollingRateGet, CapabilityIds.PollingRateSet);
        var encodeDpi = capabilities.Has(CapabilityIds.CurrentDpiSet);
        PackDpiLimits? writeOnly = null;
        var temporary = false;
        if (encodeDpi)
        {
            var set = capabilities[CapabilityIds.CurrentDpiSet];
            if (fixture)
            {
                if (capabilities.Has(CapabilityIds.CurrentDpiGet)) set.Object("verify", "persistence")["verify"].Require("readback");
                else
                {
                    set.Object("verify", "persistence", "minDpi", "maxDpi", "stepDpi", "independentAxes")["verify"].Require("ack");
                    writeOnly = ParseLimits(set);
                }
                temporary = set["persistence"].Text() switch
                {
                    "volatile" => true, "device" => false, _ => throw set["persistence"].Error("unsupported-value"),
                };
            }
            else
            {
                if (!allowOfflineDpiEncoder) throw set.Error("unknown-field");
                if (!capabilities.Has(CapabilityIds.CurrentDpiGet)) throw set.Error("current-dpi.get required");
                set.Object("verify")["verify"].Require("readback");
            }
        }
        var battery = PackBatteryUnit.None;
        if (capabilities.Has(CapabilityIds.BatteryGet))
        {
            var unit = capabilities[CapabilityIds.BatteryGet].Object("unit")["unit"];
            battery = unit.Text() switch
            {
                "percent" => PackBatteryUnit.Percent,
                "level" => PackBatteryUnit.Level,
                _ => throw unit.Error("unsupported-value"),
            };
        }
        var current = capabilities.Has(CapabilityIds.CurrentDpiGet)
            ? ParseLimits(capabilities[CapabilityIds.CurrentDpiGet].Object("minDpi", "maxDpi", "stepDpi", "independentAxes")) : null;
        PackDpiRange? range = null;
        if (capabilities.Has(CapabilityIds.DpiStagesGet))
        {
            var stages = capabilities[CapabilityIds.DpiStagesGet].Object(
                "minCount", "maxCount", "minDpi", "maxDpi", "stepDpi", "independentAxes");
            var minCount = stages["minCount"].Integer(1, 16);
            var dpi = ParseLimits(stages);
            range = new(minCount, stages["maxCount"].Integer(minCount, 16), dpi.MinDpi, dpi.MaxDpi, dpi.StepDpi, dpi.IndependentAxes);
        }
        var method = PackStageSwitch.None;
        if (capabilities.Has(CapabilityIds.DpiStagesSet))
        {
            var set = capabilities[CapabilityIds.DpiStagesSet].Object("switchMethod", "verify", "persistence");
            if (range is null) throw set.Error("dpi-stages.get required");
            method = set["switchMethod"].Text() switch
            {
                "writeTable" => PackStageSwitch.WriteTable,
                "dedicatedCommand" => PackStageSwitch.DedicatedCommand,
                "tableThenCurrent" when fixture && encodeDpi && current is not null => PackStageSwitch.TableThenCurrent,
                _ => throw set["switchMethod"].Error("unsupported-value"),
            };
            set["verify"].Require("readback");
            set["persistence"].Require("device");
        }
        var polling = capabilities.Has(CapabilityIds.PollingRateGet);
        if (polling) capabilities[CapabilityIds.PollingRateGet].Object("unit")["unit"].Require("Hz");
        int[] rates = [];
        if (capabilities.Has(CapabilityIds.PollingRateSet))
        {
            var set = capabilities[CapabilityIds.PollingRateSet].Object("values", "verify");
            if (!polling) throw set.Error("polling-rate.get required");
            set["verify"].Require("readback");
            rates = set["values"].Array(1, 16).Select(rate => rate.Integer(1, 8000)).ToArray();
            if (rates.Distinct().Count() != rates.Length) throw set["values"].Error("duplicate");
        }
        if (battery == PackBatteryUnit.None && current is null && range is null && !polling) throw capabilities.Error("empty");
        return new(battery, range, method, polling, Array.AsReadOnly(rates), current)
        {
            EncodeCurrentDpi = encodeDpi, WriteDpi = fixture && encodeDpi ? writeOnly ?? current : null, VolatileDpi = temporary,
        };
    }
}
