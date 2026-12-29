#if DEBUG
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

internal static class PackCatalogQa
{
    internal static async Task RunAsync(MainViewModel model, DevicePackSettings settings, ContentControl content,
        Func<string, Task> capture, bool restart)
    {
        const string id = "qa.localcatalog";
        var registry = model.DevicePacks;
        var store = new DevicePackStore();
        var draft = store.OpenDraft(DevicePackImportQa.ReadSixStage());
        var manifest = draft.Documents["manifest.json"];
        manifest["id"] = id;
        DevicePack Make(int version)
        {
            manifest["version"] = $"{version}.0.0";
            return draft.Verify();
        }
        var second = Make(2);
        if (restart)
        {
            Check(store.IsRevoked(second) && !store.IsRevoked(Make(1)), "Revocation lost or broadened after restart");
            Reject(() => store.Install(second), "revoked");
            return;
        }

        content.Content = settings;
        var directory = Directory.CreateDirectory(AppDataPaths.Combine("catalog-input")).FullName;
        var latest = Path.Combine(directory, "update.osdevice");
        PackAuthorDraft.Export(Make(1), Path.Combine(directory, "first.osdevice"));
        PackAuthorDraft.Export(second, latest);
        PackAuthorDraft.Export(Make(3), Path.Combine(directory, "duplicate-a.osdevice"));
        PackAuthorDraft.Export(Make(3), Path.Combine(directory, "duplicate-b.osdevice"));
        File.WriteAllText(Path.Combine(directory, "bad.osdevice"), "invalid");
        Reject(() => LocalPackCatalog.Read(@"\\invalid\catalog", "zh-CN"), "local-folder-required");
        await settings.LoadCatalogAsync(directory);
        var list = (ComboBox)settings.FindName("CatalogList");
        Check(list.Items.Count == 2 && list.SelectedIndex == 0 &&
            ((TextBlock)settings.FindName("CatalogStatus")).Text == AppStrings.FormatText("PackCatalogCount", 2, 3), "Catalog filtering");
        await capture("catalog");
        list.SelectedIndex = 1;
        await settings.PreviewCatalogAsync();
        Check(settings.Preview is { FromCatalog: true, Version.Major: 1 } && registry.Installed.Count == 0 &&
            model.PackMice.Rows.Count == 0, "Catalog preview had side effects");
        await settings.InstallPreviewAsync();
        PackAuthorDraft.Export(Make(3), latest);
        list.SelectedIndex = 0;
        await settings.PreviewCatalogAsync();
        Check(settings.Preview is { Version.Major: 2 }, "Rescanned a replaced file");
        await settings.InstallPreviewAsync();
        Check(registry.Installed is [{ Pack.FromCatalog: true, Enabled: false, PreviousVersion.Major: 1 }], "Lost origin or granted trust");
        await registry.SetEnabledAsync(id, true);
        var session = model.PackMice.Editors()[0].Session;
        await registry.RevokeAsync(second);
        var item = new DevicePackStore().Load().Single();
        Check(session.Closed && model.PackMice.Rows.Count == 0 && item is { Revoked: true, Enabled: false } &&
            !new DevicePackRow(registry, item.Pack, item).CanToggle, "Revoked live pack is still available");
        Reject(() => store.SetEnabled(id, true), "revoked");
        await capture("catalog-revoked");
        await registry.InstallAsync(Make(3));
        Check(registry.Installed is [{ Pack.FromCatalog: false, PreviousVersion.Major: 1, Enabled: false }], "Revoked update replaced healthy rollback");
        await registry.RollbackAsync(id);
        Check(registry.Installed is [{ Pack.FromCatalog: true, Pack.Version.Major: 1, Enabled: false }], "Rollback lost origin or inherited access");
        await registry.UninstallAsync(id);
        Reject(() => store.Install(second), "revoked");
        await settings.PreviewCatalogAsync();
        Check(!((Button)settings.FindName("InstallButton")).IsEnabled, "Revoked catalog item offered for reinstall");
        await settings.PreviewAsync(Path.Combine(directory, "bad.osdevice"));
        Check(settings.Preview is null && registry.Installed.Count == 0, "Catalog left an active package");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException e) when (e.Message.Contains(reason, StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("Expected catalog rejection: " + reason);
    }
}
#endif
