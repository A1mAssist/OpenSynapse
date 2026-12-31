#if DEBUG
using System.Reflection;
using System.Text;
using LevelDbManaged;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
namespace OpenSynapse.App.Views;
public sealed partial class ProfilesPage
{
    internal static async Task<ProfilesPage> CreateProfileQaAsync(bool liteMode = true)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Profile QA requires isolated storage.");
        var store = new ProfileStore(AppDataPaths.Combine("profile-library-qa.json"));
        var document = ProfileDocument.CreateDefault();
        ProfileCatalog.Rename(document, document.ActiveProfileName, "日常");
        ProfileCatalog.Clone(document, "日常", "竞技游戏");
        ProfileCatalog.Clone(document, "日常", "夜间工作");
        foreach (var (name, profile) in document.Profiles)
        {
            profile.Global.Viper.DpiX = name == "竞技游戏" ? 800 : 1600;
            profile.Global.Viper.PollingRateHertz = name == "竞技游戏" ? 8000 : 1000;
            profile.Global.Viper.IdleSeconds = 300;
            profile.Global.Keyboard.GamingModeEnabled = name == "竞技游戏";
            profile.Global.Blade.PerformanceMode = 1;
            profile.Global.Display.BrightnessPercent = 70;
            profile.Global.Lighting.Effect = name == "夜间工作" ? "Static" : "Spectrum";
            profile.Devices["1532:0529"] = new DeviceProfileSettings
            {
                Headset = new HeadsetProfileSettings { ThxSpatialEnabled = false, ThxPreset = "Acoustic" },
            };
            profile.Devices["1532:027B"] = new DeviceProfileSettings
            {
                Blade = new BladeProfileSettings { PerformanceMode = 2 },
            };
        }
        await store.SaveAsync(document);
        var model = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfileUiNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileUiNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileUiNoIo>(),
            profileStore: store,
            razerHidDeviceService: new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn,
                DispatchProxy.Create<OpenSynapse.Windows.Protocols.IRazerFeatureTransport, ProfileUiNoIo>()),
            liteMode: liteMode);
        await model.Profiles.LoadAsync(default);
        await model.DeviceRules.AddAsync(
            @"C:\Games\Counter-Strike 2\game\bin\win64\cs2.exe", "竞技游戏", default);
        var page = new ProfilesPage { DataContext = model };
        page.Unloaded += async (_, _) => await model.DisposeAsync();
        return page;
    }
    public class ProfileUiNoIo : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            throw new InvalidOperationException("Profile UI preview attempted hardware I/O: " + targetMethod?.Name);
    }

    internal async Task VerifyProfileLibraryAsync()
    {
        var profiles = ViewModel.Profiles;
        var original = profiles.Snapshot();
        Require(profiles.Details.Any(group => group.Title == "Razer USB Sound Card") &&
                profiles.Details.All(group => group.Title != "1532:0529"),
            "The profile summary did not resolve the saved audio device name without connected hardware.");
        var store = new ProfileStore(AppDataPaths.Combine("profile-library-qa.json"));
        await profiles.CreateLibraryProfileAsync("副本验证", original.ActiveProfileName, default);
        Require(profiles.ActiveProfileName == original.ActiveProfileName, "Create activated the profile.");
        var incoming = ProfileDocument.CreateDefault();
        incoming.Global.Viper.DpiX = 3200;
        await profiles.ImportSelectionAsync(incoming, new Dictionary<string, string> { [incoming.ActiveProfileName] = "导入验证" }, false, default);
        var saved = await store.LoadAsync();
        Require(saved.Profiles["导入验证"].Global.Viper.DpiX == 3200 && saved.ActiveProfileName == original.ActiveProfileName,
            "Import changed selection or lost settings.");
        await profiles.RenameProfileAsync("导入验证", "重命名验证");
        Require(profiles.BrowsedProfileName == "重命名验证" && profiles.ActiveProfileName == original.ActiveProfileName,
            "Renaming an inactive profile changed selection.");
        await profiles.ImportSelectionAsync(incoming, new Dictionary<string, string> { [incoming.ActiveProfileName] = original.ActiveProfileName }, true, default);
        var backupFolder = Path.Combine(Path.GetDirectoryName(store.FilePath)!, "profile-backups");
        var backup = await ProfileStore.ImportAsync(Directory.GetFiles(backupFolder).Order().Last());
        Require(backup.Profiles[original.ActiveProfileName].Global.Viper.DpiX == 1600, "Replace backup did not preserve the old profile.");
        Require(profiles.Snapshot().Global.Viper.DpiX == 3200, "Replace did not update active settings.");
        if (IsLoaded)
        {
            await profiles.RestoreLibraryAsync(ProfileDocument.CreateDefault(), default);
            UpdateLayout();
            Require(LibraryCard.Visibility == Visibility.Collapsed && SingleProfileSummary.ActualHeight > 0 &&
                DetailCard.ActualWidth == LibraryLayout.ActualWidth, "A single profile still reserves a library column.");
        }
        await profiles.RestoreLibraryAsync(original, default);
        if (IsLoaded)
        {
            UpdateLayout();
            Require(LibraryCard.Visibility == Visibility.Visible && ProfileList.Items.Count == original.Profiles.Count &&
                ProfileList.SelectedItem is ProfileLibraryRow selected && selected.Name == profiles.BrowsedProfileName &&
                ProfileList.ContainerFromIndex(0) is FrameworkElement { ActualHeight: > 0 }, "Restoring the library lost its first row or selection.");
        }
        Require((await store.LoadAsync()).Profiles.Count == original.Profiles.Count, "Restore did not persist the original library.");
        var attributes = File.GetAttributes(store.FilePath);
        try
        {
            File.SetAttributes(store.FilePath, attributes | FileAttributes.ReadOnly);
            await profiles.CreateLibraryProfileAsync("失败回滚", null, default);
            Require(!profiles.ProfileNames.Contains("失败回滚") && !(await store.LoadAsync()).Profiles.ContainsKey("失败回滚"),
                "Failed save left a partially created profile.");
        }
        finally { File.SetAttributes(store.FilePath, attributes); }

        static void Require(bool condition, string error)
        {
            if (!condition) throw new InvalidOperationException(error);
        }
    }

    internal async Task VerifySynapseImportAsync()
    {
        var profiles = ViewModel.Profiles;
        var store = new ProfileStore(AppDataPaths.Combine("profile-library-qa.json"));
        const string mouse = """{"dpi":{"x":800,"y":800},"dpiStages":{"stages":[{"x":400,"y":400,"visible":true},{"visible":false},{"x":1250,"y":1500,"visible":true}],"active":3,"enable":true},"pollingRate":500,"pollingRateWireless":1000}""";
        const string keyboard = """{"name":"<QA>","gamingMode":{"state":1,"isAltTabDisabled":true},"quickEffects":{"selectedEffectId":1,"selectedEffectSetting":{"color1":"#ff1122"}},"brightness":{"value":65,"isEnabled":true}}""";
        var paths = new[] { "mouse", "keyboard" }.Select(name => AppDataPaths.Combine(name + ".synapse4")).ToArray();
        await WriteAsync(paths[0], 229, "MOUSE", mouse, "b920b36544e169a29b605ebbb467c1c9");
        await WriteAsync(paths[1], 720, "KEYBOARD", keyboard, "55274e447b82721e7031ccf139c4d67c");
        var device = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00E6)!,
            "qa", "qa-mouse", RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>
            {
                RazerHidBackendCapability.DpiStagesRead, RazerHidBackendCapability.DpiStagesWrite,
                RazerHidBackendCapability.DpiWrite, RazerHidBackendCapability.PollingRateWrite,
            }, new Dictionary<OpenSynapse.Windows.Protocols.RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        RazerKeyboardConnection[] keyboards = [new("qa", 0x02D0, "Keyboard", 91, false)];
        var files = await Task.Run(() => SynapseProfileImport.Read(paths, [device], keyboards, default));
        if (files.Skipped.Count != 2 || files.Document.Profiles.Count != 2 ||
            SynapseProfileImport.Read(paths, [device, device], [], default).Document.Profiles.Count != 0)
            throw new InvalidOperationException("Synapse: checksum, device matching or duplicate names");
        var dbPath = AppDataPaths.Combine(Guid.NewGuid().ToString("N"), "leveldb");
        if (SynapseProfileImport.ReadLocal([device], keyboards, default, dbPath).Document.Profiles.Count != 0 || Directory.Exists(dbPath))
            throw new InvalidOperationException("Synapse: missing source must stay absent");
        // Empty classic-level database. Only populate this isolated QA directory.
        Directory.CreateDirectory(dbPath);
        await File.WriteAllTextAsync(System.IO.Path.Combine(dbPath, "CURRENT"), "MANIFEST-000002\n");
        await File.WriteAllBytesAsync(System.IO.Path.Combine(dbPath, "MANIFEST-000002"),
            Convert.FromBase64String("Vvm4+BwAAQEabGV2ZWxkYi5CeXRld2lzZUNvbXBhcmF0b3KknIu+CAABAgMJAAMEBAA="));
        var log = System.IO.Path.Combine(dbPath, "000003.log");
        await File.WriteAllBytesAsync(log, []);
        using (var db = LevelDb.Open(dbPath))
        {
            var batch = new WriteBatch();
            var mouseJson = "{\"vendorId\":5426,\"productId\":229,\"category\":\"MOUSE\",\"profiles\":[{\"name\":\"QA\"," + mouse[1..] + "]}";
            var keyJson = "{\"vendorId\":5426,\"productId\":720,\"category\":\"KEYBOARD\",\"profiles\":[" + keyboard.Replace("<QA>", "QA") + "]}";
            batch.Put("_https://apps.razer.com\0\u0001synapse_229"u8, [1, .. Encoding.Latin1.GetBytes(mouseJson)]);
            batch.Put("_https://apps.razer.com\0\u0001synapse_720"u8, [0, .. Encoding.Unicode.GetBytes(keyJson)]);
            batch.Put("_https://apps.razer.com\0\u0001synapse_230"u8, [1, .. Encoding.Latin1.GetBytes(mouseJson)]);
            db.Write(batch);
        }
        using (File.Open(log, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            if (SynapseProfileImport.ReadLocal([device], keyboards, default, dbPath).StoreError is null)
                throw new InvalidOperationException("Synapse: unreadable store not reported");
        }
        var result = await Task.Run(() => SynapseProfileImport.ReadLocal([device], keyboards, default, dbPath));
        if (result.Document.Profiles.Count != 2 || result.Skipped.Count != 1 || !result.Details.SequenceEqual(files.Details))
            throw new InvalidOperationException("Synapse: local data and export differ: " + string.Join(", ", result.Skipped));
        var active = profiles.ActiveProfileName;
        var dialog = new ContentDialog();
        var pending = ReviewImportAsync(dialog, result.Document, result);
        await App.CaptureDialogQaAsync(dialog, "synapse-import");
        var root = (DependencyObject)dialog.Content;
        var boxes = DevicesPage.DpiQaDescendants(root).OfType<CheckBox>().ToArray();
        foreach (var box in boxes) box.IsChecked = false;
        if (boxes.Length != 2 || dialog.IsPrimaryButtonEnabled || string.IsNullOrEmpty(dialog.SecondaryButtonText))
            throw new InvalidOperationException("Synapse: empty selection or missing file fallback");
        foreach (var box in boxes) box.IsChecked = true;
        while (VisualTreeHelper.GetParent(root) is { } parent && parent is not ContentDialog) root = parent;
        var button = DevicesPage.DpiQaDescendants(root).OfType<Button>().Single(b => b.Name == "PrimaryButton");
        ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(button).GetPattern(PatternInterface.Invoke)).Invoke();
        await pending.WaitAsync(TimeSpan.FromSeconds(8));
        var saved = await store.LoadAsync();
        var dpi = saved.Profiles["QA"].Devices[ProfileResolver.GetDeviceKey(device.ToDescriptor())].Viper;
        var keys = saved.Profiles["QA (2)"].Devices["1532:02D0"];
        if (saved.ActiveProfileName != active || ProfileResolver.GetDpiTarget(dpi) != (1250, 1500) ||
            dpi.DpiStages?.ActiveStage != 2 || dpi.PollingRateHertz != 1000 ||
            keys.Keyboard.GameModeDisableAltTab != true || keys.Chroma is not { BrightnessPercent: 65, PrimaryColor: "ff1122" } ||
            !ProfileSummaryBuilder.Build(saved, saved.Profiles["QA (2)"]).SelectMany(g => g.Items)
                .Any(i => i.LabelKey == "ProfileSummary_Item_Lighting"))
            throw new InvalidOperationException("Synapse: saved selection, DPI, polling, game mode or lighting");

        static Task WriteAsync(string path, int productId, string category, string json, string hash)
        {
            var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json));
            return File.WriteAllTextAsync(path, $$$"""{"productId":{{{productId}}},"category":"{{{category}}}","profiles":[{"name":"QA","payload":"{{{payload}}}","hash":"{{{hash}}}"},{"name":"Bad","payload":"{{{payload}}}","hash":"00000000000000000000000000000000"}]}""");
        }
    }
}
#endif
