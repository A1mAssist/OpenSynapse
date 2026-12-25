#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _mappingReviewQaWindow;

    private bool TryLaunchMappingReviewQa()
    {
        if (TryLaunchMouseHostMappingQa()) return true;
        if (!ushort.TryParse(Environment.GetEnvironmentVariable("OPENSSYNAPSE_MAPPING_REVIEW_QA_PID"),
            System.Globalization.NumberStyles.HexNumber, null, out var productId)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Mapping QA requires an isolated instance.");
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MACRO_BINDING_QA_RESULT") is { Length: > 0 } resultPath)
        {
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
            {
                try
                {
                    await VerifySoftwareMacroBindingRegressionAsync();
                    await VerifyMacroEditingRegressionAsync();
                    await VerifyKeypadMacroTransactionsAsync(0x022B);
                    await File.WriteAllTextAsync(resultPath, "PASS macro drafts, persistence, nested/group editing, save rollback, fixed deletion target, reimport, software binding and keypad transactions");
                }
                catch (Exception exception)
                {
                    await File.WriteAllTextAsync(resultPath, "FAIL " + exception);
                }
                finally { Exit(); }
            });
            return true;
        }
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MAPPING_RESTORE_QA") == "1")
            return LaunchMappingRestoreDefaultsQa(productId);

        var naga = RazerNagaSideButtons.TryGetMappingButtonIds(productId, out var nagaIds);
        var softwareNaga = RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(productId);
        var ids = naga ? nagaIds : RazerKeyboardExtraKeyCatalog.ExtraButtonIds(productId);
        var transport = new MappingReviewQaTransport(softwareNaga ? nagaIds : naga || productId is 0x02A7 or 0x02BA ? [] : new byte[] { 4, 5 });
        IRazerMappingActionCatalog catalog = naga ? new RazerNagaMappingActionCatalog(productId)
            : new RazerKeyboardMappingActionCatalog(productId);
        var legacyTrigger = naga ? RazerNagaSideButtonResolver.ResolveFirmware(productId, 0x40) : null;
        if (legacyTrigger is not null) legacyTrigger.InstanceId = "mapping-review-qa";
        var legacyMacro = new MacroDefinition { Id = "legacy-naga", Name = "Legacy side macro",
            Steps = [new MacroStep { Kind = MacroStepKind.Delay, DelayMilliseconds = 1 }] };
        if (legacyTrigger is not null)
            legacyMacro.Trigger = new MacroTrigger { Input = legacyTrigger, Mode = MacroTriggerMode.Press };
        bool failSave = false, failActivation = false, missingFilter = false, emptyLibrary = false;
        var systemMacros = new List<MacroDefinition>();
        var mapping = new RazerHidMappingViewModel(transport, canWrite: true,
            localMacros: () => emptyLibrary ? [] : naga ? [legacyMacro] : [new MacroDefinition { Id = "qa-key-color", Name = "Key color preview" }],
            productId: productId, deviceKind: naga ? RazerMappingDeviceKind.Mouse : RazerMappingDeviceKind.Keyboard,
            softwareTriggerResolver: naga ? id => RazerMouseMacroTriggerResolver.Resolve(productId, id, isNaga: true) : null,
            systemMacros: () => systemMacros.ToArray(), softwareProfiles: () => ["QA normal", "QA macros"],
            softwareMappingPreflightAsync: _ => missingFilter
                ? Task.FromException(new IOException(AppStrings.Text("RazerMappingSoftwareFilterUnavailable"))) : Task.CompletedTask,
            mappingCompletedAsync: _ => failActivation
                ? Task.FromException(new IOException("Simulated unavailable private-key channel.")) : Task.CompletedTask,
            softwareTriggerBinder: (id, input, mode, playback, repeat, layer, binding, _) =>
            {
                if (!softwareNaga) throw new InvalidOperationException("Unsafe Naga macro reached the binder.");
                var macro = id == legacyMacro.Id ? legacyMacro : systemMacros.FirstOrDefault(item => item.Id == id);
                if (macro is null)
                {
                    macro = ProfileSwitchActionCatalog.TryParse(id, out var profileSwitch)
                        ? profileSwitch.Kind == ProfileSwitchKind.Specific
                            ? ProfileSwitchActionCatalog.CreateMacro(profileSwitch.TargetName!)
                            : ProfileSwitchActionCatalog.CreateNavigationMacro(profileSwitch.Kind)
                        : SoftwareShortcutCatalog.ActionOf(id)?.CreateMacro() ?? NativeMouseButtonCatalog.ActionOf(id)!.CreateMacro();
                    systemMacros.Add(macro);
                }
                var trigger = macro.FindTrigger(input, layer);
                if (trigger is null)
                {
                    trigger = new MacroTrigger { Input = input.Clone(), HyperShiftLayer = layer };
                    if (macro.Trigger is null) macro.Trigger = trigger;
                    else macro.AdditionalTriggers.Add(trigger);
                }
                trigger.Mode = mode;
                trigger.PlaybackMode = playback;
                trigger.RepeatCount = repeat;
                trigger.SoftwareBinding = binding?.Clone();
                return Task.FromResult<string?>(null);
            },
            softwareTriggerClearer: (id, input, layer, _) =>
            {
                if (!softwareNaga) throw new InvalidOperationException("Unsafe Naga clear reached the binder.");
                var macro = id == legacyMacro.Id ? legacyMacro : systemMacros.FirstOrDefault(item => item.Id == id);
                if (macro?.Trigger is { } primary && primary.HyperShiftLayer == layer && primary.Input.Matches(input))
                    macro.Trigger = null;
                macro?.AdditionalTriggers.RemoveAll(trigger => trigger.HyperShiftLayer == layer && trigger.Input.Matches(input));
                return Task.FromResult<string?>(null);
            },
            actionCatalog: catalog, mappingProfileSaver: (_, _) => failSave
                ? Task.FromException(new IOException("Simulated profile save failure.")) : Task.CompletedTask)
        { DeviceInstanceId = "mapping-review-qa" };
        var status = new TextBlock { Text = "READY", FontSize = 16 };
        AutomationProperties.SetAutomationId(status, "QaMappingResult");
        if (naga || productId == 0x02A7) mapping.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(RazerHidMappingViewModel.SelectedRow))
                status.Text = "SELECTED " + mapping.SelectedRow?.ButtonId;
        };
        var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 12,
            Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(toolbar);
        root.Children.Add(status);
        var mappingView = new RazerMappingView { DataContext = mapping };
        root.Children.Add(mappingView);
        var scroll = new ScrollViewer { Content = root };

        void Add(string id, string label, Func<Task> action)
        {
            var button = new Button { Content = label };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                try { await action(); }
                catch (Exception exception) { status.Text = "FAIL " + exception.Message; }
            };
            toolbar.Children.Add(button);
        }
        async Task ReadLayer(int layer)
        {
            mapping.LayerIndex = layer;
            await mapping.ReadAsync();
            for (var attempt = 0; mapping.IsBusy && attempt < 100; attempt++) await Task.Delay(50);
            if (!mapping.IsLoaded || mapping.IsBusy || mapping.ErrorText.Length > 0)
                throw new InvalidOperationException("Mapping did not load: " + mapping.ErrorText);
        }
        if (naga) Add("QaMappingDiagramDraft", "Verify diagram drafts", async () =>
        {
            await mapping.EnsureLoadedAsync();
            var row = mapping.Rows.Single(item => item.ButtonId == 0x4B);
            row.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
            row.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, 7])!.OptionIndex;
            mapping.SelectedRow = row;
            var group = row.GroupIndex;
            var option = row.OptionIndex;
            var writes = transport.Writes;
            var reads = transport.Reads;
            var selector = (ListView)mappingView.FindName("NagaViewSelector");
            if (selector.Items.Cast<NagaViewPreview>().Any(preview => preview.Image is null))
                throw new InvalidOperationException("A factory view thumbnail did not load.");
            for (var index = 0; index < selector.Items.Count; index++) selector.SelectedIndex = index;
            selector.SelectedIndex = 1;
            if (!ReferenceEquals(row, mapping.SelectedRow) || row.GroupIndex != group || row.OptionIndex != option ||
                writes != transport.Writes || reads != transport.Reads || mapping.LayerIndex != 0)
                throw new InvalidOperationException("View selection lost the draft or accessed the device.");
            status.Text = "PASS Naga views retain drafts and layer; no device reads or writes";
        });
        async Task VerifyNagaSoftwareBindings()
        {
            void Require(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException("00B4 software mapping: " + message);
            }
            try
            {
                foreach (var actionCatalog in new IRazerMappingActionCatalog[] { catalog, RazerViperMappingActionCatalog.Instance })
                {
                    Require(actionCatalog.OptionNames(RazerHidMappingGroup.Macro, []).Single() ==
                        AppStrings.Text("RazerMappingActionCreateMacroFirst"), "Empty-library guidance was not localized.");
                    const string userName = "Create a macro in the macro editor first";
                    Require(actionCatalog.OptionNames(RazerHidMappingGroup.Macro, [new(1, userName)]).Single() == userName,
                        "A user macro name was translated.");
                }
                legacyMacro.Trigger = null;
                systemMacros.Clear();
                emptyLibrary = missingFilter = failSave = failActivation = false;
                foreach (var button in new byte[] { 0x4A, 0x4B })
                foreach (var kind in new[] { RazerHidMappingGroup.Macro, RazerHidMappingGroup.SoftwareProfile, RazerHidMappingGroup.WindowsShortcut })
                {
                    await ReadLayer(0);
                    foreach (var candidate in mapping.Rows) candidate.GroupIndex = (int)RazerHidMappingGroup.Keep;
                    var row = mapping.Rows.Single(row => row.ButtonId == button);
                    Require(row.CanUseSoftwareMacro && !row.CanUseOnboardMacro, "Incorrect software/onboard capability.");
                    if (kind == RazerHidMappingGroup.SoftwareProfile) row.UseSoftwareProfile("QA macros");
                    else if (kind == RazerHidMappingGroup.WindowsShortcut) row.UseSoftwareShortcut("copy");
                    else { row.GroupIndex = (int)kind; row.OptionIndex = 0; }
                    var before = await transport.GetAssignmentAsync(button, 0);
                    var writes = transport.Writes;
                    missingFilter = true;
                    await mapping.ApplyAsync();
                    Require(mapping.HasError && transport.Writes == writes && row.Group == kind &&
                        mapping.SoftwareMappingAvailabilityText.Contains(AppStrings.Text("RazerMappingSoftwareFilterUnavailable")),
                        "Missing filter wrote hardware or lost the editable choice.");
                    missingFilter = false;
                    foreach (var activation in new[] { true, false })
                    {
                        failActivation = activation;
                        failSave = !activation;
                        await mapping.ApplyAsync();
                        var restored = await transport.GetAssignmentAsync(button, 0);
                        Require(mapping.HasError && restored.FunctionId == before.FunctionId && restored.Data.SequenceEqual(before.Data) &&
                            !legacyMacro.AllTriggers.Any() && systemMacros.All(macro => !macro.AllTriggers.Any()),
                            "Initialization/save failure did not restore the old hardware and bindings.");
                    }
                    failSave = failActivation = false;
                    await mapping.ApplyAsync();
                    Require(!mapping.HasError, mapping.ErrorText);
                    var assignment = await transport.GetAssignmentAsync(button, 0);
                    Require(assignment.FunctionId == RazerHidMappingFunctions.KeyCode &&
                        assignment.Data.SequenceEqual(new byte[] { 0, (byte)(button == 0x4A ? 0x2D : 0x2E) }),
                        "Side 11/12 lost its fixed minus/equals input.");
                    await ReadLayer(0);
                    row = mapping.Rows.Single(row => row.ButtonId == button);
                    Require(row.Group == kind && row.SoftwareMacroId is not null, "Saved binding did not read back.");
                    foreach (var candidate in mapping.Rows) candidate.GroupIndex = (int)RazerHidMappingGroup.Keep;
                    row.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
                    row.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, 4])!.OptionIndex;
                    await mapping.ApplyAsync();
                    Require(!mapping.HasError && !legacyMacro.AllTriggers.Any() &&
                        systemMacros.All(macro => !macro.AllTriggers.Any()), "Unbinding left a software trigger.");
                }
                var captured = RazerNagaSideButtonResolver.ResolveFirmware(productId, 0x4B)!;
                captured.InstanceId = "mapping-review-qa";
                var error = await mapping.BindSoftwareMacroAsync(legacyMacro.Id, captured, MacroTriggerMode.Press,
                    MacroPlaybackMode.Once, 1, false, null, CancellationToken.None);
                Require(error is null && legacyMacro.FindTrigger(captured, false) is not null, error ?? "Captured binding was not saved.");
                foreach (var activation in new[] { true, false })
                {
                    failActivation = activation; failSave = !activation;
                    error = await mapping.BindSoftwareMacroAsync(legacyMacro.Id, captured, MacroTriggerMode.Toggle,
                        MacroPlaybackMode.RepeatUntilStopped, 1, false, null, CancellationToken.None);
                    Require(error is not null && legacyMacro.FindTrigger(captured, false)?.Mode == MacroTriggerMode.Press,
                        "Failed captured binding replaced the previous trigger.");
                }
                failSave = failActivation = false;
                await ReadLayer(0);
                foreach (var candidate in mapping.Rows) candidate.GroupIndex = (int)RazerHidMappingGroup.Keep;
                var capturedRow = mapping.Rows.Single(row => row.ButtonId == 0x4B);
                capturedRow.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
                capturedRow.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, 4])!.OptionIndex;
                await mapping.ApplyAsync();
                Require(!mapping.HasError && !legacyMacro.AllTriggers.Any(), "Captured binding did not clear.");
                var previousSteps = legacyMacro.Steps.ToArray();
                legacyMacro.Steps.Clear();
                try
                {
                    await ReadLayer(0);
                    capturedRow = mapping.Rows.Single(row => row.ButtonId == 0x4B);
                    capturedRow.GroupIndex = (int)RazerHidMappingGroup.Macro;
                    capturedRow.OptionIndex = 0;
                    Require(capturedRow.MacroErrorText == AppStrings.Text("MacroEmpty") && !capturedRow.CanApply,
                        "Empty software macro did not explain that it has no actions.");
                }
                finally { legacyMacro.Steps.AddRange(previousSteps); }
            }
            finally { emptyLibrary = missingFilter = failSave = failActivation = false; }
            status.Text = "PASS 00B4 software macro/profile/shortcut; side 11/12; missing-filter guard; initialization/save rollback; retry; unbind";
        }
        if (softwareNaga)
        {
            Add("QaMappingNagaSoftware", "Verify Naga software", VerifyNagaSoftwareBindings);
            Add("QaMappingEmptyLibrary", "Empty macro library", async () =>
            {
                emptyLibrary = true; missingFilter = false; legacyMacro.Trigger = null; systemMacros.Clear();
                await ReadLayer(0);
                var row = mapping.Rows.Single(row => row.ButtonId == 0x4A);
                row.GroupIndex = (int)RazerHidMappingGroup.Macro;
                mapping.SelectedRow = row;
                status.Text = "READY empty library: create/record guidance, software only";
            });
            Add("QaMappingMissingFilter", "Missing filter", async () =>
            {
                emptyLibrary = false; missingFilter = true;
                await ReadLayer(0);
                var row = mapping.Rows.Single(row => row.ButtonId == 0x4A);
                row.GroupIndex = (int)RazerHidMappingGroup.Macro;
                row.OptionIndex = 0; mapping.SelectedRow = row;
                scroll.ChangeView(null, 0, null, disableAnimation: true);
                status.Text = "READY missing filter: explicit reason with editable macro choice";
            });
        }
        if (!naga) Add("QaMappingMacroColors", "Verify macro key colors", async () =>
        {
            await ReadLayer(0);
            for (var attempt = 0; mapping.KeyboardLayout is null && attempt < 100; attempt++)
                await Task.Delay(50);
            var layout = mapping.KeyboardLayout ?? throw new InvalidOperationException("Keyboard art did not load.");
            var canvas = (Canvas)mappingView.FindName("KeyboardCanvas");
            Microsoft.UI.Xaml.Shapes.Path Key(byte id) => canvas.Children
                .OfType<Microsoft.UI.Xaml.Shapes.Path>().First(path => path.Tag is string name &&
                    layout.ButtonIdsByKeyName.TryGetValue(name, out var buttonId) && buttonId == id);
            static byte Alpha(Microsoft.UI.Xaml.Shapes.Path key) =>
                ((SolidColorBrush)key.Fill).Color.A;
            static void Require(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException(message);
            }
            var first = mapping.Rows.Single(row => row.ButtonId == 4);
            var second = mapping.Rows.Single(row => row.ButtonId == 5);
            var macroKey = Key(first.ButtonId);
            var otherKey = Key(second.ButtonId);
            mapping.SelectedRow = null;
            Require(Alpha(macroKey) == 0 && Alpha(otherKey) == 0, "Unassigned keys are tinted.");
            first.GroupIndex = (int)RazerHidMappingGroup.Macro;
            Require(Alpha(macroKey) > 0 && Alpha(otherKey) == 0, "Macro edit did not tint its key.");
            var macroAlpha = Alpha(macroKey);
            mapping.SelectedRow = second;
            Require(Alpha(macroKey) == macroAlpha && otherKey.StrokeThickness > macroKey.StrokeThickness,
                "Selecting another key lost the macro marker or selection outline.");
            mapping.SelectedRow = first;
            Require(Alpha(macroKey) > macroAlpha && macroKey.StrokeThickness > otherKey.StrokeThickness,
                "Selected macro key is not distinct.");
            mapping.SelectedRow = null;
            first.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
            Require(Alpha(macroKey) == 0, "Removing the macro left its marker.");
            await transport.SetAssignmentAsync(first.ButtonId, 0, RazerHidMappingFunctions.MacroTypeI, [0, 1, 1]);
            await ReadLayer(0);
            Require(Alpha(Key(first.ButtonId)) > 0, "Reload lost an onboard-only macro marker.");
            await ReadLayer(1);
            Require(Alpha(Key(first.ButtonId)) == 0, "Macro marker leaked into the other layer.");
            await ReadLayer(0);
            Require(Alpha(Key(first.ButtonId)) > 0, "Returning to the normal layer lost its macro marker.");
            mapping.SelectedRow = mapping.Rows.Single(row => row.ButtonId == second.ButtonId);
            status.Text = "PASS macro edit, selection, removal, onboard readback and layer isolation";
        });
        if (productId == 0x02BA)
        {
            async Task VerifyBracketColors(bool highlight)
            {
                await ReadLayer(0);
                for (var attempt = 0; mapping.KeyboardLayout is null && attempt < 100; attempt++)
                    await Task.Delay(50);
                var layout = mapping.KeyboardLayout ?? throw new InvalidOperationException("Keyboard art did not load.");
                var canvas = (Canvas)mappingView.FindName("KeyboardCanvas");
                Microsoft.UI.Xaml.Shapes.Path Key(string name) => canvas.Children
                    .OfType<Microsoft.UI.Xaml.Shapes.Path>().Single(path => Equals(path.Tag, name));
                static byte Alpha(Microsoft.UI.Xaml.Shapes.Path path) => ((SolidColorBrush)path.Fill).Color.A;
                static void Require(bool condition, string message)
                {
                    if (!condition) throw new InvalidOperationException(message);
                }
                var first = mapping.Rows.Single(row => row.ButtonId == layout.ButtonIdsByKeyName["StartSquareBracket"]);
                var second = mapping.Rows.Single(row => row.ButtonId == layout.ButtonIdsByKeyName["EndSquareBracket"]);
                var left = Key("StartSquareBracket");
                var right = Key("EndSquareBracket");
                mapping.SelectedRow = null;
                Require(Alpha(left) == 0 && Alpha(right) == 0, "Unassigned brackets are tinted.");
                Require(!canvas.Children.OfType<Microsoft.UI.Xaml.Shapes.Path>().Any(path =>
                    path.Fill is SolidColorBrush { Color: { A: > 0, R: 255, G: 0, B: 255 } }),
                    "A factory magenta fill remains on the mapping diagram.");
                Require(left.IsHitTestVisible && right.IsHitTestVisible &&
                    layout.Visual.Paths.Any(path => path.Role == OpenSynapse.Core.Lighting.StudioSvgRole.Lettering),
                    "Bracket interaction or keyboard lettering is missing.");
                if (highlight)
                {
                    first.GroupIndex = (int)RazerHidMappingGroup.Macro;
                    first.OptionIndex = 0;
                    Require(Alpha(left) > 0 && Alpha(right) == 0, "Bracket macro marker is missing.");
                    var macroAlpha = Alpha(left);
                    mapping.SelectedRow = second;
                    Require(Alpha(left) == macroAlpha && Alpha(right) > macroAlpha &&
                        right.StrokeThickness > left.StrokeThickness, "Bracket selection lost the macro marker.");
                    mapping.SelectedRow = null;
                    first.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
                    Require(Alpha(left) == 0 && Alpha(right) == 0, "Removing a bracket macro left its marker.");
                    first.GroupIndex = (int)RazerHidMappingGroup.Macro;
                    first.OptionIndex = 0;
                    mapping.SelectedRow = second;
                }
                Require(transport.Writes == 0, "Rendering checks wrote a mapping.");
                scroll.ChangeView(null, 0, null, disableAnimation: true);
                status.Text = highlight
                    ? "PASS bracket macro, selection, removal; lettering retained; no factory magenta"
                    : "PASS brackets neutral; both keys interactive; lettering retained; no factory magenta";
            }
            Add("QaMappingBracketNeutral", "Show neutral brackets", () => VerifyBracketColors(false));
            Add("QaMappingBracketColors", "Verify bracket colors", () => VerifyBracketColors(true));
        }
        Add("QaMappingVerify", "Verify mappings", async () =>
        {
            if (naga)
            {
                await VerifyLegacyNagaBindingsAsync();
                await VerifySupportedMouseBindingsAsync();
                if (softwareNaga) await VerifyNagaSoftwareBindings();
                legacyMacro.Trigger = null;
            }
            for (byte mode = 0; mode <= 1; mode++)
            {
                await ReadLayer(mode);
                if (productId == 0x02A7 && mapping.Rows.Count != 86)
                    throw new InvalidOperationException($"Expected 86 editable inputs, got {mapping.Rows.Count}.");
                foreach (var id in ids)
                {
                    var row = mapping.Rows.Single(row => row.ButtonId == id);
                    if (!row.CanApply) throw new InvalidOperationException($"Unreadable button {id}.");
                    if (naga && RazerNagaSideButtonResolver.ResolveFirmware(productId, id) is not null &&
                        (row.CanUseSoftwareMacro != softwareNaga ||
                         row.GroupNames.Contains(AppStrings.Text("RazerMappingGroupWindowsShortcut")) != softwareNaga))
                        throw new InvalidOperationException($"Unavailable software action offered on side key {id}.");
                    if (!naga && RazerKeyboardExtraKeyCatalog.DescribeResourceKey(productId, id) is { } name &&
                        row.ButtonName != AppStrings.Text(name))
                        throw new InvalidOperationException($"Wrong media name for {id}: {row.ButtonName}");
                    row.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
                    row.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, (byte)(4 + mode + id % 12)])!.OptionIndex;
                }
                await mapping.ApplyAsync();
                if (mapping.ErrorText.Length > 0) throw new InvalidOperationException(mapping.ErrorText);
                foreach (var id in ids)
                    if (!(await transport.GetAssignmentAsync(id, mode)).Data.SequenceEqual(new byte[] { 0, (byte)(4 + mode + id % 12) }))
                        throw new InvalidOperationException($"Wrong saved key/layer {id}/{mode}.");
            }
            await ReadLayer(0);
            var target = mapping.Rows.Single(row => row.ButtonId == ids[0]);
            var before = await transport.GetAssignmentAsync(target.ButtonId, 0);
            target.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, 0x1D])!.OptionIndex;
            failSave = true;
            await mapping.ApplyAsync();
            failSave = false;
            var after = await transport.GetAssignmentAsync(target.ButtonId, 0);
            if (!after.Data.SequenceEqual(before.Data)) throw new InvalidOperationException("Rollback changed the assignment.");
            await ReadLayer(0);
            if (productId == 0x02A7)
            {
                var writes = transport.Writes;
                var snapshot = await mapping.ReadProfileSnapshotAsync([0, 1], CancellationToken.None);
                foreach (byte mode in new byte[] { 0, 1 })
                    if (snapshot.Count(item => (item.Mode ?? 0) == mode) != 86 ||
                        !snapshot.Any(item => item.ButtonId == 0xD0 && (item.Mode ?? 0) == mode &&
                            item.Extra?[RazerHuntsmanV3ProKeys.ProfileKeyIdMarker] == RazerHuntsmanV3ProKeys.ProfileFirmwareKeyIds))
                        throw new InvalidOperationException("TKL snapshot lost a key, layer or firmware id marker.");
                transport.Unreadable = 0xD0;
                var rejected = false;
                try { await mapping.ReadProfileSnapshotAsync([0, 1], CancellationToken.None); }
                catch (NotSupportedException) { rejected = true; }
                finally { transport.Unreadable = null; }
                if (!rejected || transport.Writes != writes)
                    throw new InvalidOperationException("An unreadable TKL key did not block the snapshot without writes.");
            }
            status.Text = $"PASS {ids.Count} inputs; both layers and rollback" +
                (naga ? "; legacy bindings, shared claims, final clear and supported host remaps" :
                    productId == 0x02A7 ? "; 86-key snapshots preserve both layers and block unreadable input" : string.Empty);
        });
        Add("QaMappingDetails", "Show controls", () =>
        {
            scroll.ChangeView(null, naga ? 1000 : 320, null, disableAnimation: true);
            return Task.CompletedTask;
        });
        Add("QaMappingRestoreDefaults", "Verify restore defaults", async () =>
        {
            legacyMacro.Trigger = null;
            transport.Unreadable = null;
            await VerifyMappingRestoreDefaultsAsync(mapping, transport, productId, !naga,
                ReadLayer, value => failSave = value);
            status.Text = "PASS native defaults; current layer; save rollback; unreadable input blocks writes";
        });
        Add("QaMappingUnreadable", "Unreadable input", async () =>
        {
            transport.Unreadable = ids[0];
            await mapping.ReadAsync();
            var row = mapping.Rows.Single(row => row.ButtonId == ids[0]);
            status.Text = !row.CanApply && mapping.ReadErrorText.Length > 0
                ? "PASS unreadable input blocks editing" : "FAIL unreadable input is editable";
        });
        _mappingReviewQaWindow = new Window { Title = "Mapping review QA", Content = scroll };
        _mappingReviewQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(naga ? 1680 : 1320, naga ? 1200 : 1020));
        _mappingReviewQaWindow.Activate();
        return true;
    }

    private static async Task VerifyLegacyNagaBindingsAsync()
    {
        foreach (var productId in new ushort[] { 0x008F, 0x0090 })
        foreach (var legacy in new[]
        {
            new MacroDefinition { Id = "legacy-naga", Name = "Legacy side macro" },
            new NativeMouseButtonAction(4).CreateMacro(),
            SoftwareShortcutCatalog.Actions[0].CreateMacro(),
        })
        {
            MacroInput Input(byte id)
            {
                var input = RazerMouseMacroTriggerResolver.Resolve(productId, id, isNaga: true)!;
                input.InstanceId = "mapping-review-qa";
                return input;
            }
            var input = Input(0x40);
            legacy.Trigger = new MacroTrigger { Input = input, Mode = MacroTriggerMode.Press };
            var otherLayer = new MacroTrigger { Input = input.Clone(), HyperShiftLayer = true };
            legacy.AdditionalTriggers = [otherLayer];
            var system = legacy.Id != "legacy-naga";
            var clears = 0;
            var transport = new MappingReviewQaTransport([1, 0x40, 0x50]);
            await transport.SetAssignmentAsync(0x40, 0, RazerHidMappingFunctions.Off, []);
            await transport.SetAssignmentAsync(0x50, 0, RazerHidMappingFunctions.Off, []);
            transport.WrittenButtons.Clear();
            IRazerMappingActionCatalog catalog = new RazerNagaMappingActionCatalog(productId);
            var mapping = new RazerHidMappingViewModel(transport, canWrite: true,
                localMacros: () => system ? [] : [legacy], systemMacros: () => system ? [legacy] : [],
                productId: productId, actionCatalog: catalog, softwareTriggerResolver: Input,
                softwareTriggerBinder: (_, _, _, _, _, _, _, _) =>
                    throw new InvalidOperationException("Unavailable Naga binding reached the binder."),
                softwareTriggerClearer: (id, source, layer, _) =>
                {
                    Require(id == legacy.Id && source.Matches(input) && !layer,
                        "Cleared the wrong macro, input or layer.");
                    clears++;
                    legacy.Trigger = null;
                    return Task.FromResult<string?>(null);
                });
            void Require(bool condition, string message)
            {
                if (!condition) throw new InvalidOperationException($"{productId:X4}/{legacy.Id}: {message}");
            }
            void Keyboard(byte id)
            {
                var row = mapping.Rows.Single(row => row.ButtonId == id);
                row.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
                row.OptionIndex = catalog.Decode(RazerHidMappingFunctions.KeyCode, [0, 7])!.OptionIndex;
            }
            async Task Save()
            {
                await mapping.ApplyAsync();
                Require(!mapping.HasError, mapping.ErrorText);
            }

            await mapping.ReadAsync();
            Require(mapping.IsLoaded && !mapping.HasError, "Could not load the legacy binding.");
            foreach (var row in mapping.Rows.Where(row => row.ButtonId is 0x40 or 0x50))
                Require(row.Group == RazerHidMappingGroup.Keep && row.SoftwareMacroId == legacy.Id &&
                    !row.CanApply && !row.CanUseSoftwareMacro &&
                    row.CurrentActionText.Contains(AppStrings.Text("RazerMappingMacroSoftwareUnavailable")),
                    "Legacy binding was not retained as unavailable Keep.");

            Keyboard(1);
            await Save();
            Require(transport.WrittenButtons.SequenceEqual(new[] { ((byte)1, (byte)0) }) &&
                clears == 0 && legacy.Trigger is not null,
                "Saving an unrelated key wrote or cleared a legacy binding.");
            var writes = transport.Writes;
            var error = await mapping.BindSoftwareMacroAsync(legacy.Id, input,
                MacroTriggerMode.Press, MacroPlaybackMode.Once, 1, false, null, CancellationToken.None);
            Require(error is not null && transport.Writes == writes && clears == 0,
                "Unavailable Naga binding was accepted.");

            foreach (var row in mapping.Rows) row.GroupIndex = (int)RazerHidMappingGroup.Keep;
            Keyboard(0x50);
            transport.WrittenButtons.Clear();
            await Save();
            Require(transport.WrittenButtons.SequenceEqual(new[] { ((byte)0x50, (byte)0) }) &&
                clears == 0 && legacy.Trigger is not null &&
                mapping.Rows.Single(row => row.ButtonId == 0x40).SoftwareMacroId == legacy.Id,
                "Moving one plate cleared the binding retained by the other plate.");

            mapping.Rows.Single(row => row.ButtonId == 0x50).GroupIndex = (int)RazerHidMappingGroup.Keep;
            Keyboard(0x40);
            transport.WrittenButtons.Clear();
            await Save();
            Require(transport.WrittenButtons.SequenceEqual(new[] { ((byte)0x40, (byte)0) }) &&
                clears == 1 && legacy.Trigger is null && legacy.AdditionalTriggers.Single() == otherLayer,
                "The final reference did not clear exactly once in its own layer.");
        }
    }

    private static async Task VerifySupportedMouseBindingsAsync()
    {
        const ushort productId = 0x0090;
        MacroInput Input(byte id) => RazerMouseMacroTriggerResolver.Resolve(productId, id, isNaga: true)!;
        var owner = new MacroDefinition
        {
            Id = "target-owner", Name = "Target owner",
            Trigger = new MacroTrigger { Input = Input(4) },
            Steps = [new MacroStep { Kind = MacroStepKind.Text, Text = "qa" }],
        };
        var native = new NativeMouseButtonAction(4).CreateMacro();
        native.Trigger = new MacroTrigger { Input = Input(2) };
        var shortcut = SoftwareShortcutCatalog.Actions[0].CreateMacro();
        shortcut.Trigger = new MacroTrigger { Input = Input(5) };
        var transport = new MappingReviewQaTransport([1, 2, 4, 5]);
        foreach (var id in new byte[] { 2, 4, 5 })
            await transport.SetAssignmentAsync(id, 0, RazerHidMappingFunctions.ButtonCode, [id]);
        transport.WrittenButtons.Clear();
        var bindings = new List<(string MacroId, MacroInput Input, bool HyperShiftLayer)>();
        var mapping = new RazerHidMappingViewModel(transport, canWrite: true, productId: productId,
            actionCatalog: new RazerNagaMappingActionCatalog(productId), localMacros: () => [owner],
            systemMacros: () => [native, shortcut], softwareTriggerResolver: Input,
            softwareTriggerBinder: (id, input, _, _, _, layer, _, _) =>
            {
                bindings.Add((id, input, layer));
                return Task.FromResult<string?>(null);
            },
            softwareTriggerClearer: (_, _, _, _) =>
                throw new InvalidOperationException("Saving supported mouse bindings cleared their triggers."));
        await mapping.ReadAsync();
        var remap = mapping.Rows.Single(row => row.ButtonId == 2);
        var shortcutRow = mapping.Rows.Single(row => row.ButtonId == 5);
        if (mapping.HasError || remap.Group != RazerHidMappingGroup.MouseButton ||
            remap.OptionIndex != RazerHidMappingActions.MouseButtonOptionIndex(4) ||
            remap.SoftwareMacroId != native.Id || shortcutRow.Group != RazerHidMappingGroup.WindowsShortcut ||
            shortcutRow.SoftwareMacroId != shortcut.Id)
            throw new InvalidOperationException("Supported mouse or shortcut binding did not read back.");
        var firmware = mapping.Rows.Single(row => row.ButtonId == 1);
        firmware.GroupIndex = (int)RazerHidMappingGroup.MouseButton;
        firmware.OptionIndex = RazerHidMappingActions.MouseButtonOptionIndex(3);
        await mapping.ApplyAsync();
        var firmwareAssignment = await transport.GetAssignmentAsync(1, 0);
        var hostAssignment = await transport.GetAssignmentAsync(2, 0);
        if (mapping.HasError || bindings.Count != 2 ||
            !transport.WrittenButtons.SequenceEqual(new[] { ((byte)1, (byte)0), ((byte)2, (byte)0) }) ||
            !bindings.Any(binding => binding.MacroId == native.Id && binding.Input.Matches(Input(2)) && !binding.HyperShiftLayer) ||
            !bindings.Any(binding => binding.MacroId == shortcut.Id && binding.Input.Matches(Input(5)) && !binding.HyperShiftLayer) ||
            firmwareAssignment.FunctionId != RazerHidMappingFunctions.ButtonCode ||
            !firmwareAssignment.Data.SequenceEqual(new byte[] { 3 }) ||
            hostAssignment.FunctionId != RazerHidMappingFunctions.ButtonCode ||
            !hostAssignment.Data.SequenceEqual(new byte[] { 2 }) ||
            native.Trigger is null || shortcut.Trigger is null || owner.Trigger is null)
            throw new InvalidOperationException("Supported firmware, host remap or shortcut save regressed: " + mapping.ErrorText);
    }

    private sealed class MappingReviewQaTransport(IReadOnlyList<byte> reportedIds, bool supportsHyperShift = true, bool analog = false) : IRazerMappingTransport
    {
        private readonly Dictionary<(byte, byte), RazerMappingAssignment> _assignments = [];
        public List<(byte ButtonId, byte Mode)> WrittenButtons { get; } = [];
        public int Writes => WrittenButtons.Count;
        public int Reads { get; private set; }
        public byte? Unreadable { get; set; }
        public Func<byte, CancellationToken, Task>? BeforeWrite { get; set; }
        public bool SupportsHyperShift => supportsHyperShift;
        public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(reportedIds);
        }
        public Task<RazerMappingAssignment> GetAssignmentAsync(byte buttonId, byte mode,
            CancellationToken cancellationToken = default) => buttonId == Unreadable
                ? throw new NotSupportedException("Simulated unavailable key.")
                : Task.FromResult(_assignments.GetValueOrDefault((buttonId, mode)) ?? (analog &&
                    RazerHuntsmanV3ProKeys.TryGetHidUsage(buttonId, out var hid)
                        ? new(RazerHidMappingFunctions.KeyCode, [0, hid]) { Actuation = new RazerAnalogActuation(106, 99) }
                        : new(RazerHidMappingFunctions.KeyCode, [0, 4])));
        public async Task SetAssignmentAsync(byte buttonId, byte mode, byte functionId, IReadOnlyList<byte> data,
            CancellationToken cancellationToken = default)
        {
            if (BeforeWrite is not null) await BeforeWrite(buttonId, cancellationToken);
            WrittenButtons.Add((buttonId, mode));
            _assignments[(buttonId, mode)] = new(functionId, data.ToArray());
        }
    }
}
#endif
