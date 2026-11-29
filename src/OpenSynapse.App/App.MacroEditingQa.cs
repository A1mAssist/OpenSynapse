#if DEBUG
using System.Text.Json;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task VerifyMacroEditingRegressionAsync()
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        static string Steps(MacroDefinition macro) => JsonSerializer.Serialize(macro.Steps);
        var directory = Path.Combine(Path.GetTempPath(), "opensynapse-macro-editing-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = new ProfileStore(Path.Combine(directory, "profiles.json"));
        var document = ProfileDocument.CreateDefault();
        ProfileCatalog.Create(document, "Other");
        var profile = document.Profiles[document.ActiveProfileName];
        var first = new MacroDefinition
        {
            Id = "first", Name = "Click",
            Steps = [new() { Kind = MacroStepKind.Delay, DelayMilliseconds = 10 },
                new() { Kind = MacroStepKind.Loop, Children = [
                    new() { Kind = MacroStepKind.Delay, DelayMilliseconds = 20 },
                    new() { Kind = MacroStepKind.Text, Text = "nested" }] }],
        };
        var second = new MacroDefinition { Id = "second", Name = "Other macro",
            Steps = [new() { Kind = MacroStepKind.Text, Text = "second" }] };
        profile.Macros.AddRange([first, second]);
        await store.SaveAsync(document);
        var failSave = false;
        async Task<bool> Save(CancellationToken token)
        {
            if (failSave)
            {
                MacroLibrary.NormalizeOnSave(document);
                throw new IOException("Simulated disk failure after normalization.");
            }
            await store.SaveAsync(document, token);
            return true;
        }
        var workspace = new MacroWorkspace(() => profile, Save, new LocalDiagnosticLog(),
            new KeypadQaSink(), () => document);
        try
        {
            workspace.RefreshMacroState();
            workspace.SelectedMacro = workspace.Items.Single(row => row.Id == first.Id);
            var draft = workspace.EditableMacro!;
            var before = Steps(first);
            workspace.SelectedStep = null;
            await workspace.AddMacroDelayAsync();
            Require(workspace.HasMacroDraftChanges && Steps(first) == before, "Adding a step changed the live macro.");
            await store.SaveAsync(document);
            var loaded = await store.LoadAsync();
            Require(Steps(loaded.Profiles[loaded.ActiveProfileName].Macros.Single(m => m.Id == first.Id)) == before,
                "An unrelated profile save persisted the draft.");
            var rowBeforeSave = workspace.Steps.First(row => row.Depth == 1 && row.IsDelay);
            Require(await workspace.SaveMacroDraftsAsync(), workspace.StatusText);
            Require(ReferenceEquals(draft, workspace.EditableMacro) && rowBeforeSave.Owner.Contains(rowBeforeSave.Step),
                "Saving invalidated the editor's step references.");
            workspace.SelectedStep = rowBeforeSave;
            await workspace.DeleteSelectedMacroStepAsync();
            workspace.SelectedStep = workspace.Steps.First(row => row.Depth == 0 && row.IsDelay);
            await workspace.MoveSelectedMacroStepAsync(1);
            workspace.SelectedStep = workspace.Steps.First(row => row.IsLoop);
            await workspace.AddMacroComboStepAsync(MacroModifierKeys.Control,
                new MacroInput { Kind = MacroInputKind.Keyboard, VirtualKey = 0x41 });
            var group = workspace.Steps.First(row => row.HasGroup);
            await store.SaveAsync(document);
            await workspace.DeleteMacroStepAsync(group);
            Require(!workspace.Steps.Any(row => row.HasGroup) && !workspace.Steps.Any(row => row.Depth == 1 && row.IsDelay),
                "Nested/group deletion left actions behind after persistence.");
            Require(await workspace.SaveMacroDraftsAsync(), workspace.StatusText);
            before = Steps(first);
            loaded = await store.LoadAsync();
            Require(loaded.Profiles.Values.All(p => Steps(p.Macros.Single(m => m.Id == first.Id)) == before),
                "Saved edits did not reach every profile.");

            workspace.EditableMacro!.Name = "Unsaved name";
            workspace.SelectedStep = null;
            await workspace.AddMacroTextStepAsync("draft only");
            failSave = true;
            Require(!await workspace.SaveMacroDraftsAsync(), "A failed save reported success.");
            Require(workspace.HasMacroDraftChanges && first.Name == "Click" &&
                document.Profiles.Values.All(p => Steps(p.Macros.Single(m => m.Id == first.Id)) == before),
                "A failed save discarded the draft or changed the shared recording.");
            failSave = false;
            workspace.DiscardMacroDrafts();
            Require(!workspace.HasMacroDraftChanges && workspace.StatusText.Length == 0 &&
                Steps(workspace.EditableMacro!.Definition) == before,
                "Discard did not restore the saved recording.");

            await workspace.AddMacroReferenceStepAsync(second.Id);
            workspace.SelectedMacro = workspace.Items.Single(row => row.Id == second.Id);
            await workspace.AddMacroReferenceStepAsync(first.Id);
            Require(!await workspace.SaveMacroDraftsAsync() && workspace.HasMacroDraftChanges,
                "Saving two drafts accepted a cycle between their references.");
            workspace.DiscardMacroDrafts();
            workspace.SelectedMacro = workspace.Items.Single(row => row.Id == first.Id);
            await workspace.AddMacroTextStepAsync("new recording");
            first.Trigger = new MacroTrigger
            {
                Input = new MacroInput { Kind = MacroInputKind.RazerKey, DeviceId = 0x009C, RazerKeyCode = 33 },
                SoftwareBinding = new MacroSoftwareBinding { ProductId = 0x009C, ButtonId = 0x0C },
            };
            first.Enabled = false;
            first.Name = "Renamed externally";
            Require(await workspace.SaveMacroDraftsAsync(), workspace.StatusText);
            Require(first.Trigger.Input.RazerKeyCode == 33 && !first.Enabled && first.Name == "Renamed externally",
                "Saving the recording overwrote a newer binding, toggle or name.");

            var exportPath = Path.Combine(directory, "Click.osmacro");
            await workspace.ExportSelectedMacroAsync(exportPath);
            Require(File.Exists(exportPath), "Export fixture was not written.");
            failSave = true;
            await workspace.ImportMacroAsync(exportPath);
            await workspace.CreateMacroAsync();
            await workspace.CopySelectedMacroAsync();
            failSave = false;
            Require(workspace.Items.Count == 2 && document.MacroLibrary.Count == 2 &&
                document.Profiles.Values.All(p => p.Macros.Count == 2),
                "Failed import/create/copy left a recording in another profile or the shared library.");
            var restoring = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var restored = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            workspace.SoftwareBindingRestorer = async (_, _) =>
            {
                restoring.TrySetResult();
                return await restored.Task;
            };
            var deletion = workspace.DeleteMacroAsync(first.Id);
            await restoring.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Require(!workspace.CanManageMacros, "Delete did not lock library mutations during hardware restore.");
            workspace.SelectedMacro = workspace.Items.Single(row => row.Id == second.Id);
            await workspace.ImportMacroAsync(exportPath);
            await workspace.DeleteMacroAsync(second.Id);
            Require(workspace.Items.Count == 2, "A competing import/delete ran during hardware restore.");
            restored.SetResult(true);
            await deletion;
            Require(workspace.CanManageMacros && workspace.Items.Count == 1 && workspace.SelectedMacro!.Id == second.Id,
                "Delete removed a later selection or failed to unlock.");
            await workspace.ImportMacroAsync(exportPath);
            var importedId = workspace.SelectedMacro!.Id;
            Require(importedId != first.Id && importedId != second.Id && workspace.Items.Count == 2,
                "Reimport reused an old macro ID.");
            await workspace.DeleteMacroAsync(first.Id);
            Require(workspace.Items.Any(row => row.Id == second.Id) && workspace.Items.Any(row => row.Id == importedId),
                "A stale delete removed the reimported macro.");
        }
        finally
        {
            workspace.Dispose();
            Directory.Delete(directory, recursive: true);
        }
    }
}
#endif
