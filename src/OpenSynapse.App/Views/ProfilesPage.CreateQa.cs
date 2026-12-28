#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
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
}
#endif
