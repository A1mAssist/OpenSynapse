#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchDevicePackQa()
    {
        var phase = Environment.GetEnvironmentVariable("OPENSSYNAPSE_DEVICE_PACK_QA");
        if (phase is not ("1" or "restart")) return false;
        var result = Environment.GetEnvironmentVariable("OPENSSYNAPSE_DEVICE_PACK_QA_RESULT");
        if (!DevicePackWorkspace.AllowsUserPacks(Windows.Input.ProcessIntegrityLevel.Current()) ||
            !Guid.TryParseExact(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE"), "N", out _) ||
            string.IsNullOrWhiteSpace(result) || !Path.IsPathFullyQualified(result) || File.Exists(result) ||
            !Directory.Exists(Path.GetDirectoryName(result)) || Directory.Exists(AppDataPaths.Combine("device-packs")) != (phase == "restart"))
            throw new InvalidOperationException("Device pack QA needs a standard process, an isolated GUID matching the phase and a new result path.");

        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
        {
            try
            {
                if (phase == "restart")
                {
                    await CheckPackDevicesAsync(result, restart: true);
                    await File.WriteAllTextAsync(result, "PASS device packs; process restart, startup restore, six rows and stage 6, B untouched");
                    return;
                }
                DevicePackImportQa.Run();
                GloriousModelDProtocolQa.Run();
                UsbPackMouseQa.Run();
                await DevicePackRegistryQa.RunAsync();
                await PackMouseSessionQa.RunAsync();
                await PackMouseReplayQa.RunAsync();
                await PackMouseRuleQa.RunAsync();
                await DpiTableStorageQa.RunAsync();
                var display = await CheckPackDevicesAsync(result);
                await File.WriteAllTextAsync(result, "PASS device packs; 5 base samples, ROG keyboard profiles, battery and static RGB, 13 ASUS XY packs (Harpe II Ace 47%, stage 3/4, 1000 Hz, RF, Omni, Booster and SpeedNova report IDs, offline selection and rate), " +
                    "22 ASUS scalar packs (2/3/4 stages, quarter units, zero-based selection, shared performance page), " +
                    "9 Logitech HID++ packs (G502 X 1600 DPI, G305 level, G604 mileage, x2202 XY and x8061, dynamic indices, offline encoders, MX long reports), " +
                    "admission, synthetic Model D read-only UI, sessions, device list, WinUI 3-4-6, selection-only 2-3, battery level vs percent, independent DPI, six-row reload, polling, rules, power, manual restore after wake, save-only retry, reinstall, " +
                    "catalog revocation, authoring and reimport, assets and hotspots, XY focus, compensation, ACK, volatile restore, declarative DPI write/readback/reconnect, mixed Studio output; " + display);
            }
            catch (Exception e) { await File.WriteAllTextAsync(result, "FAIL " + e); }
            finally { Exit(); }
        });
        return true;
    }

    private static async Task<string> CheckPackDevicesAsync(string output, bool restart = false)
    {
        static void Check(bool condition, string label)
        {
            if (!condition) throw new InvalidOperationException(label);
        }
        var store = new ProfileStore();
        await using var model = new MainViewModel(
            DispatchProxy.Create<IDeviceDiscovery, ProfilesPage.ProfileUiNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfilesPage.ProfileUiNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfilesPage.ProfileUiNoIo>(), profileStore: store, liteMode: true);
        model.Macros.Dispose();
        var registry = model.DevicePacks;
        var mice = model.PackMice;
        mice.OfflineUsb = (pack, _) => Task.FromResult(UsbPackMouseQa.OfflineEndpoints(pack));
        await model.InitializeProfileAsync();
        Check(mice.Rows.Count == 0 && !mice.IsScanning, "Catalog load started a second discovery");
        if (restart)
            Check(registry.Installed is [{ Enabled: true } item] && FixtureMouse.Supports(item.Pack), "Expected only the isolated sixstage pack");
        else
        {
            Check(registry.Installed.Count == 0, "Unexpected startup packs");
            await DevicePackRegistryQa.CheckSlowDiscoveryAsync(model);
        }
        mice.Refresh();
        AppLanguageSettings.Save(AppLanguageSettings.Chinese);
        AppStrings.Reset();
        var settings = new DevicePackSettings();
        settings.Initialize(registry);
        var content = new ContentControl { Content = settings, Margin = new(16), HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var root = new Grid { Children = { content }, Background = (Brush)Current.Resources["CanvasBrush"] };
        var window = new Window { Title = "OpenSynapse Device Pack QA", Content = root };
        window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(940, 770));
        window.AppWindow.IsShownInSwitchers = false;
        window.AppWindow.Move(new(-20000, -20000));
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        settings.Loaded += (_, _) => ready.TrySetResult();
        window.AppWindow.Show(false);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var contrast = new global::Windows.UI.ViewManagement.AccessibilitySettings().HighContrast;
        var display = $"scale={root.XamlRoot.RasterizationScale}, highContrast={contrast}";
        async Task ResizeAsync(int width, int height)
        {
            var resized = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(object sender, SizeChangedEventArgs e) => resized.TrySetResult();
            root.SizeChanged += Changed;
            try
            {
                window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(width, height));
                await resized.Task.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally { root.SizeChanged -= Changed; }
        }
        async Task Capture(string name)
        {
            Localized.RefreshTree(root);
            root.UpdateLayout();
            await CaptureElementAsync(root, output + "." + name + ".png", (int)root.ActualWidth, (int)root.ActualHeight);
        }

        if (!restart)
        {
            var preferences = new SettingsPage { DataContext = model };
            content.Content = preferences;
            preferences.VerifyDeviceSupportSection();
            await Task.Delay(250);
            await Capture("settings");
            var cacheHost = new StackPanel();
            content.Content = cacheHost;
            root.UpdateLayout();
            await DevicePanelCacheQa.VerifyAsync(cacheHost);
        }
        await PackCatalogQa.RunAsync(model, settings, content, Capture, restart);
        if (restart)
        {
            var row = mice.Rows[0];
            var editor = (PackMouseEditor)row.Editor;
            var deviceKey = ProfileResolver.GetDeviceKey(editor.Device);
            Check(editor.SavedStages is ({ Stages.Length: 1 }, { Stages.Length: 6, ActiveStage: 6 }), "Lost rows on restart");
            await PackMouseRuleQa.CheckLoadedAsync(model, PowerSourceResolver.Resolve(null, null), 2);
            var restored = new PackMousePanel { DataContext = row };
            content.Content = restored;
            await restored.VerifyToggleAsync(true);
            Check(editor.Session.Fixture!.Trace.SequenceEqual(["read:3:500", "table:1", "read:1:500", "rate:250", "read:1:250", "table:6", "read:6:250"]) &&
                ((PackMouseEditor)mice.Rows[1].Editor).Session.Fixture!.Trace.SequenceEqual(["read:2:500"]) &&
                (await store.LoadAsync()).Devices[deviceKey].Viper.DpiStages is { ActiveStage: 6, Stages.Count: 6 }, "Restart replay or persistence");
            window.AppWindow.Hide();
            return display;
        }
        Check(mice.Rows.Count == 0, "Unexpected startup devices");
        await settings.PreviewAsync(DevicePackImportQa.Sample("battery"));
        Check(settings.Preview is { OfflineProtocol: { } codec, Fixtures.Count: 3 } battery &&
            codec.Replay(_ => [0, 129, 73, 1]) is { BatteryPercent: 73, Charging: true } &&
            registry.Availability(battery) == PackAvailability.Offline, "Documented battery vector");
        var samples = (ComboBox)settings.FindName("SampleList");
        var replay = (ContentControl)settings.FindName("Replay");
        Check(replay.Content is PackMousePanel { DataContext: PackMouseViewModel { BatteryPercent: 73, Editor.CanWrite: false } }, "Fixture preview");
        samples.SelectedIndex = 1;
        Check(replay.Content is PackMousePanel { DataContext: PackMouseViewModel { BatteryPercent: 0 } } && mice.Rows.Count == 0, "Fixture zero");
        await Capture("vectors");
        await settings.PreviewAsync(DevicePackImportQa.Sample("sixstage"));
        var pack = settings.Preview ?? throw new InvalidOperationException("No preview");
        Check(mice.Rows.Count == 0 && !registry.Installed.Any(), "Preview accessed devices");
        await Capture("preview");
        await settings.InstallPreviewAsync();
        Check(!registry.Installed.Single().Enabled && mice.Rows.Count == 0, "Install granted access");
        await registry.SetEnabledAsync(pack.Id, true);
        await Capture("enabled");
        await ResizeAsync(1050, 1600);
        await PackAuthorQa.RunAsync(settings, model, Capture);
        var a = mice.Rows[0];
        var b = mice.Rows[1];
        var old = (PackMouseEditor)a.Editor;
        var card = model.ConnectedDevices.Single(row => row.Source == a);
        Check(mice.Rows.All(row => model.Profiles.Details.Single(group =>
            group.DeviceKey == ProfileResolver.GetDeviceKey(row.Editor.Device)).Title == row.Name), "Ambiguous device names in profile");
        Check(mice.Rows.Count == 2 && card.BatteryRow.BatteryPercent == 73 && card.ImageKey == default &&
            model.HomeDevices.Count(option => option.Source is PackMouseViewModel) == 2 &&
            model.HomeDevices.Where(option => option.Source is PackMouseViewModel).Select(option => option.Identity).Distinct().Count() == 2 &&
            old.State.Stages?.ActiveStage == 3 && b.Editor.State.Stages?.ActiveStage == 2 && model.Profiles.Snapshot().Devices.Count == 0,
            "First read, Home, identity or ownership");
        mice.Refresh();
        Check(mice.Rows[0] == a && mice.Rows[1] == b, "Rescan replaced live rows");

        var page = new DevicesPage(null) { DataContext = model };
        var mounted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Loaded += (_, _) => mounted.TrySetResult();
        window.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1180, 1750));
        content.Margin = new(0);
        content.VerticalContentAlignment = VerticalAlignment.Stretch;
        content.Content = page;
        await mounted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await page.ShowDeviceAsync(a);
        page.SetDeviceHeader(card);
        var panel = (PackMousePanel)page.FindName("PackMouseControls");
        var wire = old.Session.Fixture!;
        Check(page.CurrentDeviceRoute() == "pack-mouse" && panel.DataContext == a && wire.Trace.SequenceEqual(["read:3:500"]),
            "Wrong device or initial UI wrote hardware");
        await Capture("device");
        Check(DevicesPage.DpiQaDescendants((DependencyObject)page.FindName("DeviceHeader")).OfType<TextBlock>()
            .Any(block => block.Text == "73%") && card.Access == AppStrings.Text("ProfileDeviceConnected"), "Native battery header");
        await panel.VerifySixStageAsync();
        Check(wire.Trace.SequenceEqual(["read:3:500", "table:4", "read:4:500", "table:6", "read:6:500"]), "Extra stage I/O");
        await panel.VerifyToggleAsync(false);
        await page.ShowDeviceAsync(b);
        var key = ProfileResolver.GetDeviceKey(old.Device);
        var saved = (await store.LoadAsync()).Devices[key].Viper.DpiStages;
        Check(saved is { Stages.Count: 1, RememberedStages.Count: 6, RememberedActiveStage: 6 }, "Lost six-row history");
        await model.Profiles.LoadAsync(default);
        await page.ShowDeviceAsync(a);
        await panel.VerifyToggleAsync(true);
        await panel.VerifyPollingAsync(250);
        var reloaded = (await store.LoadAsync()).Devices;
        Check(reloaded.Count == 1 && reloaded[key].Viper is { DpiStages.ActiveStage: 6, PollingRateHertz: 250 } &&
            wire.Trace.Skip(5).SequenceEqual(["table:1", "read:1:500", "table:6", "read:6:500", "rate:250", "read:6:250"]) &&
            ((PackMouseEditor)b.Editor).Session.Fixture!.Trace.SequenceEqual(["read:2:500"]), "Stored settings or B isolation");
        await Capture("sixth");
        var pending = old.BeginEdit();
        await page.ShowDeviceAsync(b);
        Check(!await old.ApplyAsync(pending, null, 125) && panel.DataContext == b && wire.Trace.Count == 11,
            "Queued edit survived selection change");
        AppLanguageSettings.Save(AppLanguageSettings.German);
        AppStrings.Reset();
        AppThemeService.SetTheme(AppThemeMode.Light);
        root.RequestedTheme = ElementTheme.Light;
        await ResizeAsync(1000, 1650);
        b.RefreshLocalization();
        page.SetDeviceHeader(new(b));
        await Capture("german");
        AppLanguageSettings.Save(AppLanguageSettings.Chinese);
        AppStrings.Reset();
        await settings.PreviewAsync(DevicePackImportQa.Sample("glorious-model-d"));
        var modelD = settings.Preview ?? throw new InvalidOperationException("Model D preview");
        await settings.InstallPreviewAsync();
        Check(mice.Rows.Count == 2 && registry.Availability(modelD) == PackAvailability.Disconnected, "USB probe before activation");
        await registry.SetEnabledAsync(modelD.Id, true);
        var usb = mice.Rows.Single(row => row.Editor.Device.VendorId == 0x258A);
        await page.ShowDeviceAsync(usb);
        page.SetDeviceHeader(new(usb));
        await Capture("model-d-offline");
        Check(registry.Availability(modelD) == PackAvailability.ReadOnly && !usb.IsBatteryAvailable &&
            registry.Availability(modelD with { Version = new(2, 0, 0) }) == PackAvailability.Disconnected &&
            !usb.CanWriteDpiStages && !usb.CanWritePolling && usb.PollingWriteVisibility == Visibility.Collapsed &&
            usb.DpiStages.Count == 6 && usb.SummaryText.Contains("1200 × 1200") && usb.PollingRateText == "500 Hz" &&
            !await model.Refresh.ApplyProfileToDeviceAsync(usb, model.Profiles.ActiveProfileName, default), "Model D capability leak");
        await registry.UninstallAsync(modelD.Id);
        Check(((PackMouseEditor)usb.Editor).Session.Closed && mice.Rows.SequenceEqual([a, b]) && wire.Trace.Count == 11,
            "USB removal affected another pack");
        await settings.PreviewAsync(DevicePackImportQa.Sample("selector"));
        var selector = settings.Preview ?? throw new InvalidOperationException("Selector preview");
        Check(new DevicePackRow(registry, selector).Writes.Contains("当前档位") &&
            registry.Availability(selector with { Capabilities = pack.Capabilities }) == PackAvailability.Offline,
            "Selection-only admission");
        await settings.InstallPreviewAsync();
        await registry.SetEnabledAsync(selector.Id, true);
        var fixedMouse = mice.Rows.Single(row => row.Editor.Device.InstanceId == "fixture-S");
        await page.ShowDeviceAsync(fixedMouse);
        var fixedCard = model.ConnectedDevices.Single(row => row.Source == fixedMouse);
        page.SetDeviceHeader(fixedCard);
        await panel.VerifySelectionOnlyAsync();
        await Capture("selector");
        Check(model.HomeDevices.Single(row => row.Source == fixedMouse).Source == fixedCard.BatteryRow &&
            fixedCard.BatteryRow is { IsBatteryAvailable: true, BatteryText: "满电", BatteryPercent: null } &&
            fixedCard.BatteryGaugeVisibility == Visibility.Collapsed && card.BatteryGaugeVisibility == Visibility.Visible &&
            DevicesPage.DpiQaDescendants((DependencyObject)page.FindName("DeviceHeader")).OfType<TextBlock>().Any(t => t.Text == "满电"),
            "Level-only battery missing from the native header or presented as a percentage");
        var fixedSession = ((PackMouseEditor)fixedMouse.Editor).Session;
        var fixedKey = ProfileResolver.GetDeviceKey(fixedMouse.Editor.Device);
        var selected = fixedSession.State.Stages!;
        var altered = selected with { ActiveStage = 4, Stages = selected.Stages.SetItem(0, new(1, 500, 500)) };
        Check((await store.LoadAsync()).Devices[fixedKey].Viper.DpiStages is { ActiveStage: 3, Stages.Count: 4 } &&
            (await fixedSession.ApplyAsync(altered, null, "qa", () => true, default)).Error == "PackIncompatible" &&
            fixedSession.Selector!.Trace.SequenceEqual(["read:2", "select:3", "read:3"]), "Selector wrote or accepted different rows");
        await registry.SetEnabledAsync(selector.Id, false);
        await registry.SetEnabledAsync(selector.Id, true);
        fixedMouse = mice.Rows.Single(row => row.Editor.Device.InstanceId == "fixture-S");
        Check(await model.Refresh.ApplyProfileToDeviceAsync(fixedMouse, model.Profiles.ActiveProfileName, default) &&
            ((PackMouseEditor)fixedMouse.Editor).Session.Selector!.Trace.SequenceEqual(["read:2", "select:3", "read:3"]) &&
            wire.Trace.Count == 11, "Wrong selection replay or sibling write");
        await registry.UninstallAsync(selector.Id);
        await settings.PreviewAsync(DevicePackImportQa.Sample("live-dpi"));
        var live = settings.Preview ?? throw new InvalidOperationException("Current DPI preview");
        Check(new DevicePackRow(registry, live).Reads.Contains("当前 DPI") &&
            registry.Availability(pack with { Capabilities = live.Capabilities }) == PackAvailability.Offline,
            "Existing table-only mouse inherited current DPI");
        await settings.InstallPreviewAsync();
        await registry.SetEnabledAsync(live.Id, true);
        var direct = mice.Rows.Single(row => row.Editor.Device.InstanceId == "fixture-D");
        await page.ShowDeviceAsync(direct);
        page.SetDeviceHeader(new(direct));
        await Capture("live-dpi");
        Check(direct.StatusText == "只读" && direct.SummaryText == "当前 DPI · 1600 × 1200" && direct.SummaryVisibility == Visibility.Visible &&
            direct.DpiStagesVisibility == Visibility.Collapsed && direct.PollingVisibility == Visibility.Collapsed &&
            !direct.Editor.CanWrite && !model.Profiles.Snapshot().Devices.ContainsKey(ProfileResolver.GetDeviceKey(direct.Editor.Device)) &&
            !await model.Refresh.ApplyProfileToDeviceAsync(direct, model.Profiles.ActiveProfileName, default), "Invented stage or writable live DPI");
        await registry.UninstallAsync(live.Id);
        page.SelectDevice("none");
        Check(panel.DataContext is null && page.CurrentDeviceRoute().Length == 0, "Pack editor retained on navigation");
        page.Shutdown();
        await PackDpiTransactionQa.RunAsync(content, Capture);
        await HidReportDpiQa.RunAsync(content, Capture);
        await PackLightingQa.RunAsync(content, Capture);
        var offline = new OfflineMouseQa(settings, registry, content, Capture);
        await AsusRogProtocolQa.RunAsync(offline);
        await AsusScalarProtocolQa.RunAsync(offline);
        await LogitechHidPlusProtocolQa.RunAsync(offline);
        await KeyboardPackQa.RunAsync(offline);
        display += ", VIA 224 targets, CompX/M HUB power";
        await ReceiverPowerQa.RunAsync(offline);
        await MchoseMouseQa.RunAsync(offline);
        await PackMouseEditorQa.RunAsync(async editor =>
        {
            using var failed = new PackMouseViewModel(editor);
            var retry = new PackMousePanel { DataContext = failed };
            content.Content = retry;
            await Capture("unsaved");
            await retry.VerifyRetrySaveAsync();
        });
        content.Content = settings;

        var stale = old.BeginEdit();
        mice.SetLocked(true);
        mice.Refresh();
        Check(mice.Rows.Count == 0 && old.Session.Closed && !model.HomeDevices.Any(option => option.Source == a), "Lock");
        mice.SetDisplayAvailable(false);
        mice.SetLocked(false);
        Check(mice.Rows.Count == 0, "Attached during suspend");
        mice.SetDisplayAvailable(true);
        Check(mice.Rows.Count == 2 && ((PackMouseEditor)mice.Rows[0].Editor).Session.Generation > old.Session.Generation &&
            !await old.ApplyAsync(stale, null, 125) && mice.Rows[0].Editor.State.PollingRate == 500, "Old request after wake");
        var revived = ((PackMouseEditor)mice.Rows[0].Editor).Session.Fixture!;
        Check(revived.Trace.SequenceEqual(["read:3:500"]) &&
            await model.Refresh.ApplyProfileToDeviceAsync(mice.Rows[0], model.Profiles.ActiveProfileName, default) &&
            revived.Trace.SequenceEqual(["read:3:500", "table:6", "read:6:500", "rate:250", "read:6:250"]) &&
            ((PackMouseEditor)mice.Rows[1].Editor).Session.Fixture!.Trace.SequenceEqual(["read:2:500"]), "Explicit restore after wake");
        var update = AppDataPaths.Combine("sixstage-update.osdevice");
        DevicePackImportQa.WriteUpdate(update);
        await settings.PreviewAsync(update);
        await settings.InstallPreviewAsync();
        Check(mice.Rows.Count == 0 && registry.Installed.Single().PreviousVersion == pack.Version, "Update retained session");
        await registry.SetEnabledAsync(pack.Id, true);
        var illustrated = model.ConnectedDevices.Single(row => row.Source == mice.Rows[0]);
        Check(illustrated.Name == "六档测试鼠标 · A" && illustrated.ProductImage is not null &&
            illustrated.IconVisibility == Visibility.Collapsed && mice.Rows[0].Icon is not null, "Missing device image");
        var mapped = new PackMousePanel { DataContext = mice.Rows[0] };
        content.Content = new Viewbox { Child = new StackPanel { Width = 620, Margin = new(16), Spacing = 16, Children =
            { new Views.DevicePanels.ConnectedDeviceHeader { DataContext = illustrated }, mapped } } };
        mapped.UpdateLayout();
        var diagram = DevicesPage.DpiQaDescendants(mapped).OfType<MappingDeviceDiagram>().Single();
        Check(diagram.Hotspots is [{ Label: "左键" }, { Id: "secondary" }], "Button label or view");
        var button = DevicesPage.DpiQaDescendants(diagram).OfType<Button>().Single(b =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(b) == "MappingHotspot_secondary");
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
        ((Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider)peer.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke)).Invoke();
        await Capture("assets");
        Check(diagram.SelectedId == "secondary" && ((PackMouseEditor)mice.Rows[0].Editor).Session.Fixture!.Trace.Count == 1, "Map selection wrote");
        content.Content = settings;
        await registry.RollbackAsync(pack.Id);
        Check(mice.Rows.Count == 0 && registry.Installed.Single().Pack.Version == pack.Version, "Rollback");
        await registry.SetEnabledAsync(pack.Id, true);
        Check(mice.Rows.Count == 2 && mice.Rows[0].ProductImage is null, "Rollback cannot reactivate or retained image");
        await registry.SetEnabledAsync(pack.Id, false);
        await registry.UninstallAsync(pack.Id);
        Check(mice.Rows.Count == 0 && !model.ConnectedDevices.Any(row => row.Source is PackMouseViewModel), "Ghost device");
        Check((await store.LoadAsync()).Devices[key].Viper.DpiStages?.ActiveStage == 6, "Uninstall removed settings");
        await registry.InstallAsync(pack);
        Check(!registry.Installed.Single().Enabled && mice.Rows.Count == 0, "Reinstall inherited permission");
        await registry.SetEnabledAsync(pack.Id, true);
        var current = mice.Rows[0];
        Check(await model.Refresh.ApplyProfileToDeviceAsync(current, model.Profiles.ActiveProfileName, default), "Reinstall restore");
        var closing = new PackMousePanel { DataContext = current };
        content.Content = closing;
        await closing.VerifyToggleAsync(false);
        window.AppWindow.Hide();
        return display;
    }
}
#endif
