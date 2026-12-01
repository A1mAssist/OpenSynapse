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
                var mapping = new RazerHidMappingViewModel(new MappingReviewQaTransport([4]), true,
                    productId: 0x00B9, softwareProfiles: () => document.Profiles.Keys.ToArray(),
                    localMacros: () => document.Profiles[document.ActiveProfileName].Macros,
                    systemMacros: () => main.Macros.SystemShortcuts,
                    softwareTriggerResolver: _ => new MacroInput { Kind = MacroInputKind.RazerKey,
                        DeviceId = 0x00B9, RazerKeyCode = 57, InstanceId = "qa-profile-key" },
                    softwareTriggerBinder: main.Macros.TryApplyMacroBindingAsync,
                    softwareTriggerClearer: main.Macros.TryClearMacroTriggerAsync)
                    { DeviceInstanceId = "qa-profile-key" };
                await mapping.ReadAsync();
                mapping.Rows.Single().UseSoftwareProfile("全宏配置");
                var view = new RazerMappingView();
                var editor = (FrameworkElement)((DataTemplate)view.Resources["MappingEditorTemplate"]).LoadContent();
                editor.DataContext = mapping.Rows.Single();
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
                        var runtime = (MacroRuntime)typeof(MacroWorkspace)
                            .GetField("_macroRuntime", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main.Macros)!;
                        await Task.Run(() => runtime.PlayAsync(main.Macros.SystemShortcuts.Single()));
                        Check(main.Profiles.ActiveProfileName == "全宏配置", "First switch did not reach the selected profile.");
                        await mapping.ReadAsync();
                        mapping.Rows.Single().UseSoftwareProfile("日常配置");
                        await mapping.ApplyAsync();
                        Check(!mapping.HasError, mapping.ErrorText);
                        await Task.Run(() => runtime.PlayAsync(main.Macros.SystemShortcuts.Single()));
                        Check(main.Profiles.ActiveProfileName == "日常配置", "Return switch failed.");
                        Check((await store.LoadAsync()).ActiveProfileName == "日常配置", "Active profile was not saved.");
                        await mapping.ReadAsync();
                        editor.DataContext = mapping.Rows.Single();
                        status.Text = "PASS: named target, save, runtime dispatch, round trip, reload";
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
    }
}
#endif
