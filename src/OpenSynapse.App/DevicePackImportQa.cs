#if DEBUG
using System.IO.Compression;
using System.Text;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

internal static class DevicePackImportQa
{
    private const string Manifest = """
        {"schemaVersion":1,"id":"org.example.sixstage","version":"1.0.0","name":"Six Stage QA Mouse",
          "category":"mouse","protocol":{"id":"fixture.mouse","major":1},
          "match":[{"transport":"fixture","model":"sixstage"}]}
        """;
    private const string Capabilities = """
        {"battery.get":{"unit":"percent"},
         "dpi-stages.get":{"minCount":1,"maxCount":6,"minDpi":100,"maxDpi":26000,"stepDpi":50,"independentAxes":false},
         "dpi-stages.set":{"switchMethod":"writeTable","verify":"readback","persistence":"device"},
         "polling-rate.get":{"unit":"Hz"},"polling-rate.set":{"values":[125,250,500,1000],"verify":"readback"}}
        """;
    private const string Battery = """{"battery.get":{"unit":"percent"}}""";
    private const string Protocol = """
        {"id":"fixture.battery","major":1,"operations":{"battery.get":{
          "request":{"bytes":[0,1,0,0]},"response":{"length":4,"equals":[{"offset":0,"value":0},{"offset":1,"value":129}],
          "fields":[{"name":"percent","offset":2,"type":"u8","min":0,"max":100},
                    {"name":"charging","offset":3,"type":"u8","values":[0,1]}]}}}}
        """;

    internal static DevicePack ReadSixStage() => Read();

    internal static void Run()
    {
        var pack = ReadSixStage();
        Check(!pack.IsOfflineProtocol && pack.ProtocolMajor == 1 && pack.Version == new Version(1, 0, 0) &&
            pack.Matches is [{ Transport: "fixture", Model: "sixstage" }] &&
            pack.Capabilities is { BatteryUnit: PackBatteryUnit.Percent, Stages.MaxCount: 6, WriteTable: true, PollingRate: true,
                PollingRates: [125, 250, 500, 1000] }, "L1 declarations");
        Reject(() => Read(Manifest.Replace("schemaVersion\":1", "schemaVersion\":2")), "schemaVersion");
        Reject(() => Read(Manifest.Replace("org.example.sixstage", "../outside")), "invalid-id");
        Reject(() => Read(Manifest.Replace("\"mouse\"", "\"keyboard\"")), "offline-keyboard-required");
        Reject(() => Read(Manifest.Replace("\"major\":1", "\"major\":1,\"major\":2")), "invalid-json");
        Reject(() => Read(Manifest.Replace("QA Mouse", @"QA\ud800")), "invalid-text");
        Reject(() => Read(capabilities: null), "capabilities.json");
        Reject(() => Read(capabilities: Capabilities.Replace("stepDpi\":50", "stepDpi\":0")), "stepDpi");
        Reject(() => Read(capabilities: Capabilities.Replace("125,250", "125,125")), "duplicate");
        Reject(() => Read(capabilities: Capabilities.Replace("writeTable", "tableThenCurrent")), "switchMethod");
        Reject(() => Read(capabilities: Capabilities.Replace("dpi-stages.set", "current-dpi.set")), "unknown-field");
        Reject(() => Read(capabilities: Capabilities.Replace("dpi-stages.get", "current-dpi.get")), "current-dpi.get");
        Reject(() => Read(capabilities: Capabilities.Replace("readback", "ack")), "verify");
        Reject(() => Read(capabilities: Battery.Replace("percent", "bytes")), "unit");
        Reject(() => Read(capabilities: new string(' ', 1024 * 1024 + 1)), "size");
        Reject(() => Read(capabilities: new string('[', 25) + new string(']', 25)), "invalid-json");
        Reject(() => Read(extra: zip => zip.CreateEntry("manifest.json")), "duplicate");
        Reject(() => Read(extra: zip => zip.CreateEntry("protocol.json").ExternalAttributes = 0xa000 << 16), "unsupported-entry");
        foreach (var name in new[] { "../outside", "C:/file", "/meta", "manifest.json:stream", "nested.zip", "MANIFEST.JSON" })
            Reject(() => Read(extra: zip => zip.CreateEntry(name)), "unsupported-entry");
        VerifyBatteryCodec();
        VerifyReportTemplates();
        VerifyFeatureFrames();
        VerifySharedFeatureCatalog();
        VerifyProfileRates();
        VerifyInlineSnapshot();
        VerifyIndexedRate();
        VerifySharedPage();
        VerifyPresentation();
        VerifyInstallation();
    }

    private static void VerifyReportTemplates()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "DevicePackQa", "mchose-l7-rf");
        var caps = File.ReadAllText(Path.Combine(folder, "capabilities.json"));
        var spec = File.ReadAllText(Path.Combine(folder, "protocol.json"))
            .Replace("\"id\": \"mchose.l7\"", "\"id\": \"fixture.mouse\"");
        var pack = Read(Manifest, caps, spec, zip =>
            zip.CreateEntryFromFile(Path.Combine(folder, "fixtures", "read.json"), "fixtures/read.json"));
        Check(pack.IsOfflineProtocol && pack.Capabilities.WriteDpi is null && pack.Fixtures is
            [{ State: { PollingRate: 8000, Stages.ActiveStage: 6 } }], "template confused protocol ID with permission");
        Reject(() => Read(Manifest, caps, spec.Replace("mchose.l7", "razer-feature")), "unsupported-template");
        Reject(() => Read(Manifest, caps, spec.Replace("mchose.l7", "qmk.via")), "unsupported-template");
        Reject(() => Read(Manifest, caps, spec.Replace("\"link\":", "\"id\":\"fixture.mouse\",\"link\":")), "unknown-field");
        Reject(() => Read(Manifest, caps, spec.Replace("\"parameters\":", "\"operations\":{},\"parameters\":")), "unknown-field");
        Reject(() => Read(Manifest, caps, spec.Replace("fixture.mouse", "other.id")), "unsupported-value");
    }

    private static void VerifyFeatureFrames()
    {
        const string caps = """{"battery.get":{"unit":"percent"}}""";
        const string spec = """
            {"schema":"hid-report-v1","id":"fixture.mouse","major":1,"definition":{"feature":{
              "frame":{"length":12,"payloadOffset":6,"payloadSizeOffset":2,"checksumOffset":10,
                "checksum":{"start":2},"checksumWithTransaction":{"start":2},"requestFields":[5,2,4,3],
                "commandEcho":[4,3],"requestZeros":[1,11],"statusOffset":1,"successStatuses":[7]},
              "commands":{"a":{"class":10,"id":49,"size":2},"b":{"class":10,"id":50,"size":2}},
              "completedStatus":7,"order":["power"],
              "power":{"level":"a","levelOffset":0,"maximum":100,"charging":"b","chargingOffset":1}}},
              "parameters":{"transaction":34,"reportId":6}}
            """;
        var pack = Read(Manifest, caps, spec, zip =>
        {
            using var file = zip.CreateEntry("fixtures/read.json").Open();
            file.Write("""
                {"steps":[{"request":"060002310A22000000001B00","response":"060702310A224B0000005000"},
                          {"request":"060002320A22000000001800","response":"060702320A22008000009800"}],
                 "expect":{"percent":75,"charging":true}}
                """u8);
        });
        Check(pack.Fixtures[0].State is { BatteryPercent: 75, Charging: true }, "relocated feature envelope");
        Reject(() => Read(Manifest, caps, spec.Replace("5,2,4,3", "1,2,4,3")), "invalid-header");
        Reject(() => Read(Manifest, caps, spec.Replace("[4,3]", "[4]")), "command-required");
        Reject(() => Read(Manifest, caps, spec.Replace("\"size\":2", "\"size\":5")), "integer-range");
        Reject(() => Read(Manifest, caps, spec.Replace("\"level\":\"a\"", "\"level\":\"absent\"")), "invalid-command");
        foreach (var (index, error) in new[] { (5, "echo"), (3, "echo"), (10, "checksum"), (1, "equals"), (0, "equals") })
            Reject(() => pack.OfflineProtocol!.Replay(_ =>
            {
                var frame = Convert.FromHexString("060702310A224B0000005000");
                frame[index] ^= 1;
                return frame;
            }), error);
    }

    private static void VerifySharedFeatureCatalog()
    {
        const string caps = """
            {"current-dpi.get":{"minDpi":100,"maxDpi":6400,"stepDpi":50,"independentAxes":true},
             "current-dpi.set":{"verify":"readback"},
             "dpi-stages.get":{"minCount":1,"maxCount":5,"minDpi":100,"maxDpi":6400,"stepDpi":50,"independentAxes":true},
             "dpi-stages.set":{"switchMethod":"writeTable","persistence":"device","verify":"readback"}}
            """;
        const string spec = """
            {"schema":"hid-report-v1","id":"fixture.mouse","major":1,"template":"feature.xy",
             "parameters":{"transaction":31,"storage":1}}
            """;
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var mouse = catalog.Find(0x1532, 0x0025)!;
        var write = RazerHidMouseProtocol.SetDpi(mouse, 1600, 800, 1).Report;
        var read = RazerHidMouseProtocol.GetDpi(mouse, 1).Report;
        write[2] = read[2] = 31;
        var ack = (byte[])write.Clone();
        ack[1] = 2;
        var reply = RazerFeatureReport.CreateRequest(31, 5, 4, 0x85, [1, 6, 64, 3, 32]);
        reply[1] = 2;
        var pack = Read(Manifest, caps, spec, zip =>
        {
            using var file = zip.CreateEntry("fixtures/write.json").Open();
            file.Write(Encoding.UTF8.GetBytes($$"""
                {"steps":[{"request":"{{Convert.ToHexString(write)}}","response":"{{Convert.ToHexString(ack)}}"},
                          {"request":"{{Convert.ToHexString(read)}}","response":"{{Convert.ToHexString(reply)}}"}],
                 "writeDpi":[1600,800],"expect":true}
                """));
        });
        var codec = (DeclarativeHidProtocol)pack.OfflineProtocol!;
        Check(pack.IsOfflineProtocol && pack.Capabilities.WriteDpi is null &&
            codec.EncodeDpi(_ => throw new InvalidOperationException(), 1600, 800).Single().SequenceEqual(write), "shared XY write");
        var stages = new RazerHidDpiStages(2, [new(1, 400, 450, 0xABCD), new(2, 800, 1000, 0x1234)]);
        var table = RazerHidMouseProtocol.SetDpiStages(catalog.Find(0x1532, 0x00A6)!, stages, 1).Report;
        table[2] = 31;
        var state = codec.Replay(request =>
        {
            if (request[8] == 0x85) return reply;
            var result = (byte[])table.Clone();
            result[1] = 2;
            result[8] = 0x86;
            result[89] = RazerFeatureReport.CalculateCrc(result);
            return result;
        });
        Check(state.CurrentDpi == (1600, 800) && state.Stages is { ActiveStage: 2 } rows &&
            codec.EncodeStage(rows, 2, _ => throw new InvalidOperationException()).Single().SequenceEqual(table), "indexed table lost metadata");
        Reject(() => codec.ReplayDpiWrite(_ => { var busy = (byte[])ack.Clone(); busy[1] = 1; return busy; }, 1600, 800), "equals");
    }

    private static void VerifyProfileRates()
    {
        const string caps = """
            {"polling-rate.get":{"unit":"Hz"},"polling-rate.set":{"values":[1000,4000],"verify":"readback"}}
            """;
        const string spec = """
            {"schema":"hid-report-v1","id":"fixture.mouse","major":1,"template":"feature.xy",
             "parameters":{"transaction":0,"profile":1,"polling":"profile"}}
            """;
        var device = RazerMousePollingPolicy.ForConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00DF)!, 0x00B3);
        var get = RazerHidMouseProtocol.GetPollingRate(device).Report;
        var set = RazerHidMouseProtocol.SetPollingRate(device, 4000).Single().Report;
        var codec = (DeclarativeHidProtocol)Read(Manifest, caps, spec).OfflineProtocol!;
        var read = codec.Replay(frame =>
        {
            Check(frame.SequenceEqual(get), "shared rate query");
            frame[1] = 2;
            frame[6] = 1;
            frame[10] = 2;
            frame[89] = RazerFeatureReport.CalculateCrc(frame);
            return frame;
        });
        Check(read.PollingRate == 4000 && codec.EncodeRate(_ => throw new InvalidOperationException(), 4000)
            .Single().SequenceEqual(set), "shared profile-specific rate");
        Reject(() => Read(Manifest, caps.Replace("4000", "750"), spec), "unsupported-rate");
        Reject(() => Read(Manifest, caps, spec.Replace("\"polling\":\"profile\"", "\"polling\":\"single\"")), "polling-mismatch");
    }

    private static void VerifySharedPage()
    {
        const string caps = """{"dpi-stages.get":{"minCount":1,"maxCount":1,"minDpi":100,"maxDpi":2000,"stepDpi":100,"independentAxes":false},"polling-rate.get":{"unit":"Hz"}}""";
        const string spec = """
            {"schema":"hid-report-v1","id":"fixture.mouse","major":1,
             "definition":{"paged":{"layout":{"type":"u16le","minCount":1,"maxCount":1,"maxSlots":1,"sharedRate":true,"reports":[[6,8]]},
             "headers":{"command":2,"page":1,"read":3,"battery":3},"read":33,"rates":[300,600],"rateMasks":[3]}},
             "parameters":{"length":8,"reportId":6,"operations":{
             "dpi-stages.get":{"profile":{"request":{"bytes":[6,2,33]},"response":{"slot":3,"slots":1,"active":4}},
               "request":{"bytes":[6,3,33]},"response":{"type":"u16le","offset":3,"scale":100,"bias":0}},
             "polling-rate.get":{"request":{"bytes":[6,3,33]},"response":{"offset":5,"mask":3,"values":[300,600]}}}}}
            """;
        var pack = Read(Manifest, caps, spec, zip =>
        {
            using var file = zip.CreateEntry("fixtures/read.json").Open();
            file.Write("""
                {"steps":[{"request":"0602210000000000","response":"0602210001000000"},
                          {"request":"0603210000000000","response":"0603210400010000"},
                          {"request":"0602210000000000","response":"0602210001000000"}],
                 "expect":{"active":1,"stages":[[400,400]],"hz":600}}
                """u8);
        });
        Check(pack.Fixtures[0].State!.PollingRate == 600, "small read-only page with reversed selectors");
        Reject(() => Read(Manifest, caps, spec.Replace("\"command\":2", "\"command\":1")), "overlap");
    }

    private static void VerifyIndexedRate()
    {
        const string caps = """{"polling-rate.get":{"unit":"Hz"}}""";
        const string spec = """
            {"schema":"hid-report-v1","id":"fixture.mouse","major":1,"definition":{"indexed":{
              "frame":{"short":{"bytes":[31],"length":8,"input":{"type":"u16be","offset":4}},
                "long":{"bytes":[32],"length":16,"input":{"type":"u16be","offset":4}},
                "directAddress":254,"receiverSlots":2,"softwareBits":3,"softwareMax":7,"address":2,"index":1,
                "transaction":3,"argument":4,"errorIndex":240,"rootIndex":0,"rootFunction":1,"resolvedIndex":5,"version":7},
              "order":["polling-rate.get"],"polling-rate.get":[{"feature":"AB12","function":2,"argument":7,
                "type":"tick","version":1,"rates":{"offset":6,"mask":15,"values":[{"code":9,"value":750}]}}]}},
             "parameters":{"reportId":31,"deviceIndex":2,"softwareId":1,"operations":{"polling-rate.get":{
                "request":{"feature":"AB12","function":2,"argument":7},"response":{"type":"tick","offset":6}}}}}
            """;
        var device = Read(Manifest, caps, spec, zip =>
        {
            using var file = zip.CreateEntry("fixtures/read.json").Open();
            file.Write("""
                {"steps":[{"request":"1F000209AB120000","response":"1F000209001B0001"},
                          {"request":"1F1B021207000000","response":"1F1B021200000900"}],"expect":{"hz":750}}
                """u8);
        });
        Check(device.Fixtures[0].State!.PollingRate == 750, "independent indexed rate");
        Reject(() => Read(Manifest, caps, spec.Replace("\"softwareId\":1", "\"softwareId\":7")), "transaction-overflow");
    }

    private static void VerifyInlineSnapshot()
    {
        const string caps = """{"polling-rate.get":{"unit":"Hz"}}""";
        const string definition = """
            {"schema":"hid-report-v1","id":"fixture.mouse","major":1,"definition":{"snapshot":{
              "steps":[{"request":{"bytes":[7,17]},"response":{"length":96,"equals":[{"offset":0,"value":9}]}}],
              "polling":{"offset":94,"mask":15,"values":[{"code":3,"value":500},{"code":4,"value":1000}]}}}}
            """;
        DevicePack Load(string json, int hz) => Read(Manifest, caps, json, zip =>
        {
            using var file = zip.CreateEntry("fixtures/state.json").Open();
            var response = "09" + new string('0', 186) + "0304";
            System.Text.Json.JsonSerializer.Serialize(file, new { steps = new[] { new { request = "0711", response } }, expect = new { hz } });
        });
        var first = Load(definition, 500);
        var moved = Load(definition.Replace("94", "95"), 1000);
        Check(first.IsOfflineProtocol && moved.IsOfflineProtocol && first.Fixtures[0].State!.PollingRate == 500 &&
            moved.Fixtures[0].State!.PollingRate == 1000, "inline field offset, no endpoint permission");
        Reject(() => Load(definition.Replace("94", "96"), 500), "integer-range");
        Reject(() => Load(definition.Replace("94", "0"), 500), "overlap");
        Reject(() => Load(definition.Replace("snapshot", "source"), 500), "unknown-field");
    }

    private static void VerifyInstallation()
    {
        Check(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")), "isolated instance required");
        var id = $"qa.mouse.{Guid.NewGuid():N}";
        var manifest = Manifest.Replace("org.example.sixstage", id);
        var first = Read(manifest);
        var next = Read(manifest.Replace("1.0.0", "2.0.0"));
        var store = new DevicePackStore();
        var directory = AppDataPaths.Combine("device-packs");
        var path = Path.Combine(directory, Convert.ToHexString(Encoding.ASCII.GetBytes(id)) + ".pack");
        var corrupt = Path.Combine(directory, $"{Guid.NewGuid():N}.pack");
        InstalledDevicePack Reload() => new DevicePackStore().Load().Single(s => s.Pack.Id == id);
        try
        {
            Check(!store.Install(first).Enabled, "initial installation must be disabled");
            store.SetEnabled(id, true);
            Reject(() => store.Install(first), "newer-version-required");
            Reject(() => store.Install(next with { Version = new(3, 0, 0) }), "preview-mismatch");
            using (File.OpenRead(path))
            {
                try { store.Install(next); throw new InvalidOperationException("overwrote a locked pack"); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
            Check(Reload() is { Enabled: true, Pack.Version.Major: 1 }, "failed replacement changed the active version");
            store.Install(next);
            Check(Reload() is { Enabled: false, Pack.Version.Major: 2, PreviousVersion.Major: 1 }, "upgrade retained permission");
            store.SetEnabled(id, true);
            store.SetEnabled(id, false);
            Check(!Reload().Enabled, "disable");
            store.Rollback(id);
            Check(Reload() is { Enabled: false, Pack.Version.Major: 1, PreviousVersion: null }, "rollback");
            File.WriteAllText(corrupt, """{"Current":null,"Previous":null,"Enabled":true}""");
            Check(store.Load().Any(s => s.Pack.Id == id) && store.LastLoadFailures > 0, "corrupt slot isolation");
            store.Uninstall(id);
            Check(!store.Load().Any(s => s.Pack.Id == id), "uninstall");
            store.Install(Read(manifest.Replace("fixture.mouse", "fixture.battery"), Battery, Protocol));
            Reject(() => store.SetEnabled(id, true), "offline-only");
            Check(!Reload().Enabled, "offline protocol inherited old permissions");
        }
        finally
        {
            File.Delete(corrupt);
            store.Uninstall(id);
        }
    }

    private static void VerifyBatteryCodec()
    {
        var manifest = Manifest.Replace("fixture.mouse", "fixture.battery");
        var pack = Read(manifest, Battery, Protocol);
        var codec = pack.OfflineProtocol!;
        (int?, bool?) Decode(byte[] response)
        {
            var sample = codec.Replay(request => request is [0, 1, 0, 0] ? response : throw new InvalidOperationException("battery request"));
            return (sample.BatteryPercent, sample.Charging);
        }
        var changed = Read(manifest, Battery, Protocol.Replace("[0,1,0,0]", "[0,2,0,0]"));
        Check(changed.ChangesFrom(pack).Single().EndsWith("request.bytes[1]: 1 → 2"), "same-major template diff");
        DevicePack Vector(string request, int percent) => Read(manifest, Battery, Protocol, zip =>
        {
            using var file = zip.CreateEntry("fixtures/sample.json").Open();
            System.Text.Json.JsonSerializer.Serialize(file, new { steps = new[] { new { request, response = "00814901" } },
                expect = new { percent, charging = true } });
        });
        Reject(() => Vector("00020000", 73), "wrong-request");
        Reject(() => Vector("00010000", 74), "state-mismatch");
        Reject(() => Read(manifest, Battery, Protocol, zip =>
        {
            using var file = zip.CreateEntry("fixtures/set-rate.json").Open();
            file.Write("""{"steps":[],"encode":{"hz":500},"expect":["0001"]}"""u8);
        }), "unsupported-operation");
        Reject(() => Read(manifest, Battery.Replace("percent", "level"), Protocol), "battery-only");
        Check(pack.IsOfflineProtocol &&
            Decode([0, 129, 73, 1]) == (73, true) && Decode([0, 129, 0, 0]) == (0, false), "battery.get");
        Reject(() => Decode([0, 129, 101, 1]), "percent");
        Reject(() => Decode([0, 128, 73, 1]), "equals");
        Reject(() => Decode([1, 129, 73, 1]), "equals");
        Reject(() => Decode([0, 129, 73]), "length");
        Reject(() => Decode([0, 129, 73, 2]), "charging");
        Reject(() => Read(manifest, Battery, Protocol.Replace("offset\":2", "offset\":4")), "offset");
        Reject(() => Read(manifest, Battery, Protocol.Replace("offset\":2", "offset\":1")), "overlap");
        Reject(() => Read(manifest, Battery, Protocol.Replace("\"bytes\"", "\"script\":0,\"bytes\"")), "unknown-field");
        Reject(() => Read(manifest, Battery, Protocol.Replace("[0,1,0,0]", "[0,256,0,0]")), "integer-range");
        var forged = Read(Manifest, Battery, Protocol.Replace("fixture.battery", "fixture.mouse").Replace("[0,1,0,0]", "[0,99,0,0]"));
        Check(forged.IsOfflineProtocol, "L2 must stay offline even when claiming a host protocol ID");
    }

    internal static DevicePack Read(string manifest = Manifest, string? capabilities = Capabilities,
        string? protocol = null, Action<ZipArchive>? extra = null)
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.osdevice");
        try
        {
            Write(path, manifest, capabilities, protocol, extra);
            return DevicePackArchive.Read(path);
        }
        finally { File.Delete(path); }
    }

    internal static string Sample(string name)
    {
        var path = AppDataPaths.Combine($"{name}-{Guid.NewGuid():N}.osdevice");
        ZipFile.CreateFromDirectory(Path.Combine(AppContext.BaseDirectory, "DevicePackQa", name), path);
        return path;
    }

    internal static void RejectProtocol(string sample, string before, string after, string code)
    {
        string Json(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "DevicePackQa", sample, name + ".json"));
        Reject(() => Read(Json("manifest"), Json("capabilities"), Json("protocol").Replace(before, after)), code);
    }

    internal static void WriteUpdate(string path) =>
        Write(path, Manifest.Replace("1.0.0", "2.0.0"), Capabilities, null, zip => AddImages(zip));

    private static void VerifyPresentation()
    {
        var pack = Read(extra: zip => AddImages(zip));
        Check(pack.DisplayName("zh-CN") == "六档测试鼠标" && pack.DisplayName("de-DE") == pack.Name &&
            pack.Presentation.OpenImage("icon") is { Length: 340 } && pack.Presentation.OpenImage("left") is null, "pack assets");
        Reject(() => Read(extra: zip => AddImages(zip, bad: true)), "invalid-png");
        Reject(() => Read(extra: zip => AddImages(zip, source: "../test.png")), "missing-image");
        Reject(() => Read(extra: zip => AddImages(zip, label: "<script>")), "plain-text");
        Reject(() => Read(extra: zip => AddImages(zip, width: 90)), "integer-range");
        Reject(() => Read(extra: zip => { AddImages(zip); zip.CreateEntry("assets/TEST.png"); }), "duplicate");
    }

    private static void AddImages(ZipArchive zip, bool bad = false, string source = "assets/test.png", string label = "六档测试鼠标", int width = 14)
    {
        var png = Convert.FromHexString(
            "89504e470d0a1a0a0000000d49484452000000300000004008060000005c20f4460000011b49444154789ced9a410e823010" +
            "457b917f87b7ed9ee37a106e8571a15123084eb12dfc9fcc8610fa1f332d032525eb558c97692952eba21700660c2a0f8f58" +
            "3a466d307a0460c1ac3e041bcf636f187a05608369fd00a01998747a007ebcf30a6440253341cf0004cd2b08a028043d0310" +
            "1c588500f4769d740a000a948e7602600d0447015070501504d09632c2008333e012f224ce0dac42341ac9006327195081ba" +
            "55c1c000d919985c42a327f1e055c8cbe837e107d9e027b15b093773d9dde8e476ba76fb2cbfd0e4fa775dd1cf2a6acc3ca7" +
            "00b8894601d25ad13b402ba544ed7d62d504a80d41d4fc21006a8050d2f86100eee2ed53b776304d4bffcca935806731b301" +
            "a18d66f9a7e94301cc89e816516dd13bc0bf750595f949fe4f9606cd0000000049454e44ae426082");
        if (bad) png[40] ^= 1;
        using (var file = zip.CreateEntry("assets/test.png").Open()) file.Write(png);
        using (var file = zip.CreateEntry("assets.json").Open())
            System.Text.Json.JsonSerializer.Serialize(file, new { icon = source, models = new[] { new { match = 0, deviceImage = source } } });
        using (var file = zip.CreateEntry("locales/zh-CN.json").Open())
            System.Text.Json.JsonSerializer.Serialize(file, new { name = label, labels = new[] { new { id = "primary", text = "左键" } } });
        using (var file = zip.CreateEntry("layout.json").Open())
            System.Text.Json.JsonSerializer.Serialize(file, new { views = new[] { new { view = "top", width = 48, height = 64, buttons = new[]
            {
                new { id = "primary", label = "Primary", x = 8, y = 10, width, height = 13, reserved = true },
                new { id = "secondary", label = "右键", x = 26, y = 10, width, height = 13, reserved = false },
            } } } });
    }

    private static void Write(string path, string manifest, string? capabilities, string? protocol, Action<ZipArchive>? extra)
    {
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        void Add(string name, string value)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(value);
        }
        Add("manifest.json", manifest);
        if (capabilities is not null) Add("capabilities.json", capabilities);
        if (protocol is not null) Add("protocol.json", protocol);
        extra?.Invoke(zip);
    }

    internal static void Reject(Action action, string code)
    {
        try { action(); }
        catch (InvalidDataException ex) when (ex.Message.Contains(code, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected rejection: " + code);
    }

    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException(label);
    }
}
#endif
