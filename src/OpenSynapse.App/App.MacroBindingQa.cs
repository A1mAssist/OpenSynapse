#if DEBUG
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
