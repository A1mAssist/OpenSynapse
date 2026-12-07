#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    public sealed record MacroExecutionQaModel(MacroWorkspace Macros);

    private bool TryLaunchMacroExecutionQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MACRO_EXECUTION_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Macro QA requires an isolated instance.");
        var root = new Grid { RowSpacing = 8, Background = (Brush)Resources["CanvasBrush"] };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        var controls = new StackPanel { Margin = new Thickness(24, 12, 24, 0), Spacing = 8 };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var status = new TextBlock { Text = "LOADING", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaMacroResult");
        controls.Children.Add(buttons); controls.Children.Add(status); root.Children.Add(controls);
        var page = new MacrosPage(); Grid.SetRow(page, 1); root.Children.Add(page);
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Macro Execution QA", Content = root };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1440, 1100));
        _settingAutoApplyQaWindow.Activate();
        _ = LoadAsync();
        return true;

        async Task LoadAsync()
        {
            try
            {
                var fixture = new MacroExecutionQaFixture();
                await fixture.OpenAsync();
                page.DataContext = new MacroExecutionQaModel(fixture.Workspace!);
                AddButton("QaMacroRead", "检查保存", async () =>
                {
                    var saved = await fixture.Store.LoadAsync();
                    var macro = saved.Profiles[saved.ActiveProfileName].Macros.Single();
                    status.Text = $"STATE trigger={macro.DefaultTriggerMode} playback={macro.PlaybackMode} repeat={macro.RepeatCount} saves={fixture.Saves}";
                });
                AddButton("QaMacroReopen", "重新打开", async () =>
                {
                    await fixture.ReloadAsync();
                    page.DataContext = new MacroExecutionQaModel(fixture.Workspace!);
                    status.Text = "REOPENED";
                });
                AddButton("QaMacroFail", "模拟保存失败", () =>
                {
                    fixture.FailNextSave = true; status.Text = "FAILURE ARMED"; return Task.CompletedTask;
                });
                AddButton("QaMacroMapping", "查看按键绑定", async () =>
                {
                    var mapping = new RazerHidMappingViewModel(new MappingReviewQaTransport([4, 5]), true,
                        productId: 0x00C5, localMacros: () => fixture.Profile.Macros,
                        softwareTriggerResolver: id => new MacroInput { Kind = MacroInputKind.MouseButton, MouseButton = id },
                        softwareTriggerBinder: fixture.Workspace.TryApplyMacroBindingAsync);
                    await mapping.ReadAsync();
                    var row = mapping.Rows.First(item => item.ButtonId == 4);
                    row.GroupIndex = (int)RazerHidMappingGroup.Macro; row.OptionIndex = 0;
                    var view = new RazerMappingView();
                    var editor = (FrameworkElement)((DataTemplate)view.Resources["MappingEditorTemplate"]).LoadContent();
                    editor.DataContext = row;
                    var card = new Border { Style = (Style)Resources["CardStyle"], Padding = new Thickness(20),
                        Margin = new Thickness(24), MaxWidth = 560, Child = editor, HorizontalAlignment = HorizontalAlignment.Center };
                    Grid.SetRow(card, 1); root.Children.Remove(page); root.Children.Add(card);
                    Localized.RefreshTree(card);
                    status.Text = "MAPPING";
                });
                AddButton("QaVirtualFunctionRegression", "F13–F24 回归", async () =>
                {
                    await VerifyVirtualFunctionTriggersAsync();
                    status.Text = "PASS: F13–F24 binding, conflict, reload, rollback, picker and removal";
                });
                AddButton("QaMacroRegression", "运行回归", async () =>
                {
                    await VerifyMacroExecutionRegressionAsync();
                    await VerifySoftwareMacroBindingRegressionAsync();
                    await VerifyMacroEditingRegressionAsync();
                    status.Text = "PASS: inheritance, all bindings, profile reload, stale mapping, rollback, retry, drafts, validation, context";
                });
                _settingAutoApplyQaWindow.Closed += (_, _) => fixture.Workspace?.Dispose();
                Localized.RefreshTree(root);
                status.Text = "READY";
            }
            catch (Exception error) { status.Text = "FAIL " + error; }
        }

        void AddButton(string id, string label, Func<Task> action)
        {
            var button = new Button { Content = label, Style = (Style)Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                button.Focus(FocusState.Programmatic);
                button.IsEnabled = false;
                try { await action(); }
                catch (Exception error) { status.Text = "FAIL " + error; }
                finally { button.IsEnabled = true; }
            };
            buttons.Children.Add(button);
        }
    }

    private sealed class MacroExecutionQaFixture
    {
        internal ProfileDocument Document = ProfileDocument.CreateDefault();
        internal ProfileDefinition Profile => Document.Profiles[Document.ActiveProfileName];
        internal readonly ProfileStore Store = new(AppDataPaths.Combine("macro-execution-" + Guid.NewGuid().ToString("N") + ".json"));
        internal MacroWorkspace Workspace = null!;
        internal bool FailNextSave;
        internal int Saves;
        internal MacroDefinition Macro => Profile.Macros[0];
        internal async Task OpenAsync()
        {
            Profile.Macros.Add(new() { Id = "macro-execution", Name = "拍火冰",
                Steps = [new() { Kind = MacroStepKind.Delay, DelayMilliseconds = 10 }] });
            await Store.SaveAsync(Document);
            ProfileCatalog.Create(Document, "Other");
            await Store.SaveAsync(Document);
            await ReloadAsync();
        }
        internal async Task ReloadAsync()
        {
            Workspace?.Dispose();
            Document = await Store.LoadAsync();
            Workspace = new MacroWorkspace(() => Profile, SaveAsync, new LocalDiagnosticLog(), new KeypadQaSink(), () => Document);
            Workspace.RefreshMacroState();
        }
        private async Task<bool> SaveAsync(CancellationToken token)
        {
            Saves++;
            if (FailNextSave)
            {
                FailNextSave = false;
                MacroLibrary.NormalizeOnSave(Document);
                throw new IOException("QA disk failure after normalization");
            }
            await Store.SaveAsync(Document, token);
            return true;
        }
    }

    private static async Task VerifyMacroExecutionRegressionAsync()
    {
        static void Check(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
        var fixture = new MacroExecutionQaFixture();
        await fixture.OpenAsync();
        try
        {
            var workspace = fixture.Workspace;
            Check(workspace.PrepareMacroExecutionAutoApply(default) is null && fixture.Saves == 0, "Opening saved an edit.");
            workspace.MacroTriggerModeIndex = 2;
            workspace.MacroExecutionModeIndex = 2;
            Check(await workspace.PrepareMacroExecutionAutoApply(default)!() is null, "Unbound mode did not save.");
            await fixture.ReloadAsync(); workspace = fixture.Workspace;
            Check(workspace.MacroTriggerModeIndex == 2 && workspace.MacroExecutionModeIndex == 2,
                "Execution settings did not survive reopening.");

            MacroInput Input(byte id) => new() { Kind = MacroInputKind.RazerKey, DeviceId = 0x009C,
                RazerKeyCode = id == 0x0B ? (byte)32 : (byte)33, InstanceId = "execution-qa" };
            var transport = new MappingReviewQaTransport([1, 2, 3, 4, 5, 0x0B, 0x0C]);
            var mapping = new RazerHidMappingViewModel(transport, true, productId: 0x009C,
                localMacros: () => fixture.Profile.Macros, softwareTriggerResolver: Input,
                softwareTriggerBinder: workspace.TryApplyMacroBindingAsync,
                softwareTriggerClearer: workspace.TryClearMacroTriggerAsync) { DeviceInstanceId = "execution-qa" };
            await mapping.ReadAsync();
            foreach (var id in new byte[] { 0x0B, 0x0C })
            {
                var row = mapping.Rows.Single(item => item.ButtonId == id);
                row.GroupIndex = (int)RazerHidMappingGroup.Macro; row.OptionIndex = 0;
                Check(row.TriggerMode == MacroTriggerMode.Toggle && row.ExecutionMode == MacroPlaybackMode.RepeatUntilStopped,
                    "Selecting a macro did not inherit its behavior.");
            }
            await mapping.ApplyAsync();
            Check(!mapping.HasError && fixture.Macro.AllTriggers.Count() == 2, "New binding failed: " + mapping.ErrorText);
            var other = fixture.Document.Profiles["Other"].Macros.Single();
            other.Trigger = new() { Input = Input(0x0B), Mode = MacroTriggerMode.Hold, HyperShiftLayer = true,
                PlaybackMode = MacroPlaybackMode.Once };
            fixture.Macro.AdditionalTriggers[0].Mode = MacroTriggerMode.Press;
            fixture.Macro.AdditionalTriggers[0].PlaybackMode = MacroPlaybackMode.Repeat;
            fixture.Macro.AdditionalTriggers[0].RepeatCount = 5;
            workspace.SyncExecutionModeFromSelection();
            await mapping.ReadAsync();
            Check(fixture.Macro.AdditionalTriggers[0].Mode == MacroTriggerMode.Press && other.Trigger.Mode == MacroTriggerMode.Hold,
                "Readback rewrote a legacy binding.");
            MacroSoftwareBinding Binding() => fixture.Macro.Trigger!.SoftwareBinding ?? fixture.Macro.SoftwareBinding!;
            var originalBinding = Binding().Clone();
            var count = fixture.Macro.Steps.Count;
            await workspace.AddMacroDelayAsync();
            workspace.MacroTriggerModeIndex = 0; workspace.MacroExecutionModeIndex = 1; workspace.MacroExecutionRepeatCount = 7;
            Check(await workspace.PrepareMacroExecutionAutoApply(default)!() is null, "Shared settings did not save.");
            Check(fixture.Document.Profiles.Values.All(profile => profile.Macros.Single().AllTriggers.All(trigger =>
                trigger.Mode == MacroTriggerMode.Press && profile.Macros.Single().EffectiveRepeatCount(trigger) == 7)),
                "Not all bindings were updated.");
            Check(other.Trigger.HyperShiftLayer && Binding().ButtonId == originalBinding.ButtonId &&
                Binding().OriginalData.SequenceEqual(originalBinding.OriginalData), "Binding identity or restore data changed.");
            Check(workspace.HasMacroDraftChanges && fixture.Macro.Steps.Count == count && workspace.EditableMacro!.Definition.RepeatCount == 7,
                "Changing playback saved the action draft or left draft playback stale.");
            await mapping.ApplyAsync();
            Check(!mapping.HasError && fixture.Macro.AllTriggers.All(trigger => fixture.Macro.EffectiveRepeatCount(trigger) == 7),
                "A stale mapping page overwrote execution settings.");
            Check(await workspace.SaveMacroDraftsAsync() && fixture.Macro.RepeatCount == 7, "Saving actions overwrote playback.");

            fixture.FailNextSave = true;
            workspace.MacroTriggerModeIndex = 2; workspace.MacroExecutionModeIndex = 2;
            var retry = workspace.PrepareMacroExecutionAutoApply(default)!;
            Check(await retry() is not null, "Failed save reported success.");
            Check(fixture.Document.Profiles.Values.SelectMany(profile => profile.Macros).Concat(fixture.Document.MacroLibrary)
                .All(macro => macro.DefaultTriggerMode == MacroTriggerMode.Press && macro.RepeatCount == 7 &&
                    macro.AllTriggers.All(trigger => trigger.Mode == MacroTriggerMode.Press)), "Failed save did not roll back every shared copy.");
            Check(await retry() is null && fixture.Macro.PlaybackMode == MacroPlaybackMode.RepeatUntilStopped, "Retry failed.");
            workspace.MacroExecutionModeIndex = 0;
            var queued = workspace.PrepareMacroExecutionAutoApply(default)!;
            var saves = fixture.Saves;
            workspace.SelectedMacro = null;
            Check(await queued() is not null && fixture.Saves == saves, "Queued edit crossed selection.");
            workspace.SelectedMacro = workspace.Items[0];
            fixture.Macro.Steps = [new() { Kind = MacroStepKind.Input, IsDown = true, AutoRelease = false,
                Input = new() { Kind = MacroInputKind.Keyboard, VirtualKey = 0x27 } }];
            workspace.MacroTriggerModeIndex = 3;
            Check(await workspace.PrepareMacroExecutionAutoApply(default)!() == AppStrings.Text("MacroHoldRequiresSinglePlayback"),
                "Unsafe held-input repeat was accepted.");
            workspace.MacroTriggerModeIndex = 1; workspace.MacroExecutionModeIndex = 0;
            Check(await workspace.PrepareMacroExecutionAutoApply(default)!() is null && fixture.Macro.DefaultTriggerMode == MacroTriggerMode.Hold,
                "Safe hold playback was rejected.");
        }
        finally { fixture.Workspace.Dispose(); }
    }
}
#endif
