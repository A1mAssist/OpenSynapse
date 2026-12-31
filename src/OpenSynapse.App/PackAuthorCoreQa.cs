#if DEBUG
using System.IO.Compression;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

internal static class PackAuthorCoreQa
{
    internal static void Run()
    {
        if (!Guid.TryParseExact(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE"), "N", out _))
            throw new InvalidOperationException("Author QA requires an isolated instance");
        var root = Directory.CreateDirectory(AppDataPaths.Combine(Guid.NewGuid().ToString("N"))).FullName;
        var source = Path.Combine(root, "source.osdevice");
        var target = Path.Combine(root, "export.osdevice");
        var store = new DevicePackStore();
        DevicePackImportQa.WriteUpdate(source);
        var imported = DevicePackArchive.Read(source);
        var draft = store.OpenDraft(imported);
        File.Delete(source);
        draft.Documents["manifest.json"]["version"] = "2.1.0";
        var copy = draft.Verify();
        draft.Documents["manifest.json"]["id"] = "../invalid";
        Reject(() => draft.Verify(), "invalid-id");
        Reject(() => PackAuthorDraft.Export(copy, target + ".zip"), "local-osdevice-required");
        PackAuthorDraft.Export(copy, target);
        var reloaded = DevicePackArchive.Read(target);
        if (reloaded.Version != new Version(2, 1, 0) || reloaded.DisplayName("zh-CN") != "六档测试鼠标" ||
            reloaded.Presentation.OpenImage("icon") is not { Length: 340 } || reloaded.Views.Single().Buttons.Count != 2 ||
            imported.Version != new Version(2, 0, 0) || reloaded.ChangesFrom(imported).Any())
            throw new InvalidOperationException("Author snapshot, translations, image or layout changed");
        using (File.OpenRead(target))
        {
            try { PackAuthorDraft.Export(imported, target); throw new InvalidOperationException("Replaced locked export"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (DevicePackArchive.Read(target).Version != copy.Version || Directory.GetFiles(root).Length != 1)
            throw new InvalidOperationException("Failed export damaged prior file or left a temporary file");
        ZipFile.CreateFromDirectory(Path.Combine(AppContext.BaseDirectory, "DevicePackQa", "battery"), source);
        var vectors = store.OpenDraft(DevicePackArchive.Read(source));
        Reject(() => vectors.AddFixture("""{"steps":[],"steps":[]}"""), "invalid-json");
        Reject(() => vectors.AddFixture("""{"steps":[{"request":"00","response":"00"}],"expect":{}}"""), "wrong-request");
        var path = vectors.AddFixture("""{"steps":[{"request":"00010000","response":"00813200"}],"expect":{"percent":50,"charging":false}}""");
        PackAuthorDraft.Export(vectors.Verify(), target);
        if (DevicePackArchive.Read(target).Fixtures is not { Count: 4 } fixtures || !fixtures.Any(f => f.State?.BatteryPercent == 50))
            throw new InvalidOperationException("Edited fixture lost during export");
        vectors.Remove(path);
        if (vectors.Verify().Fixtures.Count != 3) throw new InvalidOperationException("Vector removal");

        var rog = store.OpenDraft(DevicePackArchive.Read(DevicePackImportQa.Sample("asus-rog-spatha-x")));
        var rate = rog.Documents["fixtures/set-rate.json"];
        rate["encode"]!["hz"] = 125;
        Reject(() => rog.Verify(), "unsupported-value");
        rate["encode"]!["hz"] = 250;
        rate["expect"]![1] = "005003";
        Reject(() => rog.Verify(), "wrong-encoding");
        Reject(() => vectors.AddFixture("""{"steps":[],"expect":{}}"""), "array-size");
        var g305 = store.OpenDraft(DevicePackArchive.Read(DevicePackImportQa.Sample("logitech-g305")));
        g305.Documents["fixtures/set-dpi.json"]["steps"]!.AsArray().Clear();
        Reject(() => g305.Verify(), "missing-step");
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected author rejection: " + reason);
    }
}
#endif
