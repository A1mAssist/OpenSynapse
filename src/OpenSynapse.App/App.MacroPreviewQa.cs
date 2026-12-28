#if DEBUG
using System.Reflection;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchMacroPreviewQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MACRO_PREVIEW_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Macro preview QA requires an isolated instance.");
        var main = new MainViewModel(DispatchProxy.Create<IDeviceDiscovery, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IRazerDeviceTelemetryReader, ProfileSwitchQaNoIo>(),
            DispatchProxy.Create<IPerformanceMonitor, ProfileSwitchQaNoIo>(),
            profileStore: new ProfileStore(), macroInputSink: new KeypadQaSink(),
            razerHidDeviceService: new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, new ProfileSwitchQaTransport()),
            liteMode: true);
        var document = ProfileDocument.CreateDefault();
        var macro = new MacroDefinition { Id = "preview", Name = "按键与组合键预览", Steps =
        [
            MacroStepFactory.CreateTap(Key(0x31), 30),
            MacroStepFactory.CreateTap(Key(0x32), 30, 120),
            MacroStepFactory.CreateTap(Key(0x33), 1, 10),
            .. MacroStepFactory.CreateCombo(MacroModifierKeys.Control, Key(0x43)),
            new() { Kind = MacroStepKind.Loop, LoopCount = 3, DelayMilliseconds = 200, Children =
            [
                MacroStepFactory.CreateTap(new() { Kind = MacroInputKind.MouseButton, MouseButton = 4 }, 50),
                new() { Kind = MacroStepKind.Loop, LoopCount = 2, Children =
                    [new() { Kind = MacroStepKind.Delay, DelayMilliseconds = 100 }] },
            ] },
            MacroStepFactory.CreateTap(new() { Kind = MacroInputKind.MouseWheel, WheelDelta = 120 }),
            new() { Kind = MacroStepKind.Text, Text = "完成 / Finished" },
            new() { Kind = MacroStepKind.RunCommand, Command = "notepad.exe" },
            new() { Kind = MacroStepKind.MacroReference, MacroId = "referenced" },
            MacroStepFactory.CreateClickAt(320, 240),
        ] };
        document.Profiles[document.ActiveProfileName].Macros.Add(macro);
        document.Profiles[document.ActiveProfileName].Macros.Add(new()
            { Id = "referenced", Name = "目标宏", Steps = [new() { Kind = MacroStepKind.Delay, DelayMilliseconds = 10 }] });
        typeof(MainViewModel).GetField("_profile", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, document);
        main.Macros.RefreshMacroState();
        var window = new MacroEditorWindow(main, 1);
        _settingAutoApplyQaWindow = window;
        var root = (FrameworkElement)window.Content;
        var status = ((Grid)root).Children.OfType<TextBlock>().Single();
        var check = new Button { Content = "QA 检查编辑" };
        AutomationProperties.SetAutomationId(check, "QaPreviewCheck");
        Grid.SetRow(check, 2);
        check.HorizontalAlignment = HorizontalAlignment.Right;
        ((Grid)root).Children.Add(check);
        check.Click += (_, _) =>
        {
            try
            {
                Require(main.Macros.SelectedStep?.Index == 0 && main.Macros.SelectedStep.HoldMilliseconds == 75,
                    "The selected hold tile did not edit its source step.");
                Require(main.Macros.PreviewSteps[1].Title == AppStrings.FormatText("MacroStepDelayText", 0.075),
                    "The visible time did not refresh.");
                status.Text = "PASS UI selection and hold edit";
                check.Visibility = Visibility.Collapsed;
            }
            catch (Exception error) { status.Text = "FAIL " + error; }
        };
        window.Closed += async (_, _) => await main.DisposeAsync();
        root.Loaded += (_, _) =>
        {
            var scale = root.XamlRoot.RasterizationScale;
            var area = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
            var width = Math.Min(area.Width, (int)(1180 * scale));
            var height = Math.Min(area.Height, (int)(1080 * scale));
            window.AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(
                area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2, width, height));
            _ = VerifyAsync();
        };
        window.Activate();
        return true;

        async Task VerifyAsync()
        {
            try
            {
                await VerifyMacroPreviewAsync(main.Macros, macro, root);
                status.Text = "READY preview checks passed";
            }
            catch (Exception error) { status.Text = "FAIL " + error; }
        }
    }

    private static async Task VerifyMacroPreviewAsync(MacroWorkspace workspace, MacroDefinition live, FrameworkElement root)
    {
        var before = JsonSerializer.Serialize(live);
        var source = JsonSerializer.Serialize(workspace.EditableMacro!.Definition);
        var plan = JsonSerializer.Serialize(MacroPlaybackPlan.Build(workspace.EditableMacro.Definition,
            workspace.Items.ToDictionary(item => item.Id, item => item.Definition)));
        workspace.RefreshMacroPreview();
        Require(JsonSerializer.Serialize(workspace.EditableMacro.Definition) == source, "Preview mutated the draft.");
        Require(JsonSerializer.Serialize(MacroPlaybackPlan.Build(workspace.EditableMacro.Definition,
            workspace.Items.ToDictionary(item => item.Id, item => item.Definition))) == plan, "Preview changed playback.");
        Require(workspace.PreviewSteps.Take(3).Select(item => item.Part).SequenceEqual(
            [MacroPreviewPart.Action, MacroPreviewPart.Hold, MacroPreviewPart.Release]), "Tap order.");
        Require(workspace.PreviewSteps.Skip(3).Take(4).Select(item => item.Part).SequenceEqual(
            [MacroPreviewPart.Delay, MacroPreviewPart.Action, MacroPreviewPart.Hold, MacroPreviewPart.Release]), "Pre-delay order.");
        var delay = workspace.PreviewSteps[3];
        workspace.SelectedPreviewStep = delay;
        var input = (NumberBox)root.FindName("MacroStepDelayInput");
        Require(input.Value == 0.12, "An existing 120 ms delay did not load as seconds.");
        input.Text = "9 ms";
        Require(delay.Row.Step.DelayMilliseconds == 9 && input.Text == "9 ms" && delay.Title == input.Text,
            "Short delays must display and parse as milliseconds.");
        input.Text = 0.01.ToString(System.Globalization.CultureInfo.CurrentCulture);
        Require(delay.Row.Step.DelayMilliseconds == 10 && delay.Title == AppStrings.FormatText("MacroStepDelayText", 0.01) &&
            input.Text == delay.Title,
            "Pre-delay did not round-trip through seconds.");
        var wait = workspace.PreviewSteps.First(item => item.Row.IsDelay);
        workspace.SelectedPreviewStep = wait;
        root.UpdateLayout();
        var waitInput = (NumberBox)root.FindName("MacroStepWaitInput");
        waitInput.Text = "0.001";
        Require(wait.Row.Step.DelayMilliseconds == 1 && waitInput.Text == "1 ms" && wait.Title == "1 ms" &&
            wait.Row.NameText.Contains("1 ms"),
            $"Wait lost millisecond precision: value={waitInput.Value}, text={waitInput.Text}, preview={wait.Title}.");
        workspace.MacroRecordingDelayModeIndex = (int)MacroDelayMode.Fixed;
        var fixedDelay = (NumberBox)root.FindName("MacroRecordFixedDelay");
        fixedDelay.Text = "3ms";
        Require(workspace.MacroRecordingFixedDelayMilliseconds == 3 && fixedDelay.Text == "3 ms",
            "Fixed delay was not converted to milliseconds.");
        fixedDelay.Value = 0.1;
        workspace.MacroRecordingDelayModeIndex = (int)MacroDelayMode.Recorded;
        var hold = workspace.PreviewSteps[1];
        workspace.SelectedPreviewStep = hold;
        Require(ReferenceEquals(workspace.SelectedStep, hold.Row), "Selection did not reach inspector.");
        ((NumberBox)root.FindName("MacroStepHoldInput")).Value = 0.08;
        Require(ReferenceEquals(workspace.PreviewSteps[1], hold) && hold.Row.Step.HoldMilliseconds == 80 &&
            hold.Title == AppStrings.FormatText("MacroStepDelayText", 0.08), "Time edit lost precision or reset selection.");
        hold.Row.AutoRelease = false;
        Require(workspace.PreviewSteps.Count(item => item.Row == hold.Row) == 1, "Held input still shows release.");
        hold.Row.DirectionIndex = 1;
        Require(workspace.PreviewSteps[0].Detail == AppStrings.Text("MacroStepUp"), "Explicit release direction.");
        hold.Row.DirectionIndex = 0;
        hold.Row.AutoRelease = true;
        workspace.SelectedPreviewStep = workspace.PreviewSteps.First(item => item.Row == hold.Row && item.Part == MacroPreviewPart.Hold);
        await workspace.MoveSelectedMacroStepAsync(1);
        Require(workspace.SelectedStep?.Index == 1 && workspace.SelectedPreviewStep?.Part == MacroPreviewPart.Hold,
            "Moving a tap lost its selection or split its parts.");
        await workspace.DeleteSelectedMacroStepAsync();
        Require(!workspace.PreviewSteps.Any(item => ReferenceEquals(item.Row.Step, hold.Row.Step)), "Delete left projected parts.");
        var combo = workspace.Steps.First(row => row.HasGroup);
        var group = combo.Step.GroupId;
        workspace.SelectedStep = combo;
        await workspace.MoveSelectedMacroStepAsync(-1);
        Require(workspace.Steps.Where(row => row.Step.GroupId == group).Count() == 4, "Combo move split the group.");
        await workspace.DeleteSelectedMacroStepAsync();
        Require(!workspace.PreviewSteps.Any(item => item.Row.Step.GroupId == group), "Combo delete left members.");
        var loop = workspace.Steps.First(row => row.IsLoop);
        var start = workspace.PreviewSteps.ToList().FindIndex(item => item.Row == loop);
        Require(workspace.PreviewSteps[start].Part == MacroPreviewPart.Action &&
            workspace.PreviewSteps[start + 1].Part == MacroPreviewPart.Delay, "Loop delay must repeat inside the boundary.");
        Require(workspace.PreviewSteps.Count(item => item.Part == MacroPreviewPart.LoopEnd) == 2, "Nested loop ends missing.");
        var wheel = workspace.Steps.Single(row => row.Step.Input?.Kind == MacroInputKind.MouseWheel);
        Require(workspace.PreviewSteps.Count(item => item.Row == wheel) == 1, "Wheel was expanded as a held key.");
        Require(workspace.PreviewSteps.Any(item => item.Row.IsRunCommand) &&
            workspace.PreviewSteps.Any(item => item.Row.IsMouseMove) &&
            workspace.PreviewSteps.Any(item => item.Row.IsMacroReference), "A complex action disappeared.");
        var longSteps = Enumerable.Range(0, MacroDefinition.MaxSteps)
            .Select(_ => MacroStepFactory.CreateTap(Key(0x41), 30, 120)).ToList();
        var longRows = longSteps.Select((step, index) =>
        {
            var row = new MacroStepRowViewModel(step, longSteps, null, 0);
            row.SetIndex(index);
            return row;
        });
        Require(MacroPreviewItemViewModel.Build(longRows).Count == MacroDefinition.MaxSteps * 4, "Long macro projection truncated.");
        Require(JsonSerializer.Serialize(live) == before, "Editing the preview modified the live recording.");
        workspace.DiscardMacroDrafts();
        Require(JsonSerializer.Serialize(workspace.EditableMacro!.Definition) == source, "Discard did not restore the source.");
    }

    private static MacroInput Key(int virtualKey) => new() { Kind = MacroInputKind.Keyboard, VirtualKey = virtualKey };
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
#endif
