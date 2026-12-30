#if DEBUG
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.App;

internal static class KeyboardPackQa
{
    internal static async Task RunAsync(OfflineMouseQa qa)
    {
        VerifyInlineLayout();
        DevicePackImportQa.RejectProtocol("rog-falchion", "\"percentOffset\": 11", "\"percentOffset\": 9", "battery-offset");
        DevicePackImportQa.RejectProtocol("rog-falchion-omni", "\"reportId\": 2", "\"reportId\": 3", "keyboard-layout");
        DevicePackImportQa.RejectProtocol("rog-falchion-omni", "\"length\": 64", "\"length\": 65", "keyboard-layout");
        DevicePackImportQa.RejectProtocol("rog-claymore", "\"staticSpeed\": 8", "\"staticSpeed\": 9", "keyboard-layout");
        DevicePackImportQa.RejectProtocol("rog-azoth", "\"percentOffset\": 6,", "", "missing-battery-offset");
        foreach (var name in new[] { "azoth", "azoth-omni", "falchion", "falchion-omni", "claymore", "strix" })
        {
            var pack = await qa.ImportAsync("rog-" + name);
            if (pack.Fixtures.Single(f => f.Id == "read").Keyboard is not { Profile: 1 } state ||
                state.Percent.HasValue != pack.Capabilities.Battery || name == "falchion-omni" && state.Percent != 52 ||
                !pack.Fixtures.Any(f => f.Id == "set-profile") || !pack.Fixtures.Any(f => f.Id == "set-static"))
                throw new InvalidOperationException(name + " keyboard vectors");
            if (name == "azoth" && pack.Fixtures.Single(f => f.Id == "second-slot").Keyboard is not
                { Profile: 2, Percent: 77, Charging: true }) throw new InvalidOperationException("ROG slot numbering");
        }
        DevicePackImportQa.RejectProtocol("via-akko", "[0, 0, 3]", "[0, 0, 2]", "duplicate-cell");
        DevicePackImportQa.RejectProtocol("via-akko", "[0, 0, 3]", "[0, 32, 3]", "integer-range");
        DevicePackImportQa.RejectProtocol("via-akko", "\"cells\":", "\"writeKey\": 5, \"cells\":", "unknown-field");
        var targets = new HashSet<string>();
        foreach (var folder in Directory.GetDirectories(Path.Combine(AppContext.BaseDirectory, "DevicePackQa"), "via-*"))
        {
            var pack = await qa.ImportAsync(Path.GetFileName(folder));
            if (pack.Fixtures.Single(f => f.Id == "read").Keyboard is not { Layers: 4, Keys: [{ Code: 41 }, { Code: 0x1234 }, { Code: 0 }] } read ||
                !pack.Fixtures.Any(f => f.Id == "set-key") || pack.Matches.Any(m => !targets.Add(m.Model!)))
                throw new InvalidOperationException(pack.Id + " matrix");
            if (Path.GetFileName(folder) == "via-akko")
            {
                var earlier = pack.Fixtures.Single(f => f.Id == "v12").Keyboard;
                if (earlier is not { Version: 12, Layers: 4, Keys: [_, { Column: 2, Code: 0x1234 }, { Column: 3, Code: 0 }] } ||
                    ReferenceEquals(read.Keys, earlier.Keys)) throw new InvalidOperationException("VIA v12 address, word order or snapshot isolation");
            }
        }
        if (targets.Count != 224) throw new InvalidOperationException("VIA target coverage");
    }

    private static void VerifyInlineLayout()
    {
        const string manifest = """
            {"schemaVersion":1,"id":"org.example.combo","version":"1.0.0","name":"Combo","category":"keyboard",
             "protocol":{"id":"example.combo","major":1},"match":[{"transport":"fixture","model":"combo"}]}
            """;
        const string caps = """
            {"profile.get":{"slots":1},"profile.set":{"verify":"offline"},"obm-assignment.get":{"type":"matrix16"}}
            """;
        const string protocol = """
            {"schema":"hid-report-v1","id":"example.combo","major":1,"parameters":{"cells":[[1,2,3]]},
             "definition":{"keyboard":{"read":[
              {"target":"profile","request":{"bytes":[161,176,0]},"echo":[0,1],"echoError":"echo",
               "result":{"offset":2,"mask":255,"values":[{"code":66,"value":1}]}},
              {"target":"version","request":{"bytes":[184,0,0]},"echo":[0],"echoError":"echo",
               "result":{"offset":1,"type":"u16le","values":[513]}},
              {"target":"layers","request":{"bytes":[169,0]},"echo":[0],"echoError":"echo",
               "result":{"offset":1,"type":"u8","max":2}},
              {"target":"keys","request":{"bytes":[190],"length":6,"copy":[
                {"offset":1,"fromOffset":2},{"offset":2,"fromOffset":1},{"offset":3,"fromOffset":0}]},
               "echo":[0,1,2,3],"echoError":"echo",
               "result":{"offset":4,"type":"u16le","assignment":"matrix16","cells":4,"rows":4,"columns":4}}],
              "write":{"profile.set":{"codes":[238],"request":{"bytes":[154,0],"copy":[{"offset":1,"fromOffset":0}]}}}}}}
            """;
        var pack = DevicePackImportQa.Read(manifest, caps, protocol, zip =>
        {
            using (var read = zip.CreateEntry("fixtures/read.json").Open()) read.Write("""
                {"steps":[{"request":"A1B000","response":"A1B042"},{"request":"B80000","response":"B80102"},
                          {"request":"A900","response":"A902"},{"request":"BE0302010000","response":"BE030201CDAB"}],
                 "expect":{"profile":1,"version":513,"layers":2,"keys":[{"layer":1,"row":2,"column":3,"code":43981}]}}
                """u8);
            using var write = zip.CreateEntry("fixtures/write.json").Open();
            write.Write("""{"steps":[],"encode":{"profile":1},"expect":["9AEE"]}"""u8);
        });
        if (!pack.IsOfflineProtocol || pack.Fixtures[0].Keyboard is not { Profile: 1, Version: 513, Keys: [{ Code: 0xABCD }] })
            throw new InvalidOperationException("Mixed inline keyboard layout");
        void Reject(string from, string to, string error) =>
            DevicePackImportQa.Reject(() => DevicePackImportQa.Read(manifest, caps, protocol.Replace(from, to)), error);
        Reject("[0,1,2,3]", "[0,1,2]", "missing-address-echo");
        Reject("[0,1,2,3]", "[0,1,2,3,5]", "overlap");
        Reject("\"fromOffset\":2", "\"fromOffset\":0", "incomplete-input");
    }
}
#endif
