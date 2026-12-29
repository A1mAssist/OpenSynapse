#if DEBUG
using System.Collections;
using System.Reflection;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyStudioDisposeRaceAsync()
    {
        // Reuse the controller fixture; the only pump is a task blocked in memory.
        using var vm = new LightingStudioViewModel(new StudioScopeQaController(), () => []);
        var oldSelection = new StudioDeviceOption("QA device", null, "qa-device");
        vm.Devices.Add(oldSelection);
        vm.SelectedDevice = oldSelection;
        FieldInfo Field(string name) => typeof(LightingStudioViewModel)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
        var world = (StudioWorldRenderer)Field("_outputWorld").GetValue(vm)!;
        var lifecycle = (SemaphoreSlim)Field("_outputLifecycleGate").GetValue(vm)!;
        var layout = StudioLedLayout.Create(1, 1, 1, 1, [new StudioLedMap(0, 0, 0, 0)]);
        var visual = StudioDeviceVisualBuilder.BuildGrid(0, "qa-pump", "QA pump", layout);
        vm.SelectedLayer!.Params.Effect = StudioEffectKind.Ambient;
        vm.SelectedLayer.Params.AmbientMapping = StudioAmbientMapping.PerDevice;
        var canvas = StudioWorldCanvas.Build(
            [new StudioWorldCanvasDevice("qa-pump", 0, visual, 0, 0, 0, 1, 1, 1, 1)], vm.Profile);
        world.Update(canvas);
        if (!world.Active) throw new InvalidOperationException("Blocked pump fixture has no active world");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancellation = new CancellationTokenSource();
        var pump = Task.Run(async () =>
        {
            entered.SetResult();
            // Cancellation is requested while a frame is still in flight.
            await release.Task.ConfigureAwait(false);
            if (!ReferenceEquals(world.Canvas, canvas))
                throw new InvalidOperationException("Output world was cleared before the in-flight frame finished");
            world.RenderOutputFrame(TimeSpan.Zero);
        });
        Field("_outputCancellation").SetValue(vm, cancellation);
        Field("_outputTask").SetValue(vm, pump);
        Task stop = Task.CompletedTask;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            stop = vm.StopAsync();
            if (!cancellation.IsCancellationRequested || Field("_outputCancellation").GetValue(vm) is not null ||
                stop.IsCompleted || lifecycle.CurrentCount != 0)
                throw new InvalidOperationException("Stop did not take ownership of the blocked pump");
            var selectedLoad = new CancellationTokenSource();
            var batchLoad = new CancellationTokenSource();
            using var imageLoad = new CancellationTokenSource();
            Field("_visualCancellation").SetValue(vm, selectedLoad);
            Field("_visualsCancellation").SetValue(vm, batchLoad);
            Field("_imagesCancellation").SetValue(vm, imageLoad);
            vm.Dispose();
            await Task.Yield();
            vm.SelectedDevice = new("Late selection", null, "qa-late");
            vm.RefreshDevices();
            vm.SetPreviewActive(true);
            if (!ReferenceEquals(oldSelection, vm.SelectedDevice) || !ReferenceEquals(oldSelection, vm.Devices.Single()) ||
                !selectedLoad.IsCancellationRequested || !batchLoad.IsCancellationRequested || !imageLoad.IsCancellationRequested ||
                Field("_visualCancellation").GetValue(vm) is not null || Field("_visualsCancellation").GetValue(vm) is not null ||
                Field("_imagesCancellation").GetValue(vm) is not null || (bool)Field("_previewActive").GetValue(vm)!)
                throw new InvalidOperationException("A closed Studio retained or restarted visual work");
            await Task.Delay(100);
            if (stop.IsCompleted || !ReferenceEquals(world.Canvas, canvas))
                throw new InvalidOperationException("Dispose cleared the world while Stop was waiting for its pump");

            release.SetResult();
            await stop.WaitAsync(TimeSpan.FromSeconds(5));
            // Dispose queued its release before this barrier; both owners must have finished.
            await lifecycle.WaitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                if (!pump.IsCompletedSuccessfully || world.Canvas is not null ||
                    Field("_outputTask").GetValue(vm) is not null)
                    throw new InvalidOperationException("Output cleanup did not finish after releasing the pump");
            }
            finally { lifecycle.Release(); }
            return "PASS studio dispose race: late visual work ignored, Stop/Dispose serialized, world cleared after pump";
        }
        finally
        {
            release.TrySetResult();
            await stop.WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task<string> VerifyStudioLifetimeAsync()
    {
        // Product 0 bypasses image/manifest discovery; no controller or output router is attached.
        var devices = new List<StudioDeviceOption> { new("QA A", null, "qa-a", rows: 1, columns: 1) };
        using var vm = new LightingStudioViewModel(null, () => [], () => devices);
        var path = AppDataPaths.Combine("qa-studio-lifetime.bmp");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            // One blue 24-bit pixel, padded to a four-byte scanline.
            writer.Write((ushort)0x4D42); writer.Write(58); writer.Write(0); writer.Write(54);
            writer.Write(40); writer.Write(1); writer.Write(1);
            writer.Write((ushort)1); writer.Write((ushort)24);
            writer.Write(0); writer.Write(4);
            writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            writer.Write(new byte[] { 255, 0, 0, 0 });
        }
        try
        {
            var retired = await ExerciseStudioLifetimeAsync(vm, devices, path);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                await Task.Delay(100);
                await Task.Run(() =>
                {
                    GC.Collect();
                    GC.WaitForPendingFinalizers();
                    GC.Collect();
                });
                if (retired.All(reference => !reference.IsAlive)) break;
            }
            var retained = retired.Count(reference => reference.IsAlive);
            if (retained != 0)
                throw new InvalidOperationException($"Studio objects still alive with the VM open: {retained}/{retired.Count}");
            GC.KeepAlive(vm);
            return $"PASS studio lifetime: released={retired.Count}/{retired.Count}, completed image/region media, active clocks retained, deleted layers/devices/project cleared";
        }
        finally { File.Delete(path); }
    }

    private static async Task<List<WeakReference>> ExerciseStudioLifetimeAsync(
        LightingStudioViewModel vm, List<StudioDeviceOption> devices, string path)
    {
        T Field<T>(string name) => (T)typeof(LightingStudioViewModel)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
        var loaded = Field<IDictionary>("_loadedMedia");
        var loading = Field<IDictionary>("_mediaLoads");
        var clocks = Field<Dictionary<(string Device, Guid Layer), StudioPlaybackClock>>("_previewClocks");
        var retired = new List<WeakReference>();
        vm.RefreshDevices();
        var baseId = vm.SelectedLayer!.Id;
        vm.RenderPreview(TimeSpan.FromSeconds(1));
        var activeClock = clocks[("qa-a", baseId)];

        for (var generation = 0; generation < 6; generation++)
        {
            vm.AddLayer();
            var layer = vm.SelectedLayer!;
            layer.Params.Effect = StudioEffectKind.ChromaGenerate;
            layer.Params.MediaSrc = path;
            var region = new StudioRegion
            {
                Params = new StudioEffectParams { Effect = StudioEffectKind.ChromaGenerate, MediaSrc = path },
            };
            region.Devices.Add(new StudioRegionDevice { ProductId = 0, InstanceId = "qa-a" });
            layer.Regions.Add(region);
            vm.NotifyEdited(captureHistory: false);
            for (var attempt = 0; attempt < 100 && loading.Count != 0; attempt++) await Task.Delay(20);
            if (loading.Count != 0 || loaded.Count != 2 ||
                layer.Params.MediaSampler is null || region.Params.MediaSampler is null)
                throw new InvalidOperationException($"Image fixtures did not finish loading at generation {generation}");
            retired.Add(new WeakReference(layer.Params));
            retired.Add(new WeakReference(layer.Params.MediaSampler));
            retired.Add(new WeakReference(region.Params));
            retired.Add(new WeakReference(region.Params.MediaSampler));
            vm.RenderPreview(TimeSpan.FromSeconds(2));
            if (!clocks.ContainsKey(("qa-a", region.PlaybackId)))
                throw new InvalidOperationException("Region never acquired a preview clock");
            retired.Add(new WeakReference(clocks[("qa-a", region.PlaybackId)]));
            vm.ClearRegions();
            if (loaded.Count != 1 || clocks.ContainsKey(("qa-a", region.PlaybackId)))
                throw new InvalidOperationException("Cleared region retained media or clock");
            vm.RenderPreview(TimeSpan.FromSeconds(3));
            if (!clocks.ContainsKey(("qa-a", layer.Id)))
                throw new InvalidOperationException("Layer never acquired a preview clock");
            retired.Add(new WeakReference(clocks[("qa-a", layer.Id)]));
            vm.RemoveLayer();
            if (loaded.Count != 0 || clocks.ContainsKey(("qa-a", layer.Id)))
                throw new InvalidOperationException("Deleted layer retained media or clock");
            if (!ReferenceEquals(activeClock, clocks[("qa-a", baseId)]))
                throw new InvalidOperationException("An unrelated edit reset the active preview clock");
        }

        devices.Clear();
        devices.Add(new("QA B", null, "qa-b", rows: 1, columns: 1));
        vm.RefreshDevices();
        if (clocks.Keys.Any(key => key.Device == "qa-a"))
            throw new InvalidOperationException("Disconnected device retained preview clocks");
        vm.RenderPreview(TimeSpan.FromSeconds(4));
        if (clocks.Count == 0) throw new InvalidOperationException("Replacement device did not render");
        vm.NewDocument();
        if (clocks.Count != 0 || loaded.Count != 0 || loading.Count != 0)
            throw new InvalidOperationException("New project retained old caches");
        return retired;
    }
}
#endif
