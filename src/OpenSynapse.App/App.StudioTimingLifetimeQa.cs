#if DEBUG
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App;

public partial class App
{
    private async Task RunStudioViewQaAsync(string output)
    {
        var checks = new List<string>();
        try
        {
            var root = new StackPanel { RequestedTheme = ElementTheme.Dark };
            _studioScopeQaWindow = new Window { Content = root };
            var window = _studioScopeQaWindow.AppWindow;
            window.IsShownInSwitchers = false;
            window.Move(new global::Windows.Graphics.PointInt32(-20000, -20000));
            window.Resize(new global::Windows.Graphics.SizeInt32(1500, 1050));
            window.Show(false);
            await VerifyStudioSamplerTransitionAsync();
            checks.Add("PASS source changes preserve shared screen capture and release preview-only capture");
            await VerifyStudioViewPlaybackAsync(root, output);
            checks.Add("PASS hidden playback, shared sampling, resumed frame, canvas scope, grid and viewport");
            checks.Add(await VerifyPaletteEditorsAsync(root));
            checks.Add("PASS lazy color pickers and layer isolation");
            checks.Add(await VerifyStudioTimingLifetimeAsync(root));
            checks.Add(await VerifyStudioLifetimeAsync());
            checks.Add(await VerifyStudioDisposeRaceAsync());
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

    private static async Task InvokePaletteButtonAsync(Button button)
    {
        // UpdateLayout can finish before the replacement strip's buttons are loaded.
        for (var i = 0; i < 100 && !button.IsLoaded; i++) await Task.Delay(10);
        if (!button.IsLoaded || new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke) is not IInvokeProvider invoke)
            throw new InvalidOperationException($"Palette button unavailable: loaded={button.IsLoaded}, content={button.Content}.");
        invoke.Invoke();
    }

    private static async Task<ColorPicker> OpenPalettePickerAsync(Button button)
    {
        var flyout = (Flyout)button.Flyout;
        var opened = false;
        flyout.Opened += (_, _) => opened = true;
        await InvokePaletteButtonAsync(button);
        for (var i = 0; i < 100; i++)
        {
            if (opened && flyout.IsOpen && flyout.Content is ColorPicker { IsLoaded: true } picker) return picker;
            await Task.Delay(10);
        }
        throw new InvalidOperationException($"Palette picker not ready: button loaded={button.IsLoaded}, " +
            $"opened={opened}, open={flyout.IsOpen}, content={flyout.Content?.GetType().Name ?? "null"}.");
    }

    private static async Task ExpectPaletteClosedAsync(Flyout flyout, Action dismiss)
    {
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        flyout.Closed += (_, _) => closed.TrySetResult();
        dismiss();
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(3));
    }

    private static async Task<string> VerifyPaletteEditorsAsync(StackPanel root)
    {
        var wave = StudioEffectCatalog.CreateDefault(StudioEffectKind.Wave);
        var inspector = new StudioEffectInspector { Parameters = wave };
        root.Children.Add(inspector);
        try
        {
            root.UpdateLayout();
            var rows = (Grid)inspector.FindName("Rows");
            IEnumerable<T> Editors<T>() => rows.Children.OfType<StackPanel>().SelectMany(row => row.Children).OfType<T>();
            VariableSizedWrapGrid Palette() => Editors<VariableSizedWrapGrid>().Single();
            Button[] Colors() => Palette().Children.OfType<Button>().Where(button => button.Flyout is Flyout).ToArray();
            var colors = Colors();
            if (colors.Length != 7) throw new InvalidOperationException("Expected a seven-stop wave palette.");
            var brush = (SolidColorBrush)colors[1].Background;
            var width = Editors<Slider>().First();
            var playback = Editors<ComboBox>().First();
            var edits = 0;
            inspector.Changed += (_, _) => edits++;
            for (var i = 0; i < 3; i++) inspector.Refresh();
            var start = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 24; i++) inspector.Refresh();
            var bytes = (GC.GetAllocatedBytesForCurrentThread() - start) / 24;
            wave.Width = 146;
            wave.PauseMs = 3000;
            wave.Split = 75;
            wave.PlaybackStart = StudioPlaybackStart.OnPress;
            wave.Cycles = 4;
            wave.ColorStops[1] = new(26, new StudioRgb(9, 8, 7));
            inspector.Refresh();
            if (edits != 0 || width != Editors<Slider>().First() || width.Value != 146 || Editors<Slider>().ElementAt(2).Value != 3 ||
                playback.SelectedIndex != 1 || Editors<NumberBox>().Single().Value != 4 || !colors.SequenceEqual(Colors()) ||
                rows.Children.OfType<CheckBox>().Single().IsChecked != true || wave.Split != 75 ||
                brush != colors[1].Background || brush.Color is not { R: 9, G: 8, B: 7 })
                throw new InvalidOperationException("Refreshing a wave rebuilt controls, kept stale values or edited the document.");
            if (colors.Any(button => ((Flyout)button.Flyout).Content != null))
                throw new InvalidOperationException("Opening a layer eagerly created a color picker.");
            width.Value = 150;
            if (edits != 1 || wave.Width != 150) throw new InvalidOperationException("Reused slider did not apply exactly once.");
            var flyout = (Flyout)colors[1].Flyout;
            var picker = await OpenPalettePickerAsync(colors[1]);
            if (picker.Color is not { R: 9, G: 8, B: 7 }) throw new InvalidOperationException("Picker opened with stale color.");
            picker.Color = global::Windows.UI.Color.FromArgb(255, 1, 2, 3);
            inspector.Refresh();
            if (flyout.Content != picker || wave.ColorStops[1].Color != new StudioRgb(1, 2, 3) || !wave.ColorStopsCustom)
                throw new InvalidOperationException("The opened picker did not update its palette stop.");
            await ExpectPaletteClosedAsync(flyout, flyout.Hide);
            var next = StudioEffectCatalog.CreateDefault(StudioEffectKind.Wave);
            var initial = next.ColorStops[1];
            var beforeSwitch = edits;
            inspector.Parameters = next;
            playback.SelectedIndex = 2;
            picker.Color = global::Windows.UI.Color.FromArgb(255, 4, 5, 6);
            if (edits != beforeSwitch || next.PlaybackStart != StudioPlaybackStart.Random || wave.PlaybackStart != StudioPlaybackStart.OnPress ||
                next.ColorStops[1] != initial || wave.ColorStops[1].Color != new StudioRgb(1, 2, 3))
                throw new InvalidOperationException("A retired picker or combo modified a layer.");

            foreach (var (sign, count) in new[] { ("+", 8), ("-", 7) })
            {
                root.UpdateLayout();
                var button = Palette().Children.OfType<Button>().Single(b => b.Content as string == sign);
                await InvokePaletteButtonAsync(button);
                for (var i = 0; i < 50 && next.ColorStops.Count != count; i++) await Task.Delay(10);
                if (next.ColorStops.Count != count || Colors().Length != count || wave.ColorStops.Count != 7)
                    throw new InvalidOperationException($"Palette {sign} did not rebind only the active layer.");
            }

            root.UpdateLayout();
            var stop = Colors()[1];
            var current = (Flyout)stop.Flyout;
            var retired = await OpenPalettePickerAsync(stop);
            var rgb = retired.Color;
            if (retired == picker || rgb != ((SolidColorBrush)stop.Background).Color ||
                new StudioRgb(rgb.R, rgb.G, rgb.B) != initial.Color)
                throw new InvalidOperationException("Rebuilt palette opened a picker from the previous layer.");
            var beforeReplace = edits;
            next.ColorStops[1] = new(31, new StudioRgb(7, 6, 5));
            await ExpectPaletteClosedAsync(current, inspector.Refresh);
            if (stop != Colors()[1] || current.Content is not null ||
                ((SolidColorBrush)stop.Background).Color is not { R: 7, G: 6, B: 5 })
                throw new InvalidOperationException("Replacing one stop kept its previous picker active.");
            var replacement = await OpenPalettePickerAsync(stop);
            retired.Color = global::Windows.UI.Color.FromArgb(255, 8, 9, 10);
            if (edits != beforeReplace || replacement.Color is not { R: 7, G: 6, B: 5 } ||
                next.ColorStops[1] != new StudioColorStop(31, new StudioRgb(7, 6, 5)))
                throw new InvalidOperationException("A retired picker overwrote the replacement stop.");
            replacement.Color = global::Windows.UI.Color.FromArgb(255, 10, 11, 12);
            if (edits != beforeReplace + 1 || next.ColorStops[1] != new StudioColorStop(31, new StudioRgb(10, 11, 12)))
                throw new InvalidOperationException("Reopened picker did not edit the replacement stop exactly once.");
            await ExpectPaletteClosedAsync(current, current.Hide);

            var language = AppLanguageSettings.Current;
            try
            {
                var oldLabel = AutomationProperties.GetName(Editors<Slider>().First());
                AppLanguageSettings.Save(AppLanguageSettings.Effective == AppLanguageSettings.English
                    ? AppLanguageSettings.Chinese : AppLanguageSettings.English);
                AppStrings.Reset();
                inspector.Refresh();
                var label = AutomationProperties.GetName(Editors<Slider>().First());
                if (label == oldLabel || label != AppStrings.Text("LightingStudioParamWidth"))
                    throw new InvalidOperationException("Wave editor retained labels from the previous language.");
            }
            finally { AppLanguageSettings.Save(language); AppStrings.Reset(); }
            inspector.Refresh();
            next.Effect = StudioEffectKind.Reactive;
            next.DurationMs = 1234;
            inspector.Refresh();
            next.DurationMs = 567;
            inspector.Refresh();
            if (Editors<VariableSizedWrapGrid>().Any() || !Editors<ComboBox>().Any(c => c.SelectedValue is 567))
                throw new InvalidOperationException("Effect or custom duration did not refresh on the same object.");
            return $"PASS wave control reuse, palette resize and localization; {bytes} UI bytes/refresh over 24 warm refreshes";
        }
        finally { root.Children.Remove(inspector); }
    }

    private sealed class StudioViewQaScreen : IDisplayCaptureSession
    {
        public bool Closed { get; private set; }
        public ValueTask DisposeAsync() { Closed = true; return ValueTask.CompletedTask; }
        public async ValueTask<RawDisplayFrame> ReadFrameAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(10, cancellationToken);
            return new RawDisplayFrame([10, 20, 30, 255], 1, 1, 4);
        }
    }

    private static async Task VerifyStudioSamplerTransitionAsync()
    {
        var screen = new StudioViewQaScreen();
        var opens = 0;
        await using var sampler = new StudioInputSampler(
            new WindowsDisplayCaptureAdapter(() => { opens++; return screen; }),
            new WasapiAudioMeterAdapter(), () => new StudioSystemInput(DateTimeOffset.UnixEpoch));
        await sampler.StartAsync(StudioInputSources.Screen, CancellationToken.None);
        for (var n = 0; n < 100 && !sampler.HasScreenFrame; n++) await Task.Delay(20);
        if (!sampler.HasScreenFrame) throw new InvalidOperationException("QA screen never produced a frame");
        await sampler.StartAsync(StudioInputSources.Screen | StudioInputSources.System, CancellationToken.None);
        if (sampler.Sample(1, 1, StudioInputSources.System).ScreenSampler is not null ||
            sampler.Sample(1, 1, StudioInputSources.Screen).System is not null)
            throw new InvalidOperationException("Preview sampled an output-only source");
        await sampler.StartAsync(StudioInputSources.Screen, CancellationToken.None);
        if (opens != 1 || screen.Closed || !sampler.HasScreenFrame || sampler.Sample(1, 1).System is not null)
            throw new InvalidOperationException("Changed source selection restarted capture or kept system sampling");
        await sampler.StartAsync(StudioInputSources.System, CancellationToken.None);
        if (!screen.Closed || sampler.HasScreenFrame || sampler.Sample(1, 1).System is null)
            throw new InvalidOperationException("Unused screen capture survived the transition");
    }

    private static async Task VerifyStudioViewPlaybackAsync(StackPanel root, string output)
    {
        var controller = new StudioScopeQaController();
        var samples = 0;
        var sampler = new StudioInputSampler(
            new WindowsDisplayCaptureAdapter(() => throw new InvalidOperationException("Unexpected capture")),
            new WasapiAudioMeterAdapter(), () => { samples++; return new StudioSystemInput(DateTimeOffset.UnixEpoch); });
        var page = new LightingStudioPage
        {
            Height = 640, RequestedTheme = ElementTheme.Dark, Background = (Brush)Current.Resources["CanvasBrush"],
        };
        var blade = new StudioDeviceOption("QA keyboard", null, "qa-blade", 0x029D, 2, 6,
            IsBlade: true, IsArgb: true, Layout: StudioCanvas.DebugCreateGridVisual("qa-blade", 2, 6).Layout,
            BladeFrameMode: StudioBladeFrameMode.Direct);
        page.Initialize(controller, () => [], () => [blade], inputSampler: sampler);
        root.Children.Add(page);
        try
        {
            page.OnNavigatedTo();
            var vm = page.ViewModel!;
            var canvas = (StudioCanvas)page.FindName("DeviceCanvas");
            var timer = (DispatcherTimer)typeof(LightingStudioPage).GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page)!;
            await Task.Delay(250);
            var surface = (Canvas)canvas.FindName("Surface");
            var grid = surface.Children[0];
            var initial = canvas.DebugFirstLedColor;
            vm.ToggleEditing();
            vm.SelectedEffectChoice = vm.EffectChoices.Single(choice => choice.Kind == StudioEffectKind.Gradient);
            vm.SetPrimaryColor("#ff5500");
            await Task.Delay(180);
            if (timer.IsEnabled || canvas.DebugLedCount != 12 || canvas.DebugFirstLedColor == initial || samples != 0)
                throw new InvalidOperationException("Static edit did not repaint once without sampling");
            canvas.SetZoom(140);
            await Task.Delay(100);
            canvas.DebugPanBy(80, 30);
            await Task.Delay(100);
            var offset = canvas.DebugViewOffset;
            foreach (var editing in new[] { false, true })
            {
                vm.ToggleEditing();
                await Task.Delay(120);
                var after = canvas.DebugViewOffset;
                if (vm.IsEditing != editing || canvas.ZoomPercent != 140 ||
                    Math.Abs(after.X - offset.X) > 0.5 || Math.Abs(after.Y - offset.Y) > 0.5)
                    throw new InvalidOperationException($"Editing={editing} moved the viewport: {offset} -> {after} @ {canvas.ZoomPercent}%");
            }
            vm.RotateSelectedDevice(5000, 5000);
            vm.RotateSelectedDevice(5000, 5000);
            vm.RotateSelectedDevice(5000, 5000);
            await Task.Delay(180);
            if (!ReferenceEquals(grid, surface.Children[0])) throw new InvalidOperationException("Rotation rebuilt the grid");
            if (canvas.ZoomPercent != 140 || Math.Abs(canvas.DebugViewOffset.X - offset.X) > 0.5 ||
                Math.Abs(canvas.DebugViewOffset.Y - offset.Y) > 0.5)
                throw new InvalidOperationException("Layout changes moved the user's viewport");
            page.SetPreviewSuspended(true);
            var last = canvas.DebugFirstLedColor;
            vm.SelectedEffectChoice = vm.EffectChoices.Single(choice => choice.Kind == StudioEffectKind.Solid);
            vm.SetPrimaryColor("#abcdef");
            vm.SetPrimaryColor("#112233");
            await Task.Delay(110);
            if (timer.IsEnabled || canvas.DebugFirstLedColor != last) throw new InvalidOperationException("Hidden canvas changed");
            page.SetPreviewSuspended(false);
            await Task.Delay(150);
            if (timer.IsEnabled || canvas.DebugFirstLedColor != "#FF112233")
                throw new InvalidOperationException($"Resume dropped the final frame: {canvas.DebugFirstLedColor}");
            await CaptureElementAsync(page, Path.ChangeExtension(output, ".png"), (int)page.ActualWidth, (int)page.ActualHeight);
            var painted = canvas.DebugFirstLedColor;
            vm.SetOutputScope(new() { Mode = StudioOutputScopeMode.Selected });
            await Task.Delay(120);
            if (canvas.DebugFirstLedColor == painted) throw new InvalidOperationException("Excluded LEDs retained the last frame");
            vm.SetOutputScope(new());
            vm.SelectedEffectChoice = vm.EffectChoices.Single(choice => choice.Kind == StudioEffectKind.Preset);
            vm.SelectedParams!.Preset = "system-add-clock-double";
            vm.NotifyEdited();
            await Task.Delay(180);
            if (samples != 1) throw new InvalidOperationException($"Expected one sampled frame for a burst of edits, got {samples}");
            await vm.ApplyAllAsync();
            if (!vm.IsApplied || controller.Applies != 1) throw new InvalidOperationException("QA output did not start");
            var source = (StudioBladeFrameSourceV2)typeof(LightingStudioViewModel)
                .GetField("_source", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!;
            page.Visibility = Visibility.Collapsed;
            page.OnNavigatedFrom();
            page.Visibility = Visibility.Visible;
            page.SetPreviewSuspended(false);
            var before = samples;
            await Task.Delay(120);
            if (timer.IsEnabled || samples != before) throw new InvalidOperationException("Cached page continued preview sampling");
            await source.RenderAsync(TimeSpan.FromSeconds(1), CancellationToken.None);
            if (samples != before + 1 || !vm.IsApplied || controller.Stops != 0)
                throw new InvalidOperationException("Hiding the page interrupted live output sampling");
            await vm.StopAsync();
            if (sampler.Sample(1, 1).System is not null || controller.Stops != 1)
                throw new InvalidOperationException("The final consumer did not release capture");
        }
        finally
        {
            page.Shutdown();
            root.Children.Remove(page);
        }
    }

    private static async Task<string> VerifyStudioTimingLifetimeAsync(StackPanel root)
    {
        var previous = Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_TIMING");
        var path = AppDataPaths.Combine("qa-studio-timing.log");
        Environment.SetEnvironmentVariable("OPENSSYNAPSE_STUDIO_TIMING", path);
        try
        {
            var retired = await ExerciseStudioTimingLifetimeAsync(root);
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
            var retained = retired.Select(reference => reference.Target?.GetType().Name).OfType<string>().ToArray();
            if (retained.Length != 0)
                throw new InvalidOperationException($"Studio timing/page objects still alive: {string.Join(", ", retained)}");
            return $"PASS studio timing lifetime: released={retired.Count}/{retired.Count}, idle/hidden/unloaded/reinitialized/shutdown";
        }
        finally { Environment.SetEnvironmentVariable("OPENSSYNAPSE_STUDIO_TIMING", previous); }
    }

    private static async Task<List<WeakReference>> ExerciseStudioTimingLifetimeAsync(StackPanel root)
    {
        var page = new LightingStudioPage { Height = 480 };
        var retired = new List<WeakReference> { new(page) };
        object? Field(string name) => typeof(LightingStudioPage)
            .GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page);
        var timer = (DispatcherTimer)Field("_timer")!;
        var inspector = (StudioEffectInspector)page.FindName("Inspector");
        void RememberListener()
        {
            if (Field("_studioHttpTiming") is not { } listener || Field("_studioTimingAttached") is not true)
                throw new InvalidOperationException("Studio timing did not attach");
            retired.Add(new WeakReference(listener));
        }
        async Task CheckStopped()
        {
            await Task.Delay(150);
            if (timer.IsEnabled || Field("_studioHttpTiming") is not null || Field("_studioTimingAttached") is not false ||
                Field("_studioTimingLastRender") is not 0L)
                throw new InvalidOperationException("Studio kept a preview timer, listener or Rendering callback after stopping");
        }
        void Initialize() => page.Initialize(null, () => [],
            () => new StudioDeviceOption[] { new("QA timing", null, "qa-timing", rows: 1, columns: 1) });

        var position = Math.Min(2, root.Children.Count);
        root.Children.Insert(position, page);
        try
        {
            Initialize();
            page.OnNavigatedTo();
            await Task.Delay(200);
            RememberListener();
            page.OnNavigatedFrom();
            page.Visibility = Visibility.Collapsed;
            await CheckStopped();
            page.Visibility = Visibility.Visible;
            page.OnNavigatedTo();
            RememberListener();

            // Replacement must release the listener and subscriptions tied to the previous VM.
            retired.Add(new WeakReference(page.ViewModel!));
            retired.Add(new WeakReference(typeof(LightingStudioViewModel)
                .GetField("_documents", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(page.ViewModel)!));
            Initialize();
            RememberListener();
            root.Children.Remove(page);
            await CheckStopped();
            root.Children.Insert(position, page);
            await Task.Delay(200);
            RememberListener();
            if (timer.IsEnabled || inspector.Parameters is not null)
                throw new InvalidOperationException("Static browse mode kept preview or inspector work active");
            var vm = page.ViewModel!;
            retired.Add(new WeakReference(vm));
            var device = vm.Devices.Single(option => option.EffectiveInstanceId == "qa-timing");
            var worldDirty = typeof(LightingStudioViewModel)
                .GetField("_worldDirty", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var observeHid = typeof(LightingStudioViewModel)
                .GetMethod("OnHidInputObserved", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var previewKeys = typeof(LightingStudioViewModel)
                .GetMethod("PreviewKeysFor", BindingFlags.Instance | BindingFlags.NonPublic)!;
            async Task SendHiddenInput(bool down)
            {
                observeHid.Invoke(vm, ["qa-timing", new StudioTriggerInput(0, 0, down)]);
                await Task.Delay(50);
                if (worldDirty.GetValue(vm) is not true)
                    throw new InvalidOperationException("Hidden HID input rebuilt the preview world");
                var heat = (StudioKeyHeat)previewKeys.Invoke(vm, [device, 1, 1])!;
                var held = heat.Snapshot().Presses.Any(press => press.Row == 0 && press.Column == 0 && press.Held);
                if (held != down)
                    throw new InvalidOperationException($"Hidden HID {(down ? "press" : "release")} state was not retained");
            }
            page.SetPreviewSuspended(true);
            vm.SetPrimaryColor("#001122");
            await SendHiddenInput(true);
            await SendHiddenInput(false);
            page.SetPreviewSuspended(false);
            await Task.Delay(150);

            vm.ToggleEditing();
            vm.SelectedEffectChoice = vm.EffectChoices.Single(choice => choice.Kind == StudioEffectKind.Reactive);
            await Task.Delay(150);
            if (!timer.IsEnabled || inspector.Parameters != vm.SelectedParams)
                throw new InvalidOperationException("Reactive preview did not start after reinitialization");
            var edits = 0;
            vm.DocumentChanged += (_, _) => edits++;
            typeof(StudioEffectInspector).GetMethod("RaiseChanged", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(inspector, null);
            if (edits != 1) throw new InvalidOperationException($"One inspector change raised {edits} edits");

            page.SetPreviewSuspended(true);
            vm.NewDocument();
            vm.SetPrimaryColor("#123456");
            await CheckStopped();
            if (inspector.Parameters == vm.SelectedParams)
                throw new InvalidOperationException("Hidden Studio rebuilt the inspector");
            page.SetPreviewSuspended(false);
            RememberListener();
            await Task.Delay(150);
            if (timer.IsEnabled || inspector.Parameters != vm.SelectedParams ||
                Field("_brushes") is not SolidColorBrush[] { Length: 1 } brushes ||
                brushes[0].Color is not { R: 0x12, G: 0x34, B: 0x56 })
                throw new InvalidOperationException("Resume did not paint the final static edit and return to idle");
            page.Shutdown();
            await CheckStopped();
        }
        finally
        {
            page.Shutdown();
            root.Children.Remove(page);
        }
        return retired;
    }
}
#endif
