#if DEBUG
using System.Reflection;
using System.Threading.Channels;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task VerifyMacroPlaybackShortcutsAsync()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
        }
        var profile = ProfileDocument.CreateDefault().Profiles.Values.First();
        var side = RazerMouseMacroTriggerResolver.Resolve(0x009C, 4, false)!;
        var other = RazerMouseMacroTriggerResolver.Resolve(0x009C, 5, false)!;
        var f13 = MacroKeyCatalog.ExtendedFunctionKeys[0].Input;
        var stop = new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0x79 };
        profile.Shortcuts.MacroPlaybackStart = side;
        profile.Macros.Add(new() { Name = "Selected", Enabled = false, Trigger = new() { Input = f13 },
            Steps = [new() { Kind = MacroStepKind.Text, Text = "selected" }] });
        profile.Macros.Add(new() { Name = "Bound", Trigger = new() { Input = other },
            Steps = [new() { Kind = MacroStepKind.Text, Text = "bound" }] });
        var output = Channel.CreateUnbounded<string>();
        var workspace = new MacroWorkspace(() => profile, _ => Task.FromResult(true), new LocalDiagnosticLog(),
            new KeypadQaSink(text => output.Writer.TryWrite(text)));
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var runtime = (MacroRuntime)typeof(MacroWorkspace).GetField("_macroRuntime", flags)!.GetValue(workspace)!;
        // Drive the real matcher without listening to or sending any OS input.
        typeof(MacroRuntime).GetField("_installInputHooks", flags)!.SetValue(runtime, false);
        var handle = typeof(MacroRuntime).GetMethod("HandleInput", flags)!.CreateDelegate<Func<MacroInputEvent, bool>>(runtime);
        bool Key(MacroInput input, bool down) => handle(new(input, down, Environment.TickCount64));
        var timeout = TimeSpan.FromSeconds(1);
        async Task ExpectAsync(string text)
        {
            var actual = await output.Reader.ReadAsync().AsTask().WaitAsync(timeout);
            using var finished = new CancellationTokenSource(timeout);
            while (runtime.IsPlaying || workspace.IsMacroPlaying) await Task.Delay(1, finished.Token);
            Check(actual == text && !workspace.IsMacroPlaybackCountdown, $"Expected {text}, received {actual}.");
        }
        try
        {
            workspace.SetMacroDispatcher(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread());
            workspace.InitializeMacroRuntime();
            var bound = profile.Macros[1];
            var conflict = AppStrings.Text("MacroVirtualTriggerShortcutConflict");
            Check(await workspace.TryApplyMacroBindingAsync(bound.Id, side, MacroTriggerMode.Press,
                MacroPlaybackMode.Once, 1, false, null) == conflict && bound.AllTriggers.Count() == 1,
                "Device page bound the play shortcut to another macro.");
            var capture = workspace.CaptureMacroPlaybackStartShortcutAsync();
            Check(Key(other, true) && Key(other, false), "Side shortcut capture failed.");
            await capture.WaitAsync(timeout);
            Check(profile.Shortcuts.MacroPlaybackStart?.Matches(side) == true && workspace.StatusText.Contains(bound.Name),
                "Shortcut capture stole a device trigger.");
            Check(!Key(f13, true) && !Key(f13, false), "A disabled trigger ran.");
            Check(Key(side, true) && Key(side, true) && Key(side, false), "Side shortcut not consumed.");
            Check(!workspace.IsMacroPlaybackCountdown, "Side shortcut entered the editor countdown.");
            await ExpectAsync("selected");
            Check(!output.Reader.TryPeek(out _), "Key repeat restarted playback.");

            // Change selection before the queued input callback can run.
            Check(Task.Run(() => { Key(side, true); Key(side, false); }).Wait(timeout), "Shortcut blocked the input thread.");
            workspace.SelectedMacro = workspace.Items[1];
            await Task.Yield();
            Check(!output.Reader.TryPeek(out _) && !workspace.IsMacroPlaybackCountdown, "Queued shortcut crossed selection.");
            workspace.SelectedMacro = workspace.Items[0];

            var preview = workspace.PlaySelectedMacroAsync();
            Check(workspace.IsMacroPlaybackCountdown && Key(stop, true) && Key(stop, false), "F10 did not stop the countdown.");
            await preview.WaitAsync(timeout);
            Check(!output.Reader.TryPeek(out _), "Cancelled preview sent input.");

            preview = workspace.PlaySelectedMacroAsync();
            await Task.Run(() => { Key(side, true); Key(side, false); });
            await ExpectAsync("selected");
            await preview.WaitAsync(timeout);
            Check(!workspace.IsMacroPlaybackCountdown && workspace.StatusText == AppStrings.Text("MacroPlayed"),
                "A stale preview overwrote shortcut playback.");

            Check(Key(side, true), "Global side shortcut was lost.");
            await ExpectAsync("selected");
            preview = workspace.PlaySelectedMacroAsync();
            other.InstanceId = "macro-side-qa";
            other.DeviceId = 0x009C;
            // A rule can still put a specific device binding on the global shortcut.
            workspace.SetDeviceMacroResolver(_ => [new MacroDefinition { Name = "Rule", Trigger = new() { Input = side },
                Steps = [new() { Kind = MacroStepKind.Text, Text = "rule" }] }]);
            var mapped = side.Clone();
            mapped.InstanceId = other.InstanceId;
            mapped.DeviceId = other.DeviceId;
            Check(workspace.TryHandleDeviceMacroInput(mapped, true, false) && workspace.TryHandleDeviceMacroInput(mapped, false, false),
                "Rule side trigger not consumed.");
            await preview.WaitAsync(timeout);
            await ExpectAsync("rule");
            Check(Key(side, false), "Device rule swallowed the other mouse's release.");
            workspace.SetDeviceMacroResolver(null);
            profile.Shortcuts.MacroPlaybackStart = other;
            workspace.RefreshMacroState();
            Check(workspace.TryHandleDeviceMacroInput(other, true, false) && workspace.TryHandleDeviceMacroInput(other, false, false),
                "Device side trigger not consumed.");
            await ExpectAsync("bound");
            Check(!output.Reader.TryPeek(out _), "Device trigger left a duplicate preview.");

            profile.Macros[0].Enabled = true;
            workspace.RefreshMacroState();
            workspace.SelectedMacro = workspace.Items[1];
            Check(Key(f13, true) && Key(f13, false), "Enabled F13 not consumed.");
            await ExpectAsync("selected");

            profile.Shortcuts.MacroPlaybackStart = MacroKeyCatalog.ExtendedFunctionKeys[1].Input;
            profile.Macros[1].Steps[0].DelayMilliseconds = 100;
            workspace.RefreshMacroState();
            var started = System.Diagnostics.Stopwatch.StartNew();
            Check(Key(profile.Shortcuts.MacroPlaybackStart, true) && Key(profile.Shortcuts.MacroPlaybackStart, false),
                "Keyboard shortcut not consumed.");
            await ExpectAsync("bound");
            Check(started.ElapsedMilliseconds >= 80, "Shortcut discarded the first step's own delay.");

            using var hook = new MacroInputHook(handle) { IsPlaybackActive = () => runtime.IsPlaying };
            profile.Macros[0].Enabled = false;
            var middle = new MacroInput { Kind = MacroInputKind.MouseButton, MouseButton = 3 };
            foreach (var (input, injected) in new[] { (f13, 0x10u), (middle, 1u) })
            {
                profile.Shortcuts.MacroPlaybackStart = input;
                workspace.RefreshMacroState();
                for (var press = 0; press < 2; press++)
                {
                    Check(hook.DispatchKeyOrButton(input, true, injected, 42) && runtime.IsPlaying,
                        "A driver shortcut stayed latched after release.");
                    Check(!hook.DispatchKeyOrButton(input, false, injected, WindowsMacroInputSink.InjectionTag) &&
                        !hook.DispatchKeyOrButton(input, false, injected, 43) &&
                        !hook.DispatchKeyOrButton(stop, true, 0x10, 42), "Unrelated injected input reached playback.");
                    Check(hook.DispatchKeyOrButton(input, true, injected, 42) &&
                        hook.DispatchKeyOrButton(input, false, injected, 42), "Driver repeat or release escaped playback.");
                    await ExpectAsync("bound");
                }
            }
        }
        finally { workspace.Dispose(); }
    }

    private static async Task VerifyVirtualFunctionTriggersAsync()
    {
        static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
        var fixture = new MacroExecutionQaFixture();
        await fixture.OpenAsync();
        try
        {
            var physical = new MacroInput { Kind = MacroInputKind.RazerKey, DeviceId = 0x009C, RazerKeyCode = 33 };
            var error = await fixture.Workspace.TryApplyMacroBindingAsync(fixture.Macro.Id, physical,
                MacroTriggerMode.Press, MacroPlaybackMode.Once, 1, false,
                new MacroSoftwareBinding { ProductId = 0x009C, ButtonId = 0x0C });
            Require(error is null, error ?? string.Empty);
            foreach (var key in MacroKeyCatalog.ExtendedFunctionKeys)
                await fixture.Workspace.SetVirtualFunctionTriggerAsync(key, enabled: true);
            Require(fixture.Macro.AllTriggers.Count() == 13 && fixture.Macro.Trigger!.Input.Matches(physical),
                "Adding virtual keys replaced the device binding: " + fixture.Workspace.StatusText);

            await fixture.ReloadAsync();
            Require(fixture.Macro.AllTriggers.Count() == 13 &&
                fixture.Macro.SoftwareBinding?.ButtonId == 0x0C, "Virtual triggers did not survive reload.");
            foreach (var key in MacroKeyCatalog.ExtendedFunctionKeys)
                Require(fixture.Macro.FindTrigger(key.Input, false) is not null, key.Label + " was lost on reload.");

            await fixture.Workspace.CreateMacroAsync();
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(MacroKeyCatalog.ExtendedFunctionKeys[0], enabled: true);
            Require(!fixture.Workspace.SelectedMacro!.Definition.AllTriggers.Any() &&
                fixture.Workspace.StatusText.Contains(fixture.Macro.Name, StringComparison.Ordinal),
                "A conflicting virtual trigger was accepted.");
            fixture.Workspace.SelectedMacro = fixture.Workspace.Items.Single(row => row.Id == fixture.Macro.Id);
            var last = MacroKeyCatalog.ExtendedFunctionKeys[^1];
            fixture.FailNextSave = true;
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(last, enabled: false);
            Require(fixture.Macro.AllTriggers.Count() == 13, "Failed removal lost a virtual trigger.");
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(last, enabled: false);
            Require(fixture.Macro.AllTriggers.Count() == 12, "A virtual trigger could not be removed.");
            fixture.FailNextSave = true;
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(last, enabled: true);
            Require(fixture.Macro.AllTriggers.Count() == 12, "Failed save kept a new virtual trigger.");
            fixture.Profile.Shortcuts.MacroPlaybackStart = last.Input.Clone();
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(last, enabled: true);
            Require(fixture.Macro.AllTriggers.Count() == 12 &&
                fixture.Workspace.StatusText == AppStrings.Text("MacroVirtualTriggerShortcutConflict"),
                "A virtual trigger hid the playback shortcut.");
            fixture.Profile.Shortcuts.MacroPlaybackStart = null;
            fixture.Profile.Shortcuts.MacroPlaybackStop = last.Input.Clone();
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(last, enabled: true);
            Require(fixture.Macro.AllTriggers.Count() == 12, "A virtual trigger hid the stop shortcut.");
            fixture.Profile.Shortcuts.MacroPlaybackStop = null;
            await fixture.Workspace.SetVirtualFunctionTriggerAsync(last, enabled: true);

            foreach (var key in MacroKeyCatalog.ExtendedFunctionKeys)
            {
                fixture.Workspace.KeyPicker.Selected = new MacroKeyOptionViewModel(key);
                fixture.Workspace.SelectedStep = null;
                await fixture.Workspace.AddMacroStepFromPickerAsync();
            }
            Require(await fixture.Workspace.SaveMacroDraftsAsync(), fixture.Workspace.StatusText);
            await fixture.ReloadAsync();
            Require(fixture.Macro.Steps.Where(step => step.Input is not null)
                .Select(step => step.Input!.VirtualKey).SequenceEqual(Enumerable.Range(0x7C, 12)),
                "The picker did not persist all twelve function keys.");
            foreach (var key in MacroKeyCatalog.ExtendedFunctionKeys)
                await fixture.Workspace.SetVirtualFunctionTriggerAsync(key, enabled: false);
            await fixture.ReloadAsync();
            Require(fixture.Macro.AllTriggers.Count() == 1 && fixture.Macro.Trigger!.Input.Matches(physical) &&
                fixture.Macro.SoftwareBinding?.ButtonId == 0x0C, "Removing virtual keys changed the device binding.");
        }
        finally { fixture.Workspace.Dispose(); }
    }

    private static async Task VerifySoftwareMacroBindingRegressionAsync()
    {
        await VerifyMacroPlaybackShortcutsAsync();
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        MacroInput Input(byte id)
        {
            var input = RazerMouseMacroTriggerResolver.Resolve(0x009C, id, isNaga: false)!;
            input.InstanceId = "software-macro-qa";
            return input;
        }
        var profile = ProfileDocument.CreateDefault().Profiles.Values.First();
        var key = new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0x43 };
        var macro = new MacroDefinition
        {
            Id = "qa-macro", Name = "QA macro",
            DefaultTriggerMode = MacroTriggerMode.HoldRepeat, PlaybackMode = MacroPlaybackMode.RepeatUntilStopped,
            Steps = [new MacroStep { Kind = MacroStepKind.Input, Input = key, IsDown = true, AutoRelease = false }],
        };
        profile.Macros.Add(macro);
        var failSave = false;
        var restoring = false;
        var saves = 0;
        Task<bool> Save(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            saves++;
            if (failSave)
            {
                restoring = true;
                throw new IOException("QA disk failure");
            }
            return Task.FromResult(true);
        }
        var macros = new MacroWorkspace(() => profile, Save, new LocalDiagnosticLog(), new KeypadQaSink());
        try
        {
            macros.RefreshMacroState();
            var transport = new MappingReviewQaTransport([1, 2, 3, 4, 5, 0x0B, 0x0C, 9, 10]);
            var mapping = new RazerHidMappingViewModel(transport, canWrite: true, productId: 0x009C,
                localMacros: () => profile.Macros, softwareTriggerResolver: Input,
                softwareTriggerBinder: macros.TryApplyMacroBindingAsync,
                softwareTriggerClearer: macros.TryClearMacroTriggerAsync)
                { DeviceInstanceId = "software-macro-qa" };
            await mapping.ReadAsync();
            Require(mapping.IsLoaded && !mapping.HasError, "Mapping did not load: " + mapping.ErrorText);
            void SelectMacro(byte id)
            {
                var row = mapping.Rows.Single(item => item.ButtonId == id);
                row.GroupIndex = (int)RazerHidMappingGroup.Macro;
                row.MacroTargetIndex = (int)MacroExecutionTarget.Software;
                row.OptionIndex = 0;
            }
            SelectMacro(0x0C);
            await mapping.ApplyAsync();
            Require(transport.Writes == 0 && saves == 0 && !macro.AllTriggers.Any() &&
                mapping.ErrorText == AppStrings.Text("MacroHoldRequiresSinglePlayback"),
                "Invalid hold changed hardware or lost its specific error: " + mapping.ErrorText);
            var error = await macros.TryApplyMacroBindingAsync(macro.Id, Input(0x0C), MacroTriggerMode.HoldRepeat,
                MacroPlaybackMode.RepeatUntilStopped, 1, false, null);
            Require(error == AppStrings.Text("MacroHoldRequiresSinglePlayback") && !macro.AllTriggers.Any(),
                "Binder swallowed its validation failure.");

            macro.Steps = MacroStepFactory.CreateCombo(MacroModifierKeys.Control, key).ToList();
            SelectMacro(0x0B);
            var original = await transport.GetAssignmentAsync(0x0B, 0);
            failSave = true;
            var timedOut = false;
            transport.BeforeWrite = async (id, token) =>
            {
                if (restoring && id == 0x0C && !timedOut)
                {
                    timedOut = true;
                    await Task.Delay(Timeout.Infinite, token);
                }
                token.ThrowIfCancellationRequested();
            };
            await mapping.ApplyAsync();
            var restored = await transport.GetAssignmentAsync(0x0B, 0);
            Require(timedOut && mapping.ErrorText.Contains("QA disk failure", StringComparison.Ordinal) &&
                !macro.AllTriggers.Any() && restored.FunctionId == original.FunctionId &&
                restored.Data.SequenceEqual(original.Data),
                "One timed-out restore canceled the remaining keys, or the save error was lost: " + mapping.ErrorText);

            transport.BeforeWrite = null;
            failSave = false;
            await transport.SetAssignmentAsync(0x0C, 0, original.FunctionId, original.Data);
            await mapping.ApplyAsync();
            Require(!mapping.HasError && macro.AllTriggers.Count() == 2 &&
                macro.AllTriggers.All(trigger => macro.EffectivePlaybackMode(trigger) == MacroPlaybackMode.RepeatUntilStopped),
                "Balanced repeating macro did not bind to both keys: " + mapping.ErrorText);
            await mapping.ReadAsync();
            foreach (var id in new byte[] { 0x0B, 0x0C })
                Require(mapping.Rows.Single(row => row.ButtonId == id).SoftwareMacroId == macro.Id &&
                    (await transport.GetAssignmentAsync(id, 0)).FunctionId == RazerHidMappingFunctions.Off,
                    "Binding did not survive reopening the mapping page.");
        }
        finally { macros.Dispose(); }
    }
}
#endif
