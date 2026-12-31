#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.App.Views.DevicePanels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _mappingDiagramQaWindow;

    private bool TryLaunchMappingDiagramQa()
    {
        var mode = Environment.GetEnvironmentVariable("OPENSSYNAPSE_MAPPING_DIAGRAM_QA");
        if (mode is not ("pod" or "analog" or "gamepad" or "keys")) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Mapping diagram QA requires an isolated instance.");
        if (mode == "analog") return LaunchAnalogMappingDiagramQa();
        if (mode == "keys") return LaunchKeyEditorQa();
        if (mode == "gamepad") return LaunchGamepadMappingDiagramQa();
        var document = ProfileDocument.CreateDefault();
        var saves = 0;
        var model = new RazerLaylaViewModel(new RazerBleDevice("qa-layla", "Control Pod", 0x0566),
            () => document, _ => { saves++; return Task.FromResult(false); }, null);
        var bindings = RazerLaylaMappings.Defaults();
        var options = bindings.Values.Distinct().Select(binding =>
            new RazerLaylaActionOption(binding.Action.ToString(), binding)).ToArray();
        foreach (var (input, binding) in bindings) model.Rows.Add(new(input, options, binding));
        model.SelectedRow = model.Rows[0];
        var result = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(result, "QaDiagramResult");
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RazerLaylaViewModel.SelectedRow))
                result.Text = "SELECTED " + model.SelectedRow?.Input;
        };
        var verify = new Button { Content = "Verify gesture drafts" };
        AutomationProperties.SetAutomationId(verify, "QaDiagramVerify");
        verify.Click += (_, _) =>
        {
            var row = model.SelectedRow!;
            row.Selected = options.First(option => option != row.Selected);
            var draft = row.Selected;
            foreach (var gesture in model.Rows) model.SelectedRow = gesture;
            model.SelectedRow = row;
            result.Text = ReferenceEquals(draft, row.Selected) && saves == 0 &&
                model.TopRows.Count == 4 && model.DialRows.Count == 2 && model.SourceRows.Count == 2
                ? "PASS Pod selection retains drafts; no save or device IO" : "FAIL gesture selection";
        };
        var root = new StackPanel { Spacing = 12, Padding = new Thickness(24), Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(verify);
        root.Children.Add(result);
        root.Children.Add(new RazerLaylaPanel { DataContext = model });
        _mappingDiagramQaWindow = new Window { Title = "Mapping diagram QA", Content = new ScrollViewer { Content = root } };
        _mappingDiagramQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1320, 1020));
        _mappingDiagramQaWindow.Closed += async (_, _) => await model.DisposeAsync();
        _mappingDiagramQaWindow.Activate();
        return true;
    }

    private bool LaunchAnalogMappingDiagramQa()
    {
        var result = new TextBlock { Text = "Loading keyboard", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(result, "QaDiagramResult");
        var verify = new Button { Content = "Verify keyboard selection", IsEnabled = false };
        AutomationProperties.SetAutomationId(verify, "QaDiagramVerify");
        var root = new StackPanel { Spacing = 12, Padding = new Thickness(24), Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(verify);
        root.Children.Add(result);
        _mappingDiagramQaWindow = new Window { Title = "Mapping diagram QA", Content = new ScrollViewer { Content = root } };
        _mappingDiagramQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1320, 1100));
        _mappingDiagramQaWindow.Activate();
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
        {
            try
            {
                var model = await RazerHidDeviceViewModel.CreateAnalogJoystickSelectionPreviewAsync();
                model.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(RazerHidDeviceViewModel.SelectedAnalogJoystickKeyId))
                        result.Text = "SELECTED " + model.SelectedAnalogJoystickKeyId;
                };
                root.Children.Add(new AnalogKeyEditor { DataContext = model });
                _mappingDiagramQaWindow.Closed += async (_, _) => await model.DisposeAsync();
                verify.Click += async (_, _) =>
                {
                    try
                    {
                        await RazerHidDeviceViewModel.VerifyAnalogJoystickSelectionAsync();
                        result.Text = "PASS analog stable keys, drafts, presets, unsupported key, readback; no automatic writes";
                    }
                    catch (Exception exception) { result.Text = "FAIL " + exception.Message; }
                };
                verify.IsEnabled = true;
                result.Text = "READY";
            }
            catch (Exception exception) { result.Text = "FAIL " + exception.Message; }
        });
        return true;
    }

    private bool LaunchKeyEditorQa()
    {
        var product = ushort.TryParse(Environment.GetEnvironmentVariable("OPENSSYNAPSE_MAPPING_DIAGRAM_QA_PID"),
            System.Globalization.NumberStyles.HexNumber, null, out var parsed) ? parsed : (ushort)0x02A7;
        var keyboard = RazerKeyboardService.GetAnalogLayout(product) is not null;
        var transport = new MappingReviewQaTransport([18, 31], analog: true);
        var mapping = new RazerHidMappingViewModel(transport, true, productId: product,
            deviceKind: RazerMappingDeviceKind.Keyboard, actionCatalog: new RazerKeyboardMappingActionCatalog(product));
        var hid = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport();
        object device = keyboard ? RazerKeyboardViewModel.CreateKeyEditorPreview(mapping, product) :
            RazerHidDeviceViewModel.CreateAnalogJoystickSelectionQaModel(hid, mapping);
        var page = keyboard ? new DevicesPage(null) : new DevicesPage();
        var (panel, view) = keyboard ? (null, null) : page.DetachHidKeyEditorPreview();
        if (!keyboard) page.Shutdown();
        var result = new TextBlock { Text = "Loading keyboard", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(result, "QaDiagramResult");
        var root = new StackPanel { Spacing = 12, Padding = new Thickness(24), Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(result);
        root.Children.Add(keyboard ? page : panel!);
        _mappingDiagramQaWindow = new Window { Title = $"Key editor QA {product:X4}", Content = new ScrollViewer { Content = root } };
        _mappingDiagramQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1230, 1030));
        var output = Environment.GetEnvironmentVariable("OPENSSYNAPSE_KEY_EDITOR_QA_RESULT");
        _mappingDiagramQaWindow.Closed += async (_, _) =>
        {
            if (keyboard) page.Shutdown();
            if (device is IAsyncDisposable disposable) await disposable.DisposeAsync();
        };
        root.Loaded += async (_, _) =>
        {
            try
            {
                StackPanel? deadZone = null;
                Views.DevicePanels.KeyboardPresetPanel? presets = null;
                if (device is RazerKeyboardViewModel manual)
                {
                    var (devicePanel, sections, cache) = page.OpenPanelQa("keyboard");
                    devicePanel.DataContext = manual;
                    sections.SetContext("qa-trigger-only");
                    sections.Select("DeviceGroupKeys");
                    deadZone = (StackPanel?)cache.Loaded("KeyboardDeadZone");
                    presets = (Views.DevicePanels.KeyboardPresetPanel?)cache.Loaded("KeyboardPresetProfiles");
                    panel = (StackPanel?)cache.Loaded("KeyboardKeyEditor") ??
                        throw new InvalidOperationException("The trigger-only card was not loaded.");
                    view = panel.Children.OfType<RazerMappingView>().Single();
                    for (var i = 0; i < 150 && mapping.KeyboardLayout is null; i++) await Task.Delay(100);
                    view.VerifyTriggerOnlyDiagram();
                    if (transport.Reads != 0 || mapping.IsLoaded)
                        throw new InvalidOperationException("The trigger-only editor read the mapping table.");
                    await CaptureAsync(panel);
                    manual.EnableKeyEditorMappingPreview();
                    view.ExpandEditor();
                }
                else panel!.DataContext = device;
                for (var i = 0; i < 150 && (!mapping.IsLoaded || mapping.KeyboardLayout is null); i++) await Task.Delay(100);
                var reads = transport.Reads;
                view!.VerifySharedKeys();
                if (device is RazerKeyboardViewModel { Analog: { } editor })
                {
                    await editor.LoadAsync();
                    if (!editor.CanEditActuation || !editor.CanEditRapidTrigger || !editor.CanApplySnapTap ||
                        !editor.CanEditContinuous || !editor.CanEditDeadZone || editor.SnapTapPairs.Count != 1)
                        throw new InvalidOperationException("Missing trigger controls: " + editor.StatusText);
                }
                view.VerifyRapidTriggerPreview();
                await Task.Delay(500);
                if (transport.Writes != 0 || transport.Reads != reads || hid.Requests.Count != 0)
                    throw new InvalidOperationException("Switching editors contacted hardware.");
                if (device is RazerKeyboardViewModel keyboardDevice)
                {
                    if (deadZone?.Children.OfType<Controls.SegmentedControl>().SingleOrDefault() is not
                        { IsEnabled: true, SelectedIndex: 1 } selector || deadZone.ActualHeight <= 0)
                        throw new InvalidOperationException("The dead-zone card is not usable independently of the key editor.");
                    await CaptureElementAsync(deadZone, Path.Combine(OpenSynapse.Core.Storage.AppDataPaths.Root, "dead-zone.png"),
                        (int)Math.Ceiling(deadZone.ActualWidth), (int)Math.Ceiling(deadZone.ActualHeight));
                    await keyboardDevice.VerifyDeadZoneQaAsync();
                    if (selector.SelectedIndex != 2) throw new InvalidOperationException("Dead-zone readback did not reach the selector.");
                    if (product == 0x02D0)
                    {
                        await keyboardDevice.LoadPresetProfilesAsync(default);
                        if (presets?.PresetSelector is not
                            { IsEnabled: true, SelectedIndex: 3 } presetSelector || presets.ActualHeight <= 0)
                            throw new InvalidOperationException("The onboard preset selector is not usable.");
                        await CaptureElementAsync(presets, Path.Combine(OpenSynapse.Core.Storage.AppDataPaths.Root, "presets.png"),
                            (int)Math.Ceiling(presets.ActualWidth), (int)Math.Ceiling(presets.ActualHeight));
                        await keyboardDevice.VerifyOnboardPresetsQaAsync();
                        if (presetSelector.SelectedIndex != 5) throw new InvalidOperationException("Hardware slot did not reach the preset selector.");
                    }
                }
                else await CaptureAsync(panel!);
                result.Text = $"PASS {product:X4} · shared diagram, drafts, dead-zone / preset guards where supported";
            }
            catch (Exception exception) { result.Text = "FAIL " + exception; }
            if (!string.IsNullOrEmpty(output))
            {
                await File.WriteAllTextAsync(output, result.Text);
                Exit();
            }
        };
        if (string.IsNullOrEmpty(output)) _mappingDiagramQaWindow.Activate();
        else
        {
            var window = _mappingDiagramQaWindow.AppWindow;
            window.IsShownInSwitchers = false;
            window.Move(new(-20000, -20000));
            window.Show(false);
        }
        return true;

        static async Task CaptureAsync(StackPanel panel)
        {
            panel.UpdateLayout();
            await CaptureElementAsync(panel, Path.Combine(OpenSynapse.Core.Storage.AppDataPaths.Root, "keys.png"),
                (int)Math.Ceiling(panel.ActualWidth), (int)Math.Ceiling(panel.ActualHeight));
        }
    }

    private bool LaunchGamepadMappingDiagramQa()
    {
        var pid = ushort.TryParse(Environment.GetEnvironmentVariable("OPENSSYNAPSE_MAPPING_DIAGRAM_QA_PID"),
            System.Globalization.NumberStyles.HexNumber, null, out var parsed) ? parsed : (ushort)0x0A4C;
        var model = RazerGamepadViewModel.CreateMappingPreview(pid);
        var result = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(result, "QaDiagramResult");
        model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RazerGamepadViewModel.SelectedMappingButton))
                result.Text = "SELECTED " + model.SelectedMappingButton?.ButtonId;
        };
        var verify = new Button { Content = "Verify controller drafts" };
        AutomationProperties.SetAutomationId(verify, "QaDiagramVerify");
        verify.Click += (_, _) =>
        {
            try
            {
                RazerGamepadViewModel.VerifyMappingSelectionPreview();
                if (model.MappingPreviewIoCount != 0) throw new InvalidOperationException("Selection contacted a device.");
                result.Text = "PASS controller inputs, drafts, refresh, variants, fallback; no device IO";
            }
            catch (Exception exception) { result.Text = "FAIL " + exception.Message; }
        };
        var root = new StackPanel { Spacing = 12, Padding = new Thickness(24), Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(verify);
        root.Children.Add(result);
        root.Children.Add(new RazerGamepadMappingPanel { DataContext = model });
        _mappingDiagramQaWindow = new Window { Title = "Mapping diagram QA", Content = new ScrollViewer { Content = root } };
        _mappingDiagramQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1680, 1200));
        _mappingDiagramQaWindow.Activate();
        return true;
    }
}
#endif
