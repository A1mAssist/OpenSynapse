#if DEBUG
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private async Task RunStudioCoolingPadQaAsync(string output)
    {
        var checks = new List<string>();
        void Check(bool pass, string name)
        {
            if (!pass) throw new InvalidOperationException(name);
            checks.Add(name);
        }

        try
        {
            // Exercise discovery, the real strip codec and Studio together without opening HID.
            var key = "usb-parent:pad-A";
            var failProbe = false;
            var failWrite = false;
            var diagnostics = new List<string>();
            byte[] effect = [0, 1, 4, 2, 40, 0];
            var writes = 0;
            byte[] Reply(byte[] request)
            {
                if (request[7] == 0x0D && failProbe)
                {
                    failProbe = false;
                    throw new IOException("QA rediscovery");
                }
                if (request[7] == 0x0F && request[8] == 2)
                {
                    if (failWrite)
                    {
                        failWrite = false;
                        throw new IOException("QA strip failure");
                    }
                    writes++;
                    effect = request[9..(9 + request[6])];
                }
                byte[] args = (request[7], request[8]) switch
                {
                    (0x0D, 0x81) => [1, 5, 24],
                    (0x0D, 0x90) => [request[9], 0, 24],
                    (0x0F, 0x80) => [1, 0, 0, 0, 0],
                    (0x0F, 0x81) => [1, 1, 2, 3, 4],
                    (0x0F, 0x04 or 0x84) => [0, 1, 153],
                    (0x0F, 0x02 or 0x82) => effect,
                    _ => throw new Exception("Unexpected cooling-pad command"),
                };
                request[1] = 2;
                request[6] = (byte)args.Length;
                args.CopyTo(request, 9);
                request[89] = RazerFeatureReport.CalculateCrc(request);
                return request;
            }

            var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(Reply);
            var pathOnly = new RazerCoolingPadService(transport, "qa-path", TimeSpan.Zero) { PhysicalDeviceKey = "qa-path" };
            var target = new RazerCoolingPadStudioTarget("qa", pathOnly, "pad");
            Check(target.Matches(pathOnly) && !target.Matches(new RazerCoolingPadService(transport, "qa-path", TimeSpan.Zero)
                { PhysicalDeviceKey = "qa-path" }), "A HID path alone cannot transfer ownership");
            RazerCoolingPadService? live = null;
            using var pad = new RazerCoolingPadViewModel(_ => Task.FromResult(live = key.Length == 0 ? null :
                new RazerCoolingPadService(transport, "qa-path", TimeSpan.Zero, diagnostics.Add) { PhysicalDeviceKey = key }));
            await pad.RefreshAsync();
            var first = live!;
            await using var router = pad.CreateStudioRouter();
            await router.ApplyAsync(TimeSpan.Zero);
            Check(writes == 0, "No frame before the first Studio snapshot");
            router.Update(_ => [new StudioLayerRender(new StudioEffectParams
                { Effect = StudioEffectKind.Solid, Primary = new StudioRgb(0, 255, 0) }, null, 100, StudioBlendMode.Normal)]);
            await router.ApplyAsync(TimeSpan.Zero);
            await router.ApplyAsync(TimeSpan.FromSeconds(1));
            Check(writes == 1 && effect is [0, 1, 1, 0, 0, 1, 0, 255, 0] && pad.IsStudioOwned && !pad.CanSelectLighting,
                "One verified colour, no duplicate or competing card edit");
            Check(diagnostics.Any(line => line.Contains("class=0x0F")) == LocalDiagnosticLog.TraceSuccessfulHidRequests &&
                diagnostics.Any(line => line.Contains("class=0x0D")), "Only trace mode logs routine lighting requests; fan logs remain");
            failProbe = true;
            await pad.RefreshAsync();
            await router.ApplyAsync(TimeSpan.FromSeconds(2));
            Check(first != live && first.LightingRetired && pad.IsStudioOwned && writes == 2,
                "Rediscovery re-arms the same pad without dropping ownership");
            var before = transport.Requests.Count;
            try { await first.SetLightingAsync(60, 3, 0, 0, []); }
            catch (OperationCanceledException) when (first.LightingRetired) { }
            Check(before == transport.Requests.Count, "Retired service sends neither a write nor a rollback");
            failWrite = true;
            await router.SetTargetsAsync([]);
            Check(pad.IsStudioOwned && diagnostics.Any(line => line.Contains("command=0x02: QA strip failure")),
                "Failed restoration is logged and kept for retry");
            await router.RefreshAsync();
            Check(effect is [0, 1, 4, 2, 40, 0] && pad.CanSelectLighting && pad.LightingBrightness == 60,
                "Deselection restores the original wave, direction, speed and brightness");

            await router.SetTargetsAsync(null);
            await router.ApplyAsync(TimeSpan.FromSeconds(3));
            var lastFrame = effect;
            key = "";
            failProbe = true;
            await pad.RefreshAsync();
            await router.StopAsync();
            var atStop = writes;
            key = "usb-parent:pad-B";
            effect = [0, 1, 3, 0, 0, 0];
            await pad.RefreshAsync();
            Check(writes == atStop && pad.CanSelectLighting, "A different pad reusing the path receives no restoration");
            key = "usb-parent:PAD-A";
            effect = lastFrame;
            failProbe = true;
            await pad.RefreshAsync();
            Check(writes == atStop + 1 && effect is [0, 1, 4, 2, 40, 0] && !router.OwnedInstanceIds.Any(),
                "Offline Stop hands the strip back when the original pad returns");
            await CheckCoolingPadCanvasAsync(pad.CreateStudioOption(), output, Check);
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { status = "passed", checks }));
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { status = "failed", checks, error = error.ToString() }));
        }
        finally
        {
            _studioScopeQaWindow?.Close();
            Exit();
        }
    }

    private async Task CheckCoolingPadCanvasAsync(StudioDeviceOption option, string output, Action<bool, string> check)
    {
        using var vm = new LightingStudioViewModel(new StudioScopeQaController(), () => [], () => [option]);
        vm.RefreshDevices();
        var visual = vm.DeviceVisuals.Single();
        check(vm.DeviceVisual is { UsesSvg: true } && visual.UsesSvg &&
            visual.Paths.All(p => p.Id != "bg") &&
            visual.Paths.Any(p => p is { Role: StudioSvgRole.Product, Id: "Base_Fill", Fill: not null }) &&
            visual.Paths.Single(p => p.Role == StudioSvgRole.Led).Data.Count(c => c == 'M') == 18 &&
            visual.Layout is { MatrixRows: 1, MatrixColumns: 1, Leds.Count: 1 } &&
            visual.Leds.Single().CenterY > visual.Height * 0.9,
            "Packaged pad SVG maps all 18 bottom segments to one output cell");

        var canvas = new StudioCanvas { Devices = [visual], RequestedTheme = ElementTheme.Dark };
        var loaded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        canvas.Loaded += (_, _) => loaded.TrySetResult();
        _studioScopeQaWindow = new Window { Content = canvas };
        var window = _studioScopeQaWindow.AppWindow;
        window.IsShownInSwitchers = false;
        window.Move(new global::Windows.Graphics.PointInt32(-20000, -20000));
        window.Resize(new global::Windows.Graphics.SizeInt32(1080, 840));
        window.Show(false);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(5));
        canvas.Refresh();
        canvas.UpdateLayout();
        canvas.FitToView();
        canvas.CancelPendingZoomView();
        canvas.SetFrame([new StudioRgb(0, 255, 0)], 1, 1);
        var first = canvas.DebugFirstLedColor;
        canvas.SetFrame([new StudioRgb(35, 225, 130)], 1, 1);
        canvas.SelectAll();
        check(canvas.DebugLedCount == 1 && canvas.Selection.Count == 1 && canvas.DebugFirstLedColor != first,
            "WinUI selects and recolours the whole strip as one zone");
        canvas.ClearSelection();
        await Task.Delay(150);
        var zoom = canvas.ZoomPercent / 100;
        var offset = canvas.DebugViewOffset;
        check(canvas.TryGetPlacement(visual.InstanceId, out var x, out var y) &&
            x * zoom >= offset.X && (x + visual.Width) * zoom <= offset.X + canvas.ActualWidth &&
            y * zoom >= offset.Y && (y + visual.Height) * zoom <= offset.Y + canvas.ActualHeight,
            "Entire cooling pad fits the Studio viewport");
        await CaptureElementAsync(canvas, Path.ChangeExtension(output, ".png"), (int)canvas.ActualWidth, (int)canvas.ActualHeight);
        await CheckStudioDeviceFocusAsync(option, output, check);
    }

    private async Task CheckStudioDeviceFocusAsync(StudioDeviceOption pad, string output, Action<bool, string> check)
    {
        var blade = new StudioDeviceOption("Blade 16", null, "blade", 0x029F, 6, 16, IsBlade: true);
        var keyboard = new StudioDeviceOption("BlackWidow V4 Mini", null, "keys", 0x02BA, 6, 16);
        var page = new LightingStudioPage { RequestedTheme = ElementTheme.Dark };
        page.Initialize(new StudioScopeQaController(), () => [], () => [pad, blade, keyboard]);
        using var vm = page.ViewModel!;
        _studioScopeQaWindow!.Content = page;
        _studioScopeQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1600, 1000));
        page.OnNavigatedTo();
        vm.ToggleEditing();
        await Task.Delay(200);
        var canvas = (StudioCanvas)page.FindName("DeviceCanvas");
        async Task CheckLayoutAsync(string label)
        {
            // A profile change queues one preview frame for all layout edits.
            for (var i = 0; i < 100 && canvas.Profile != vm.Profile; i++) await Task.Delay(10);
            check(canvas.Profile == vm.Profile && vm.Profile!.Devices.All(p =>
                canvas.TryGetPlacement(p.InstanceId, out var x, out var y) && x == p.X && y == p.Y), label);
        }

        var selector = (ComboBox)page.FindName("StudioDeviceSelector");
        var button = (Button)page.FindName("RotateDeviceButton");
        var rotate = (IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke);
        var padId = pad.EffectiveInstanceId!;
        selector.SelectedItem = blade;
        canvas.DebugMoveDevice("keys", 0, 0);
        check(selector.SelectedItem == keyboard && canvas.DebugFrontDevice == "keys" && vm.Profile!.Devices.Count == 0,
            "Move-tool click selects without snapping or saving a placement");
        canvas.DebugPickLed("blade");
        canvas.DebugPickLed("keys", additive: true);
        check(canvas.Selection.Count == 2 && vm.SelectedDevice == blade && canvas.DebugFrontDevice == "blade",
            "Additive selection preserves the active device");
        canvas.DebugMoveDevice(padId, 160, 0);
        check(vm.SelectedDevice == pad && canvas.DebugFrontDevice == padId && vm.Profile!.Devices.Single().InstanceId == padId,
            "The dragged pad stays selected and in front after release");
        foreach (var device in new[] { keyboard, pad, blade })
        {
            var id = device.EffectiveInstanceId!;
            if (device == pad) canvas.DebugClickBody(id);
            else canvas.DebugPickLed(id);
            check(selector.SelectedItem == device && vm.DeviceVisual?.InstanceId == id, $"Canvas selects {id} in the picker");
            rotate.Invoke();
            await Task.Delay(60);
            check(canvas.DebugFrontDevice == id && vm.Profile!.Devices.Single(p => p.InstanceId == id).Rotation == 90,
                $"Rotate targets {id} and preserves its stacking order");
        }
        vm.MoveDevice("blade", 4800, 4800);
        vm.MoveDevice("keys", 4800, 4800);
        vm.MoveDevice(padId, 5400, 4800);
        await vm.SaveAsync();
        check(await vm.LoadAsync() && vm.Profile!.Devices.Count == 3 && vm.Profile.Devices.All(p => p.Rotation == 90),
            "Three independent rotations survive save and reload");
        await CheckLayoutAsync("Reloaded canvas positions match the saved overlap");
        canvas.DebugMoveDevice("keys", 160, 0);
        check(canvas.TryGetPlacement("keys", out var movedX, out _) && movedX != 4800, "Drag moved the keyboard");
        vm.Undo();
        await CheckLayoutAsync("Undo restores the overlap on the canvas");
        foreach (var device in new[] { keyboard, blade })
        {
            selector.SelectedItem = device;
            check(vm.SelectedDevice == device && canvas.DebugPenTarget("keys") == device.EffectiveInstanceId,
                $"Overlapping pen hit follows the picker: {device.Name}");
        }
        // Reproduce the reported overlap with the packaged artwork rather than the QA grids.
        using var layouts = new StudioDeviceVisualLoader();
        foreach (var option in new[] { blade, keyboard })
        {
            var old = vm.DeviceVisuals.Single(v => v.InstanceId == option.InstanceId);
            vm.DeviceVisuals[vm.DeviceVisuals.IndexOf(old)] = layouts.LoadOfflineVisual(
                option.ProductId, old.InstanceId, option.Name) ?? throw new InvalidOperationException(option.Name);
        }
        vm.MoveDevice("keys", 3600, 4800);
        vm.MoveDevice(padId, 4920, 4800);
        await vm.SaveAsync();
        check(await vm.LoadAsync(), "Reload overlapping artwork");
        await CheckLayoutAsync("Overlapping artwork uses the reloaded placements");
        foreach (var device in new[] { pad, blade })
        {
            selector.SelectedItem = device;
            check(canvas.DebugFrontDevice == device.EffectiveInstanceId, $"Picker brings {device.Name} to front");
            await Task.Delay(200);
            await CaptureElementAsync(canvas, Path.ChangeExtension(output, device == pad ? ".pad.png" : ".blade.png"),
                (int)canvas.ActualWidth, (int)canvas.ActualHeight);
        }
        page.OnNavigatedFrom();
    }
}
#endif
