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
