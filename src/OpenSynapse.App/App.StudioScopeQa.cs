#if DEBUG
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _studioScopeQaWindow;

    // This entry point returns before production discovery, services, hooks or transports exist.
    private bool TryLaunchStudioScopeQa()
    {
        var output = Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_SCOPE_QA_OUT");
        if (string.IsNullOrWhiteSpace(output)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Studio QA requires an isolated data instance.");
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_VIEW_QA") == "1")
        {
            _ = RunStudioViewQaAsync(output);
            return true;
        }
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_COOLING_PAD_QA") == "1")
        {
            _ = RunStudioCoolingPadQaAsync(output);
            return true;
        }
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_RECOVERY_QA") == "1")
        {
            _ = RunStudioRecoveryQaAsync(output);
            return true;
        }
        var controller = new StudioScopeQaController();
        var page = new LightingStudioPage();
        var devices = new List<StudioDeviceOption>
        {
            new StudioDeviceOption("Blade keyboard", null, "qa-blade", 0x029D, 6, 16,
                IsBlade: true, BladeFrameMode: StudioBladeFrameMode.Direct),
            new StudioDeviceOption("External keyboard", null, "qa-keyboard", 0x0282, 6, 22),
            new StudioDeviceOption("Laptop stand", null, "qa-stand", 0x0F08, 1, 8),
        };
        var restored = new List<string>();
        page.Initialize(controller, () => [], () => devices,
            restoreAfterExternal: ids =>
            {
                if (!page.DispatcherQueue.HasThreadAccess)
                    throw new InvalidOperationException("Card restore ran outside the UI dispatcher.");
                restored.AddRange(ids);
                return Task.CompletedTask;
            });
        _studioScopeQaWindow = new Window { Title = "OpenSynapse Studio QA", Content = page };
        _studioScopeQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1800, 1200));
        page.Background = (Brush)Resources["CanvasBrush"];
        page.Loaded += async (_, _) =>
        {
            var checks = new List<string>();
            void Check(bool condition, string label)
            {
                if (!condition) throw new InvalidOperationException(label);
                checks.Add(label);
            }
            try
            {
                var vm = page.ViewModel!;
                var layer = vm.SelectedLayer!;
                layer.Params.Effect = StudioEffectKind.Ambient;
                layer.Params.AmbientMapping = StudioAmbientMapping.PerDevice;
                vm.NotifyEdited();
                page.OnNavigatedTo();
                Check(!vm.IsEditing, "Browse is the default");
                await vm.ApplySelectedAsync(["qa-blade"]);
                Check(controller.Applies == 1 && restored.Count == 0, "Only selected Blade is acquired");
                vm.SelectedDevice = devices[1];
                Check(vm.GetOutputChoices().Single(choice => choice.IsSelected).InstanceId == "qa-blade",
                    "Changing focus preserves the frozen output target");
                await vm.ApplySelectedAsync(["qa-blade", "qa-keyboard"]);
                Check(controller.Applies == 1 && controller.Stops == 0,
                    "Retained Blade keeps its frame source without a restart");
                vm.SetOutputScope(new StudioOutputScope { Mode = StudioOutputScopeMode.Selected });
                Check(!vm.CanApply && controller.Stops == 0,
                    "Empty pending selection disables Apply without changing live ownership");
                vm.Undo();
                Check(vm.GetOutputChoices().Count(choice => choice.IsSelected) == 2,
                    "Undo restores the explicit output identities");
                await vm.ApplySelectedAsync(["qa-keyboard"]);
                Check(controller.Stops == 1 && restored.SequenceEqual(["qa-blade"]),
                    "Departing Blade alone restores its card lighting");
                await vm.StopAsync();
                Check(controller.Stops == 1 && restored.Count == 1, "Stop does not restore a never-owned device");
                await Task.Run(() => vm.RestoreOwnedTargetsAsync([]));
                Check(restored.Count == 1, "Worker-thread retries restore cards on the UI dispatcher");
                await vm.ApplySelectedAsync(["qa-blade"]);
                controller.FailNextStop = true;
                await vm.StopAsync();
                Check(controller.Stops == 2 && restored.Count == 1,
                    "Failed Blade stop does not restore while its frame source may still be running");
                await vm.StopAsync();
                Check(controller.Stops == 3 && restored.SequenceEqual(["qa-blade", "qa-blade"]),
                    "Retry stops the retained Blade source before restoring its card");
                var unavailable = new StudioDeviceOption("Unavailable keyboard", null, "qa-offline", 0x0282, 6, 22)
                {
                    IsOutputAvailable = false,
                };
                devices.Add(unavailable);
                vm.RefreshDevices();
                var unavailableScope = new StudioOutputScope { Mode = StudioOutputScopeMode.Selected };
                unavailableScope.Targets.Add(new StudioOutputTarget("qa-offline", unavailable.Name));
                vm.SetOutputScope(unavailableScope);
                Check(!vm.CanApply && !vm.GetOutputChoices().Single(choice => choice.IsSelected).IsOnline,
                    "An enumerated unavailable endpoint cannot enable Apply");
                devices.Remove(unavailable);
                vm.RefreshDevices();
                Check(vm.GetOutputChoices().Single(choice => choice.IsSelected).InstanceId == "qa-offline",
                    "An offline choice retains its exact identity after discovery removes it");
                await vm.ApplySelectedAsync(["qa-blade"]);
                vm.SetOutputScope(new StudioOutputScope { Mode = StudioOutputScopeMode.Selected });
                var applyCount = controller.Applies;
                await vm.SuspendForExternalAsync();
                Check(!vm.IsApplied && vm.HasSuspendedOutput && LightingStudioViewModel.HasAppliedProject,
                    "Temporary takeover preserves the applied project for recovery");
                await vm.SuspendForExternalAsync();
                await vm.ResumeAfterExternalAsync();
                Check(vm.IsApplied && !vm.HasSuspendedOutput && controller.Applies == applyCount + 1,
                    "External exit resumes without a manual Stop or Apply");
                Check(!vm.CanApply && vm.AppliedOutputSummary.Contains("Blade keyboard"),
                    "Resume uses the applied devices without applying a pending selection");
                await vm.SuspendForExternalAsync();
                await vm.StopAsync();
                await vm.ResumeAfterExternalAsync();
                Check(!vm.IsApplied && !vm.HasSuspendedOutput,
                    "Explicit Stop cancels pending automatic recovery");
                vm.SelectScene(StudioSceneCatalog.All[0]);
                await vm.ApplySelectedAsync(["qa-blade"]);
                var selectedScene = vm.SelectedSceneCard;
                await vm.SuspendForExternalAsync();
                await vm.ResumeAfterExternalAsync();
                Check(vm.IsApplied && ReferenceEquals(selectedScene, vm.SelectedSceneCard),
                    "Temporary game takeover preserves the selected scene");
                await vm.StopAsync();
                vm.SelectedDevice = devices[0];
                vm.SetOutputScope(new StudioOutputScope());
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { status = "passed", checks }));
                if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_CHROMA_UI_QA") == "1")
                {
                    var settingsPage = new SettingsPage();
                    var settingsContent = (Microsoft.UI.Xaml.Controls.Panel)settingsPage.FindName("SettingsGroupLighting");
                    var card = settingsContent.Children.OfType<Microsoft.UI.Xaml.Controls.Border>()
                        .Single(element => element.Name == "ChromaRestCard");
                    settingsContent.Children.Remove(card);
                    Localized.RefreshTree(card);
                    _studioScopeQaWindow.Content = new Microsoft.UI.Xaml.Controls.Grid
                    {
                        Padding = new Thickness(24),
                        Background = (Brush)Resources["CanvasBrush"],
                        Children = { card },
                    };
                    _studioScopeQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1100, 760));
                }
            }
            catch (Exception error)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { status = "failed", checks, error = error.ToString() }));
            }
        };
        _studioScopeQaWindow.Closed += (_, _) => page.ViewModel?.Dispose();
        _studioScopeQaWindow.Activate();
        return true;
    }

    private async Task RunStudioRecoveryQaAsync(string output)
    {
        var checks = new List<string>();
        void Check(bool pass, string name)
        {
            if (!pass) throw new InvalidOperationException(name);
            checks.Add(name);
        }
        var files = StudioDocumentSession.Files;
        var keyboard = new StudioDeviceOption("Keyboard", null, "qa-keys", 0x02D0, 6, 22, Category: "keyboard");
        var devices = new List<StudioDeviceOption>
        {
            new("Blade", null, "qa-blade", 0x029D, 6, 16, IsBlade: true, BladeFrameMode: StudioBladeFrameMode.Direct),
            keyboard,
        };
        byte? slot = 1;
        var writes = 0;
        var fail = false;
        LightingStudioViewModel Create(StudioHidOutputRouter? router = null)
        {
            var vm = new LightingStudioViewModel(new StudioScopeQaController(), () => [], () => devices, router,
                onboardProfileReader: (_, _, _) => Task.FromResult(slot));
            vm.SetOnboardProfileWriter((_, _, value, _) =>
            {
                writes++;
                if (fail) throw new InvalidOperationException("Rejected by device");
                slot = value;
                return Task.CompletedTask;
            });
            vm.RefreshDevices();
            return vm;
        }
        try
        {
            using (var editor = Create())
            {
                editor.RenameProfile("One");
                editor.SetPrimaryColor("#00FF00");
                await editor.ApplyAllAsync();
                Check(editor.SelectedOnboardProfileSlot == 1 && files.HasPlayback, "Apply binds the real slot");
                editor.SelectedOnboardProfileSlot = 2;
                await editor.PollOnboardProfilesAsync();
                for (var i = 0; i < 100 && !editor.CanApply; i++) await Task.Delay(20);
                Check(writes == 1 && editor.Profiles.Count == 2 && editor.SelectedOnboardProfileSlot == 2, "Verified slot creates a second profile");
                fail = true;
                editor.SelectedOnboardProfileSlot = 4;
                Check(editor.Profiles.Count == 2 && editor.SelectedOnboardProfileSlot == 2, "Failed switch commits nothing");
                editor.RenameProfile("Two");
                editor.SetPrimaryColor("#FF0000");
                await editor.ApplyAllAsync();
                var autosaved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                editor.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(editor.StatusText) && editor.StatusText.Contains(AppStrings.Text("LightingStudioAutosaved")))
                        autosaved.TrySetResult();
                };
                editor.SelectedProfile!.Title = "Two draft";
                if (await Task.WhenAny(autosaved.Task, Task.Delay(3000)) != autosaved.Task)
                    throw new InvalidOperationException($"Autosave timed out: {editor.SelectedProfile?.Title}, {editor.StatusText}");
                Check(files.Load(false).Project.SelectedProfile?.Title == "Two draft" &&
                    files.Load(true).Project.SelectedProfile?.Title == "Two", "Debounced edit stays out of playback");
                editor.RenameProfile("Draft at shutdown");
                editor.AddLayer();
                await editor.SaveAsync();
                editor.SelectedLayer!.Opacity = 37;
            }
            Check(files.Load(false).Project.SelectedProfile?.Title == "Draft at shutdown", "Exit drains the last edit");
            Check(files.Load(false).Project.SelectedProfile?.Items[0].Opacity == 37 &&
                files.Load(true).Project.SelectedProfile?.Items.Count == 1, "Exit saves a new layer's final opacity without changing live content");
            slot = 1;
            var page = new LightingStudioPage();
            page.Initialize(new StudioScopeQaController(), () => [], () => devices,
                onboardProfileReader: (_, _, _) => Task.FromResult(slot));
            using (var startup = page.ViewModel!)
            {
                startup.SetOnboardProfileWriter((_, _, _, _) => { writes++; return Task.CompletedTask; });
                Check(files.Load(false).Project.Profiles.Count == 2, "Creating the page does not replace a saved document");
                Check(await page.RestoreAppliedEffectAsync(), "Hidden page starts without opening Studio");
                page.OnNavigatedTo();
                Check(startup.Profiles.Count == 2 && files.Load(false).Project.SelectedProfile?.Title == "Draft at shutdown",
                    "Control initialization and automatic playback cannot save the temporary Default project");
                Check(startup.OutputSnapshot?.Title == "One" && startup.SelectedOnboardProfileSlot == 1 &&
                    startup.AppliedOutputIncludes("qa-keys"), "First frame follows the actual slot, not the saved selection");
                slot = 3;
                await startup.PollOnboardProfilesAsync();
                Check(!startup.AppliedOutputIncludes("qa-keys") && startup.AppliedOutputIncludes("qa-blade") &&
                    startup.SelectedOnboardProfileSlot == 0, "Unbound slot releases only the keyboard and leaves slot 1 selectable");
                slot = 2;
                await startup.PollOnboardProfilesAsync();
                Check(startup.OutputSnapshot?.Title == "Two" && startup.SelectedProfile?.Title == "Draft at shutdown" &&
                    startup.AppliedOutputIncludes("qa-keys"), "Reattach plays applied content, preserving the editor draft");
                await startup.SuspendForExternalAsync();
                slot = 1;
                await startup.ResumeAfterExternalAsync();
                Check(startup.OutputSnapshot?.Title == "One", "External hand-back rereads the slot");
                slot = 2;
                await startup.RearmOutputAfterWakeAsync();
                Check(startup.OutputSnapshot?.Title == "Two" && startup.SelectedLayer?.Opacity == 37,
                    "Wake restores the second slot without replacing its independently edited layer");
                slot = 1;
                await startup.PollOnboardProfilesAsync();
                page.OnNavigatedFrom();
            }
            Check(files.Load(false).Project.SelectedProfile?.Title == "Draft at shutdown", "Navigation and following hardware do not write the editor");
            devices.Remove(keyboard);
            using (var late = Create())
            {
                await late.LoadDocumentAsync(true);
                await late.LoadAsync();
                await late.ApplyAsync();
                slot = null;
                devices.Add(keyboard);
                await late.RebindManualOutputAsync();
                Check(!late.AppliedOutputIncludes("qa-keys"), "Unknown slot does not claim a late keyboard");
                slot = 1;
                await late.PollOnboardProfilesAsync();
                Check(late.AppliedOutputIncludes("qa-keys") && late.OutputSnapshot?.Title == "One" && writes == 2,
                    "First successful poll recovers without writing hardware");
                await late.StopAsync();
                Check(!files.HasPlayback && files.HasEditor, "Stop cannot revive a playback backup");
            }
            var saved = files.Load(false).Project;
            var second = new StudioDeviceOption("Other", null, "other", 0x02D0, 6, 22, Category: "keyboard");
            devices.Add(second);
            saved.SetOnboardBinding("other", 0x02D0, 1, saved.ResolveOnboardProfile("qa-keys", 1)!.Id);
            saved.SetOnboardBinding("other", 0x02D0, 2, saved.ResolveOnboardProfile("qa-keys", 2)!.Id);
            files.Save(StudioProjectCodec.Serialize(saved), true);
            byte other = 1;
            using (var pair = new LightingStudioViewModel(new StudioScopeQaController(), () => [], () => devices,
                onboardProfileReader: (id, _, _) => Task.FromResult(id == "other" ? other : slot)))
            {
                pair.RefreshDevices();
                await pair.LoadDocumentAsync(true);
                await pair.LoadAsync();
                await pair.ApplyAsync();
                other = 2;
                await pair.PollOnboardProfilesAsync();
                Check(pair.OutputSnapshot?.Title == "One" && pair.AppliedOutputIncludes("qa-keys") &&
                    !pair.AppliedOutputIncludes("other"), "A second keyboard cannot redirect the first keyboard's lighting");
                await pair.StopAsync();
            }
            devices.Remove(second);
            files.Save(StudioProjectCodec.SerializePlayback(saved, new(), StudioSceneCatalog.All[0]), true);
            slot = 2;
            using (var scene = Create())
            {
                await scene.LoadDocumentAsync(true);
                await scene.LoadAsync();
                await scene.ApplyAsync();
                Check(scene.Profiles.Count == 2 && scene.OutputSnapshot?.Title == StudioSceneCatalog.All[0].NameKey,
                    "Preset playback does not replace the two editable profiles");
                await scene.StopAsync();
            }
            using (var mixed = Create())
            {
                slot = 1;
                await mixed.ApplyAllAsync();
                mixed.DuplicateProfile();
                await mixed.ApplyAllAsync();
                Check(mixed.AppliedOutputIncludes("qa-blade") && !mixed.AppliedOutputIncludes("qa-keys") &&
                    mixed.StatusText.Contains(AppStrings.Text("LightingStudioRebind")),
                    "Conflicting slot keeps its binding and does not cancel other outputs");
                mixed.SelectProfile(mixed.Profiles[0]);
                await mixed.ApplyAllAsync();
                mixed.RemoveProfile();
                await mixed.PollOnboardProfilesAsync();
                Check(!mixed.AppliedOutputIncludes("qa-keys"), "Deleting the last binding keeps the released slot on firmware lighting");
                await mixed.StopAsync();
            }
            devices.Clear();
            var connection = StudioKeyboardCatalog.CreateConnection(new("qa-keys", 0x02D0, "Keyboard", 91, false))!;
            var firstRow = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
            byte[] Respond(byte[] report)
            {
                if (report[7] == 0x0F && report[8] == 0x03) firstRow.TrySetResult(report[14..17]);
                report[1] = 0x02;
                return report;
            }
            var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(Respond);
            var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport,
                frameSender: (_, data, _) => { Respond(data.ToArray()); return Task.CompletedTask; });
            var router = new StudioHidOutputRouter(service, () => devices.Contains(keyboard) ? [connection] : []);
            var unconnected = new StudioOutputScope { Mode = StudioOutputScopeMode.Selected };
            unconnected.Targets.Add(new("qa-keys", "Keyboard"));
            files.Save(StudioProjectCodec.SerializePlayback(saved, unconnected, null), true);
            using (var empty = Create(router))
            {
                await empty.LoadDocumentAsync(true);
                await empty.LoadAsync();
                await empty.ApplyAsync();
                Check(empty.IsManualReplayPending && files.HasPlayback, "Offline startup preserves the last applied snapshot");
                devices.Add(keyboard);
                slot = 5;
                await empty.RebindManualOutputAsync();
                Check(empty.IsApplied && !empty.AppliedOutputIncludes("qa-keys") && router.GetTargets().Count == 0,
                    "An unbound keyboard alone stays on firmware lighting and keeps listening");
                slot = 1;
                await empty.PollOnboardProfilesAsync();
                Check(empty.OutputSnapshot?.Title == "One" && empty.AppliedOutputIncludes("qa-keys"), "Slot change resumes after an unbound startup");
                var rgb = await firstRow.Task.WaitAsync(TimeSpan.FromSeconds(3));
                Check(rgb is [0, > 0, 0], $"First keyboard frame is slot 1 green, not black or slot 2 red: {string.Join(',', rgb)}");
                await empty.StopAsync();
            }
            files.Save(StudioProjectCodec.SerializePlayback(saved, unconnected, null), true);
            devices.Add(new("Blade", null, "qa-blade", 0x029D, 6, 16, IsBlade: true, BladeFrameMode: StudioBladeFrameMode.Direct));
            using (var manual = Create())
            {
                await manual.LoadAsync();
                var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                manual.BeforeApply = () => resume.Task;
                var applying = manual.ApplySelectedAsync(["qa-blade"]);
                Check(!applying.IsCompleted && !await manual.LoadDocumentAsync(playback: true) && !manual.HasStartupReplay,
                    "Startup playback yields even while manual Apply is waiting for hand-back");
                resume.SetResult();
                await applying;
                await manual.ApplyAsync();
                Check(manual.IsApplied && manual.AppliedOutputIncludes("qa-blade") && !manual.AppliedOutputIncludes("qa-keys"),
                    "A delayed startup apply preserves the manual target");
                await manual.StopAsync();
                await manual.ApplyAsync();
                Check(!manual.IsApplied && !files.HasPlayback, "Stop wins over queued startup playback");
            }
            await CheckStudioPeripheralsAsync(output, Check);
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { status = "passed", checks }));
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { status = "failed", checks, error = error.ToString() }));
        }
        finally { Exit(); }
    }

    private static async Task CheckStudioPeripheralsAsync(string output, Action<bool, string> check)
    {
        var files = StudioDocumentSession.Files;
        var project = StudioProject.CreateDefault();
        project.SelectedProfile!.Items[0].Params.Primary = new StudioRgb(22, 44, 66);
        files.Save(StudioProjectCodec.Serialize(project), false);
        files.Save(StudioProjectCodec.SerializePlayback(project, new(), null), true);
        var keys = new RazerKeyboardConnection("qa-wireless", 0x02CC, "Keyboard", 91, true, 0x02C9);
        var keyboard = StudioKeyboardCatalog.CreateConnection(keys)!;
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00CD)!;
        var mouse = new RazerHidDeviceConnection(definition, "qa-mouse", "qa-mouse", RazerHidEndpointState.Resolved,
            RazerHidDeviceService.GetCapabilities(definition), RazerHidDeviceService.GetLightingZoneCapabilities(definition), null);
        var keyboardFrame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mouseFrame = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exited = false;
        var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(report =>
        {
            if (report[7] == 0x0F && report[8] == 3)
                (report[13] == 12 ? mouseFrame : keyboardFrame).TrySetResult(report[14..17]);
            if (report[7] == 0x0F && report[8] == 2 && report[11] == 3) exited = true;
            report[1] = 2;
            return report;
        });
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        var profile = ProfileDocument.CreateDefault();
        await using var workspace = new RazerHidWorkspace(null, null, () => PowerSourceKind.FullPowerAdapter,
            () => profile, () => profile.Profiles[profile.ActiveProfileName], _ => Task.FromResult(true), new LocalDiagnosticLog(output + ".log"),
            () => false, () => [], null, null, () => new MachineSettings(), _ => Task.FromResult(true),
            _ => Task.CompletedTask, () => { }, _ => { }, null);
        var router = new StudioHidOutputRouter(service, () => [mouse, keyboard]) { UseBaselineAsync = workspace.UseStudioBaselineAsync };
        byte slot = 1;
        var restored = new List<string>();
        using var vm = new LightingStudioViewModel(null, () => [], () =>
            [new("Mouse", null, mouse.InstanceId, 0x00CD, 1, 13, Category: "mouse"),
             new("Keyboard", null, keyboard.InstanceId, 0x02CC, 7, 22, Category: "keyboard")], router,
            restoreAfterExternal: ids => { restored.AddRange(ids); return Task.CompletedTask; },
            onboardProfileReader: (_, _, _) => Task.FromResult<byte?>(slot));
        vm.RefreshDevices();
        await vm.LoadDocumentAsync(true);
        await vm.LoadAsync();
        await vm.ApplyAsync();
        var keyRgb = await keyboardFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var mouseRgb = await mouseFrame.Task.WaitAsync(TimeSpan.FromSeconds(3));
        check(keyRgb is [22, 44, 66] && mouseRgb is [22, 44, 66], "Global playback sends non-black frames to 02C9 and 00CD");
        slot = 3;
        await vm.PollOnboardProfilesAsync();
        check(vm.AppliedOutputIncludes(keyboard.InstanceId) && vm.AppliedOutputIncludes(mouse.InstanceId) &&
            vm.SelectedOnboardProfileSlot == 0, "An unrelated hardware slot change keeps both global outputs");
        await vm.StopAsync();
        check(exited && restored.SequenceEqual([keyboard.InstanceId]) && router.OwnedInstanceIds.Count == 0,
            "Mouse without a saved effect leaves custom mode and the keyboard goes to its own card");
        var keyboardEffect = (byte)RazerChromaEffect.CustomFrame;
        var card = new RazerKeyboardViewModel(keys, new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(report =>
        {
            if (report[8] == 2) keyboardEffect = report[11];
            report[11] = keyboardEffect;
            report[1] = 2;
            return report;
        }), () => profile, _ => Task.FromResult(true));
        await card.RestoreLightingAfterExternalAsync(PowerSourceKind.FullPowerAdapter, CancellationToken.None);
        check(keyboardEffect == (byte)RazerChromaEffect.Spectrum, "Keyboard without a saved effect exits custom mode");
        profile.Devices[card.ProfileDeviceKey] = new() { Chroma = new() { Effect = "Off" } };
        await card.RestoreLightingAfterExternalAsync(PowerSourceKind.FullPowerAdapter, CancellationToken.None);
        check(keyboardEffect == 0, "A saved Off effect takes precedence over the exit effect");
        var saved = new ChromaProfileSettings { Effect = "Spectrum", BrightnessPercent = 65 };
        profile.Devices[card.ProfileDeviceKey] = new() { Chroma = saved };
        await card.RestoreLightingAfterExternalAsync(PowerSourceKind.FullPowerAdapter, CancellationToken.None);
        check(keyboardEffect == (byte)RazerChromaEffect.Spectrum, "Legacy keyboard restores without a brightness command");
        saved.BrightnessPercent = 0;
        await card.RestoreLightingAfterExternalAsync(PowerSourceKind.FullPowerAdapter, CancellationToken.None);
        check(keyboardEffect == 0, "Legacy keyboard stays dark at zero brightness");

        var dark = new LightingProfile();
        profile.Devices[ProfileResolver.GetDeviceKey(mouse.ToDescriptor())] = new() { Lighting = dark };
        await using var mouseCard = new RazerHidDeviceViewModel(service, mouse, lightingProfileResolver: (_, _) => dark);
        RazerHidLightingEffect? written = null;
        service.LightingEffectApplied += (_, settings) => written = settings.Effect;
        foreach (var (parameter, value) in new[] { ("brightness", "0"), ("enabled", "false") })
        {
            dark.Parameters.Clear();
            dark.Parameters[parameter] = value;
            written = null;
            check(!await workspace.UseStudioBaselineAsync(mouse) &&
                await mouseCard.RestoreConfiguredLightingAfterExternalAsync(CancellationToken.None) &&
                written == RazerHidLightingEffect.Off, $"Mouse stays dark for {parameter}={value}");
        }
    }

    private sealed class StudioScopeQaController : IBladeLightingController
    {
        public event Action<string, Exception>? RestoreFailed { add { } remove { } }
        public Task RuntimeCompletion => Task.CompletedTask;
        public int Applies { get; private set; }
        public int Stops { get; private set; }
        public bool FailNextStop { get; set; }
        public Task ApplyAsync(IReadOnlyList<DeviceDescriptor> devices, BladeLightingEffect effect,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync()
        {
            Stops++;
            if (FailNextStop)
            {
                FailNextStop = false;
                throw new InvalidOperationException("Simulated Blade stop failure.");
            }
            return Task.CompletedTask;
        }
        public Task SetDisplayAvailableAsync(bool available, IReadOnlyList<DeviceDescriptor>? devices = null) => Task.CompletedTask;
        public Task ApplyExternalAsync(IReadOnlyList<DeviceDescriptor> devices, ISoftwareLightingFrameSource source,
            bool restorePersistentEffect = true, CancellationToken cancellationToken = default)
        { Applies++; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
#endif
