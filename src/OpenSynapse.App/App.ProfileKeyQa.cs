#if DEBUG
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchProfileKeyQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_KEY_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Profile key QA requires an isolated instance.");
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 12,
            Background = (Brush)Resources["CanvasBrush"] };
        var status = new TextBlock { Text = "LOADING", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaProfileKeyResult");
        root.Children.Add(status);
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Profile Key QA", Content = root };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(800, 760));
        _settingAutoApplyQaWindow.Activate();
        _ = LoadAsync();
        return true;

        async Task LoadAsync()
        {
            try
            {
                var store = new ProfileStore();
                var main = new MainViewModel(DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
                    DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
                    DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
                    profileStore: store, macroInputSink: new KeypadQaSink(),
                    razerHidDeviceService: new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, new ProfileSwitchQaTransport()),
                    liteMode: true);
                var document = ProfileDocument.CreateDefault();
                ProfileCatalog.Rename(document, document.ActiveProfileName, "日常配置");
                ProfileCatalog.Create(document, "全宏配置");
                typeof(MainViewModel).GetField("_profile", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, document);
                await store.SaveAsync(document);
                main.Macros.SetMacroDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
                main.Profiles.RefreshProfileState();
                CheckDiagnosticAttribution(main);
                var keyboard = Environment.GetEnvironmentVariable("OPENSSYNAPSE_PROFILE_KEY_QA_KEYBOARD") == "1";
                ushort productId = keyboard ? (ushort)0x02A7 : (ushort)0x00B9;
                byte buttonId = keyboard ? (byte)0x70 : (byte)4;
                var transport = new MappingReviewQaTransport([buttonId]);
                if (keyboard)
                    await transport.SetAssignmentAsync(buttonId, 0, RazerHidMappingFunctions.MacroTypeI, [0, 1, 1]);
                var mapping = new RazerHidMappingViewModel(transport, true,
                    productId: productId, softwareProfiles: () => ProfileCatalog.GetNames(document),
                    deviceKind: keyboard ? RazerMappingDeviceKind.Keyboard : RazerMappingDeviceKind.Mouse,
                    actionCatalog: keyboard ? new RazerKeyboardMappingActionCatalog(productId) : null,
                    localMacros: () => document.Profiles[document.ActiveProfileName].Macros,
                    systemMacros: () => main.Macros.SystemShortcuts,
                    softwareTriggerResolver: id => keyboard ? RazerKeyboardMacroTriggerResolver.Resolve(id, productId)
                        : new MacroInput { Kind = MacroInputKind.RazerKey,
                        DeviceId = 0x00B9, RazerKeyCode = 57, InstanceId = "qa-profile-key" },
                    softwareTriggerBinder: main.Macros.TryApplyMacroBindingAsync,
                    softwareTriggerClearer: main.Macros.TryClearMacroTriggerAsync)
                    { DeviceInstanceId = "qa-profile-key" };
                await mapping.ReadAsync();
                mapping.Rows.Single(row => row.ButtonId == buttonId).UseSoftwareProfile("全宏配置");
                var view = new RazerMappingView();
                var editor = (FrameworkElement)((DataTemplate)view.Resources["MappingEditorTemplate"]).LoadContent();
                editor.DataContext = mapping.Rows.Single(row => row.ButtonId == buttonId);
                root.Children.Add(editor);
                var save = new Button { Content = "保存并验证往返切换", Style = (Style)Resources["PrimaryButtonStyle"] };
                AutomationProperties.SetAutomationId(save, "QaProfileKeySave");
                root.Children.Add(save);
                save.Click += async (_, _) =>
                {
                    try
                    {
                        save.IsEnabled = false;
                        await mapping.ApplyAsync();
                        Check(!mapping.HasError, mapping.ErrorText);
                        if (keyboard)
                        {
                            await mapping.ApplyAsync();
                            Check(!mapping.HasError, mapping.ErrorText);
                            var binding = main.Macros.SystemShortcuts.Single().AllTriggers.Single().SoftwareBinding!;
                            Check(binding.OriginalFunctionId == RazerHidMappingFunctions.MacroTypeI &&
                                binding.OriginalData.SequenceEqual(new byte[] { 0, 1, 1 }),
                                "Saving the keyboard binding twice lost its original firmware assignment.");
                        }
                        var runtime = (MacroRuntime)typeof(MacroWorkspace)
                            .GetField("_macroRuntime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main.Macros)!;
                        await TriggerAsync();
                        Check(main.Profiles.ActiveProfileName == "全宏配置", "First switch did not reach the selected profile.");
                        await mapping.ReadAsync();
                        mapping.Rows.Single(row => row.ButtonId == buttonId).UseSoftwareProfile("日常配置");
                        await mapping.ApplyAsync();
                        Check(!mapping.HasError, mapping.ErrorText);
                        await TriggerAsync();
                        Check(main.Profiles.ActiveProfileName == "日常配置", "Return switch failed.");
                        Check((await store.LoadAsync()).ActiveProfileName == "日常配置", "Active profile was not saved.");
                        await mapping.ReadAsync();
                        editor.DataContext = mapping.Rows.Single(row => row.ButtonId == buttonId);
                        status.Text = "PASS: named target, save, runtime dispatch, round trip, reload";

                        async Task TriggerAsync()
                        {
                            if (!keyboard)
                            {
                                await Task.Run(() => runtime.PlayAsync(main.Macros.SystemShortcuts.Single()));
                                return;
                            }
                            var assignment = await transport.GetAssignmentAsync(buttonId, 0);
                            Check(assignment.FunctionId == RazerHidMappingFunctions.KeyCode &&
                                assignment.Data.SequenceEqual(new byte[] { 0, 58 }),
                                "F1 still runs the old firmware assignment instead of reporting F1.");
                            var input = RazerKeyboardMacroTriggerResolver.Resolve(buttonId, productId)!;
                            var handle = typeof(MacroRuntime).GetMethod("HandleInput", BindingFlags.Instance | BindingFlags.NonPublic)!;
                            Check((bool)handle.Invoke(runtime, [new MacroInputEvent(input, true, Environment.TickCount64)])!,
                                "The saved F1 profile trigger did not match the physical key.");
                            var completion = (Task)typeof(MacroRuntime)
                                .GetField("_profileSwitchCompletion", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runtime)!;
                            await completion.WaitAsync(TimeSpan.FromSeconds(5));
                            Check((bool)handle.Invoke(runtime, [new MacroInputEvent(input, false, Environment.TickCount64)])!,
                                "The profile switch lost the F1 release.");
                        }
                    }
                    catch (Exception error) { status.Text = "FAIL " + error; }
                    finally { save.IsEnabled = true; }
                };
                _settingAutoApplyQaWindow.Closed += async (_, _) => await main.DisposeAsync();
                Localized.RefreshTree(root);
                status.Text = "READY";
            }
            catch (Exception error) { status.Text = "FAIL " + error; }
        }

        static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        static void CheckDiagnosticAttribution(MainViewModel main)
        {
            var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00AB)!;
            RazerHidDeviceConnection Mouse(string instance) => new(definition, @"\\?\hid#vid_1532&pid_00ab#" + instance,
                instance, RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>(),
                new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
            var first = Mouse("first");
            var second = Mouse("second");
            main.RazerHid.Devices.Add(new(first));
            main.RazerHid.Devices.Add(new(second));
            const string mismatch = "DPI mismatch: expected 800 × 800, read 1600 × 1600";
            const string knownUriError = "Polling readback failed";
            var telemetry = new RazerDeviceTelemetry(null, null, null, null, null, null, null, null, null, null, [], DateTimeOffset.UtcNow);
            main.Diagnostics.Rebuild(DeviceSnapshot.Empty(), telemetry, [
                AppStrings.FormatText("ProfileApplyError", $"{second.DevicePath}/mouse.dpi: {mismatch}"),
                $"opensynapse://1532/00AB/first/mouse.polling：{knownUriError}",
                AppStrings.FormatText("ProfileApplyError", @"\\?\hid#unknown/mouse.dpi：offline"),
                "unknown source: read failed",
            ]);
            var mice = main.Diagnostics.Rows.Where(row => row.Device == definition.DisplayName).ToArray();
            Check(mice.Length == 2 && mice[0].Issues.Single().Detail == knownUriError && mice[1].Issues.Single().Detail == mismatch,
                "Raw HID and structured profile failures must reach their respective 00AB, with both DPI values intact.");
            Check(main.Diagnostics.Rows.Single(row => row.Device == AppStrings.Text("Text_CAF15352")).Issues.Count == 2 &&
                main.Diagnostics.Rows.All(row => row.Device != "Razer Blade"), "Unattributed failures must use the neutral device group.");
            main.RazerHid.Devices.RemoveAt(1);
            main.Diagnostics.Rebuild(DeviceSnapshot.Empty(), telemetry, ["opensynapse://1532/00AB/missing/mouse.dpi: offline"]);
            Check(main.Diagnostics.Rows.Single(row => row.Device == definition.DisplayName).Issues.Count == 0 &&
                main.Diagnostics.Rows.Single(row => row.Device == AppStrings.Text("Text_CAF15352")).Issues.Count == 1,
                "An unknown instance cannot borrow another mouse's diagnostic card.");
            main.RazerHid.Devices.Clear();
        }
    }
}
#endif
