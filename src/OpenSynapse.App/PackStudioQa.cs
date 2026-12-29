#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.DevicePacks;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

internal static class PackStudioQa
{
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("Pack Studio: " + label);
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static TaskCompletionSource<byte[]> Frame() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static async Task RunAsync(ContentControl host, Func<string, Task> capture, PackMouseEditor editor)
    {
        var port = editor.Session.Light!;
        var baseline = port.Preset;
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00CD)!;
        var mouse = new RazerHidDeviceConnection(definition, "qa-mouse", "qa-mouse", RazerHidEndpointState.Resolved,
            RazerHidDeviceService.GetCapabilities(definition), RazerHidDeviceService.GetLightingZoneCapabilities(definition), null);
        var hid = Frame();
        var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(report =>
        {
            if (report[7] == 0x0F && report[8] == 3 && report[13] == 12) Volatile.Read(ref hid).TrySetResult(report[14..17]);
            report[1] = 2;
            return report;
        });
        var router = new StudioHidOutputRouter(new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport), () => [mouse]);
        var thirdParty = StudioDeviceOption.PackOptions([editor]).Single();
        var razer = new StudioDeviceOption("Razer", null, mouse.InstanceId, 0x00CD, 1, 13, Category: "mouse");
        var options = new List<StudioDeviceOption> { thirdParty, razer };
        using var vm = new LightingStudioViewModel(null, () => [], () => options, router, restoreAfterExternal: _ => Task.CompletedTask);
        var deadline = TimeSpan.FromSeconds(4);
        vm.RefreshDevices();
        var visual = vm.DeviceVisuals.Single(v => v.InstanceId == port.Id);
        Check(visual.Leds.Count == 4 && vm.CanApply && vm.GetOutputChoices().Count == 2, "missing or dense layout");
        vm.SetPrimaryColor("#162C42");
        await vm.ApplySelectedAsync([mouse.InstanceId]);
        Check(await hid.Task.WaitAsync(deadline) is [22, 44, 66] && !port.Owned && port.Frame is null, "unselected output");
        var solid = Frame();
        port.Presented = (_, frame) => solid.TrySetResult(frame);
        await vm.ApplySelectedAsync([port.Id]);
        var bytes = await solid.Task.WaitAsync(deadline);
        Check(bytes is [44,22,66, 44,22,66, 44,22,66, 44,22,66] && router.OwnedInstanceIds.Count == 0,
            $"single port GRB {string.Join(',', bytes)} or scope change");

        vm.Profile!.Items[0].Params.Effect = StudioEffectKind.Wave;
        vm.Profile.Devices.Add(new() { InstanceId = mouse.InstanceId, ProductId = 0x00CD, X = 40, Y = 194 });
        vm.RotateSelectedDevice(138, 48);
        await vm.ApplyAllAsync();
        var world = vm.OutputWorldQa;
        Check(world.Active && world.Canvas!.HasDevice(port.Id) && world.Canvas.HasDevice(mouse.InstanceId) &&
            vm.Profile.Devices.Single(p => p.InstanceId == port.Id).Rotation == 90, "world or rotation");
        var wave = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan? last = null;
        port.Presented = (elapsed, frame) =>
        {
            var logical = world.RenderOutputDeviceFrame(port.Id, 6, 3, null, elapsed);
            var expected = port.Definition.Leds.OrderBy(led => led.Index).Select(led => logical[led.Y * 3 + led.X]).ToArray();
            if (last is { } previous)
                wave.TrySetResult(elapsed - previous >= TimeSpan.FromSeconds(1d / 12) && expected.Distinct().Count() > 1 &&
                    expected.SelectMany(c => new[] { c.Green, c.Red, c.Blue }).SequenceEqual(frame));
            last = elapsed;
        };
        Check(await wave.Task.WaitAsync(deadline), "wave sampling order or port FPS");
        port.Presented = null;
        var canvas = new StudioCanvas { Devices = vm.DeviceVisuals, Profile = vm.Profile, VerticalAlignment = VerticalAlignment.Top, Height = 420 };
        var ready = Signal();
        canvas.Loaded += (_, _) => ready.TrySetResult();
        host.Content = canvas;
        await ready.Task.WaitAsync(deadline);
        canvas.Refresh();
        canvas.UpdateLayout();
        canvas.FitToView();
        canvas.CancelPendingZoomView();
        canvas.SetFrames(vm.RenderDeviceFrames(TimeSpan.FromMilliseconds(240)));
        canvas.UpdateLayout();
        var painted = Signal();
        canvas.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => painted.TrySetResult());
        await painted.Task.WaitAsync(deadline);
        Check(canvas.DebugLedCount == 17 && canvas.DebugFirstHostVisible && canvas.DebugHostCount == 2,
            $"canvas: {canvas.DebugLedCount} LEDs, {canvas.DebugHostState()}");
        await capture("studio-wave");
        host.Content = null;

        var slow = new TaskCompletionSource<IReadOnlyList<RazerRgb>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = Signal();
        var released = Signal();
        var failure = Signal();
        vm.OutputFailures.CollectionChanged += (_, _) => failure.TrySetResult();
        port.BeforeFrame = () => { waiting.TrySetResult(); return new(slow.Task); };
        void Changed() { if (!port.Owned) released.TrySetResult(); }
        port.Changed += Changed;
        await waiting.Task.WaitAsync(deadline);
        var other = Frame();
        Volatile.Write(ref hid, other);
        await other.Task.WaitAsync(deadline);
        Check(port.Owned, "slow pack blocked HID");
        await released.Task.WaitAsync(deadline);
        await failure.Task.WaitAsync(deadline);
        Check(!vm.AppliedOutputSummary.Contains(thirdParty.Name), "timed-out device still shown as active");
        port.Changed -= Changed;
        slow.TrySetResult(new RazerRgb[4]);
        Check(port.Preset == baseline && port.Frame is null && vm.IsApplied && router.OwnedInstanceIds.Contains(mouse.InstanceId), "timeout release");
        options.Remove(thirdParty);
        editor.Session.Dispose();
        await vm.RebindManualOutputAsync();
        Check(vm.IsApplied && router.OwnedInstanceIds.Contains(mouse.InstanceId), "lost HID on detach");
        var doc = ProfileDocument.CreateDefault();
        using var next = new PackMouseEditor(new(editor.Pack, editor.Session.Endpoint, 2, _ => { }), new(), () => doc,
            _ => doc.ActiveProfileName, () => default, _ => throw new InvalidOperationException("Unexpected save"));
        var replacement = next.Session.Light!;
        options.Insert(0, StudioDeviceOption.PackOptions([next]).Single());
        var resumed = Signal();
        replacement.Presented = (_, _) => resumed.TrySetResult();
        await vm.RebindManualOutputAsync();
        await resumed.Task.WaitAsync(deadline);
        Check(replacement.Owned && !port.Owned && port.Frame is null, "wrong generation");
        await vm.SuspendForExternalAsync();
        Check(!replacement.Owned && replacement.Frame is null && replacement.Set(baseline), "handoff");
        await vm.ResumeAfterExternalAsync();
        Check(replacement.Owned, "resume");
        await vm.StopAsync();
        Check(!replacement.Owned && replacement.Frame is null && replacement.Preset == baseline && !vm.IsApplied, "stop or preset");

        var lastFailure = Signal();
        vm.OutputFailures.CollectionChanged += (_, _) => lastFailure.TrySetResult();
        replacement.BeforeFrame = () => throw new InvalidOperationException("QA frame failed");
        await vm.ApplySelectedAsync([replacement.Id]);
        await lastFailure.Task.WaitAsync(deadline);
        Check(!vm.IsApplied && !replacement.Owned && replacement.Preset == baseline &&
            vm.OutputFailures.Any(f => f.Error == "QA frame failed"), "last port failure left Studio active");
    }
}
#endif
