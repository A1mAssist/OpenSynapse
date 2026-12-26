#if DEBUG
using System.Reflection;
using System.Text.Json;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyMappingBindingsAsync(ushort productId)
    {
        if (productId == 0x02CD) return await VerifyJoroProfileCycleAsync();
        if (productId == 0x02C4) return await VerifyDedicatedMacroKeysAsync();
        if (productId == 0x02B0) return await VerifyKeyboardReplayAsync();
        if (productId != 0x0237)
        {
            await VerifySoftwareMacroBindingRegressionAsync();
            await VerifyMacroEditingRegressionAsync();
            await VerifyKeypadMacroTransactionsAsync(0x022B);
            return "PASS macro drafts, persistence, nested/group editing, save rollback, fixed deletion target, reimport, software binding and keypad transactions";
        }
        await VerifyHostKeyboardMappingAsync();
        return "PASS 0237 profile-scoped mappings, both layers, rollback, shortcuts and profile switch";
    }

    private static async Task<string> VerifyJoroProfileCycleAsync()
    {
        const ushort pid = 0x02CD;
        var hid = new Views.DevicesPage.KeyboardMappingPreviewTransport { Active = 2, Unreadable = 129 };
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!,
            "joro-qa", "joro-qa", RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>
            {
                RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite,
                RazerHidBackendCapability.OnboardProfileRead, RazerHidBackendCapability.OnboardProfileWrite,
            }, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var transport = new RazerHidMappingTransport(new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, hid), connection);
        IReadOnlyList<ButtonMappingProfile> saved = [];
        var failSave = false;
        var choices = new List<RazerOnboardProfileOption> { new(2, "Game") };
        var mapping = new RazerHidMappingViewModel(transport, true, productId: pid,
            deviceKind: RazerMappingDeviceKind.Keyboard, actionCatalog: new RazerKeyboardMappingActionCatalog(pid),
            onboardProfiles: () => choices, mappingProfileSaver: (rows, _) =>
            {
                if (failSave)
                {
                    hid.Active = 3;
                    throw new IOException("save failed");
                }
                saved = rows;
                return Task.CompletedTask;
            }) { LayerIndex = 1 };
        await mapping.ReadAsync();
        if (mapping.HasError || mapping.Rows.Count != 82 || !mapping.HyperShiftSoftwareUnavailableText.Contains(
                AppStrings.Text("JoroFnNeedsProfiles"))) throw new InvalidOperationException("Joro read: " + mapping.ErrorText);
        choices.Add(new(3, "Normal"));
        mapping.RefreshOnboardProfiles(choices);
        var a = mapping.Rows.Single(row => row.ButtonId == 31);
        if (a.GroupNames.Contains(AppStrings.Text("RazerMappingGroupProfileSpecific")) || a.CanUseSoftwareMacro ||
            mapping.HyperShiftSoftwareUnavailableText.Contains(AppStrings.Text("JoroFnNeedsProfiles")))
            throw new InvalidOperationException("Incorrect Fn profile actions.");
        mapping.SelectedRow = a;
        mapping.SelectProfileCycle();
        if (!mapping.CanApply || hid.Writes != 0) throw new InvalidOperationException("Fn+A must remain a draft.");
        await mapping.ApplyAsync();
        if (mapping.HasError || hid.Writes != 1 || saved.Count != 82 ||
            saved.Single(item => item.ButtonId == 31) is not { Mode: 1, FunctionId: 7, FunctionData: [4] } ||
            await transport.GetAssignmentAsync(31, 0) is not { FunctionId: 2, Data: [0, 4] })
            throw new InvalidOperationException($"Fn+A save: writes={hid.Writes}, saved={saved.Count} {mapping.ErrorText}");
        await mapping.ReadAsync();
        if (mapping.Rows.Single(row => row.ButtonId == 31).CreateAction() is not { FunctionId: 7, Data: [4] })
            throw new InvalidOperationException("Fn+A did not survive reload.");
        mapping.SelectedRow = null;
        mapping.SelectProfileCycle();
        failSave = true;
        await mapping.ApplyAsync();
        if (!mapping.HasError || hid.Writes != 3 || hid.Active != 2 ||
            await transport.GetAssignmentAsync(62, 1) is not { FunctionId: 2 })
            throw new InvalidOperationException("Failed right Alt save was not rolled back.");
        failSave = false;
        await mapping.ApplyAsync();
        if (mapping.HasError || hid.Writes != 4 || await transport.GetAssignmentAsync(62, 1) is not { FunctionId: 7, Data: [4] })
            throw new InvalidOperationException("Fn+right Alt retry: " + mapping.ErrorText);
        a = mapping.Rows.Single(row => row.ButtonId == 31);
        a.OptionIndex = 3;
        await mapping.ApplyAsync();
        if (mapping.HasError || hid.Writes != 5 || await transport.GetAssignmentAsync(31, 1) is not { FunctionId: 7, Data: [5] })
            throw new InvalidOperationException("Manual Fn cycle direction edit failed.");
        a.OptionIndex = 2;
        hid.Active = 3;
        await mapping.ApplyAsync();
        if (mapping.ErrorText != AppStrings.Text("JoroFnProfileChanged") || hid.Writes != 5 ||
            await transport.GetAssignmentAsync(31, 1) is not { FunctionId: 2 })
            throw new InvalidOperationException("Stale edit crossed onboard slots.");
        hid.Unreadable = 31;
        await mapping.ReadAsync();
        if (!mapping.HasError || mapping.Rows.Single(row => row.ButtonId == 31).IsAssignmentReadable)
            throw new InvalidOperationException("A real read error was hidden.");
        return "PASS Joro Fn+A, right Alt, native HID write/readback, rollback, slot guard and real key failure";
    }

    private static async Task VerifyHostKeyboardMappingAsync()
    {
        const ushort pid = 0x0237;
        var document = ProfileDocument.CreateDefault();
        var manual = document.Profiles[document.ActiveProfileName];
        manual.Macros.Add(new MacroDefinition { Id = "shared", Name = "Demo", Enabled = true,
            Steps = [new MacroStep { Kind = MacroStepKind.Text, Text = "demo" }] });
        var profile = document.Clone().Profiles[document.ActiveProfileName];
        document.Profiles.Add("Game", profile);
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!,
            "keyboard-qa", "keyboard-qa", RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>(),
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null) { UsesHostKeyboard = true };
        var service = new RazerHidDeviceService();
        var sink = new KeypadQaSink();
        service.KeypadSessionFactory = async (device, assignments, token) =>
        {
            var runtime = RazerKeypadMappingRuntime.CreateForKeyboard(device.InstanceId, pid, sink, (_, _, _) => { });
            await runtime.ReplaceAssignmentsAsync(assignments, token);
            return new RazerKeypadMappingSession(device.DevicePath!, runtime);
        };
        var ok = false;
        Task<bool> Save(CancellationToken _) => Task.FromResult(ok);
        var macros = new MacroWorkspace(() => manual, Save, new LocalDiagnosticLog(), sink, () => document);
        var transport = new RazerHostKeyboardTransport(service, connection, () => profile, Save);
        var mapping = new RazerHidMappingViewModel(transport, true, productId: pid,
            deviceKind: RazerMappingDeviceKind.Keyboard, actionCatalog: new RazerTartarusProMappingActionCatalog(pid),
            localMacros: () => profile.Macros, systemMacros: () => profile.SystemMacros,
            softwareTriggerResolver: id => RazerHostKeyboardCatalog.TryGetHook(pid, id, out _)
                ? RazerKeypadMappingRuntime.KeyboardTrigger(pid, connection.InstanceId, id) : null,
            softwareTriggerBinder: macros.TryApplyMacroBindingAsync, softwareTriggerClearer: macros.TryClearMacroTriggerAsync,
            softwareProfiles: () => document.Profiles.Keys.ToArray(), softwareMappingPreflightAsync: _ => Task.CompletedTask,
            keypadMacroTransactionFactory: token => macros.BeginKeypadMacroTransactionAsync(() => profile, token),
            mappingProfileSaver: transport.SaveAsync) { DeviceInstanceId = connection.InstanceId };
        RazerHidMappingRowViewModel Row(byte id) => mapping.Rows.Single(r => r.ButtonId == id);
        void Require(bool condition, string step)
        {
            if (!condition) throw new InvalidOperationException(step + ": " + mapping.ErrorText + " " + mapping.StatusText);
        }
        async Task Bind()
        {
            Row(4).GroupIndex = (int)RazerHidMappingGroup.Macro;
            Row(4).OptionIndex = 0;
            Require(mapping.CanApply, "Editable A");
            await mapping.ApplyAsync();
        }
        try
        {
            macros.RefreshMacroState();
            await mapping.ReadAsync();
            Require(mapping.Rows.Count == RazerHostKeyboardCatalog.GetButtonIds(pid).Count && !Row(227).CanApply, "Layout");
            await Bind();
            Require(mapping.HasError && !profile.Macros.Single().AllTriggers.Any() && profile.Devices.Count == 0, "Rollback");
            ok = true;
            await Bind();
            Require(!mapping.HasError && profile.Macros.Single().AllTriggers.Single().Input.KeyboardUsage == 4, "Macro");
            mapping.LayerIndex = 1;
            await mapping.ReadAsync();
            Row(4).UseSoftwareProfile(document.ActiveProfileName);
            Row(5).GroupIndex = (int)RazerHidMappingGroup.WindowsShortcut;
            Row(5).OptionIndex = 0;
            await mapping.ApplyAsync();
            Require(!mapping.HasError && profile.SystemMacros.Count == 2 &&
                profile.SystemMacros.All(m => m.AllTriggers.Single().HyperShiftLayer), "Shift actions");
            profile = document.Clone().Profiles["Game"];
            document.Profiles["Game"] = profile;
            await mapping.ReadAsync();
            Require(Row(4).SoftwareProfile == document.ActiveProfileName &&
                Row(5).Group == RazerHidMappingGroup.WindowsShortcut, "Reload");
            var stored = profile.Devices[ProfileResolver.GetDeviceKey(connection.ToDescriptor())].Keyboard;
            Require(stored.HostButtonMappings?.Count == 3 && stored.ButtonMappings is null &&
                !manual.Macros.Single().AllTriggers.Any() && manual.SystemMacros.Count == 0, "Manual isolation");
        }
        finally
        {
            await service.PauseHostMappingsAsync();
            macros.Dispose();
        }
    }

    private static async Task VerifyKeypadMacroTransactionsAsync(ushort productId)
    {
        var document = ProfileDocument.CreateDefault();
        var profile = document.Profiles[document.ActiveProfileName];
        MacroDefinition Macro(string id) => new()
        {
            Id = id, Name = id, Enabled = true,
            Steps = [new MacroStep { Kind = MacroStepKind.Text, Text = "qa" }],
        };
        var first = Macro("first");
        var second = Macro("second");
        profile.Macros.AddRange([first, second]);
        var failSave = false;
        var saves = 0;
        var persisted = string.Empty;
        Task<bool> Save(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            saves++;
            if (failSave) throw new IOException("Simulated profile save failure.");
            persisted = JsonSerializer.Serialize(profile);
            return Task.FromResult(true);
        }
        var macros = new MacroWorkspace(() => profile, Save, new LocalDiagnosticLog(), new KeypadQaSink());
        macros.RefreshMacroState();
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, productId)!,
            "keypad-macro-qa", "keypad-macro-qa", RazerHidEndpointState.Resolved,
            new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var keyId = RazerKeypadInputCatalog.IsLegacy(productId) ? (byte)(productId is 0x0201 or 0x0208 ? 6 : 1) : (byte)0x40;
        var runtime = new RazerKeypadMappingRuntime(connection.InstanceId, new KeypadQaSink(), productId: productId);
        var service = new RazerHidDeviceService();
        service.KeypadSessionFactory = (_, _, _) =>
            Task.FromResult(new RazerKeypadMappingSession(connection.DevicePath!, runtime));
        await using var devices = new RazerHidWorkspace(service, null, () => PowerSourceKind.FullPowerAdapter,
            () => document, () => profile, Save, new LocalDiagnosticLog(), () => false,
            () => profile.Macros, macros.TryApplyMacroBindingAsync, macros.TryClearMacroTriggerAsync,
            () => new MachineSettings(), _ => Task.FromResult(true), _ => Task.CompletedTask, () => { }, _ => { }, null);
        typeof(RazerHidWorkspace).GetField("_connectionSnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(devices, new[] { connection });
        macros.SoftwareBindingRestoreTransactionFactory = devices.BeginSoftwareBindingRestoreAsync;
        var deviceKey = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        var settings = new DeviceProfileSettings();
        profile.Devices[deviceKey] = settings;
        MacroInput Input(byte button) => new()
        {
            Kind = MacroInputKind.RazerKey, DeviceId = productId,
            InstanceId = connection.InstanceId, RazerKeyCode = button,
        };
        var mapping = new RazerHidMappingViewModel(new RazerHidMappingTransport(service, connection), true,
            productId: productId, deviceKind: RazerMappingDeviceKind.Keyboard,
            actionCatalog: new RazerTartarusProMappingActionCatalog(productId),
            localMacros: () => profile.Macros, systemMacros: () => profile.SystemMacros,
            softwareTriggerResolver: Input, softwareTriggerBinder: macros.TryApplyMacroBindingAsync,
            softwareTriggerClearer: macros.TryClearMacroTriggerAsync,
            keypadMacroTransactionFactory: macros.BeginKeypadMacroTransactionAsync,
            mappingProfileSaver: async (mappings, token) =>
            {
                var previous = settings.Keyboard.ButtonMappings;
                settings.Keyboard.ButtonMappings = mappings.Select(item => item.Clone()).ToList();
                try { await Save(token); }
                catch { settings.Keyboard.ButtonMappings = previous; throw; }
            }) { DeviceInstanceId = connection.InstanceId };
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
        void SelectMacro(int index)
        {
            var row = mapping.Rows.Single(item => item.ButtonId == keyId);
            row.GroupIndex = (int)RazerHidMappingGroup.Macro;
            row.MacroTargetIndex = (int)MacroExecutionTarget.Software;
            row.OptionIndex = index;
        }
        bool IsOff() => runtime.GetAssignment(keyId).FunctionId == RazerHidMappingFunctions.Off;
        bool PersistedOff() => JsonSerializer.Deserialize<ProfileDefinition>(persisted)!
            .Devices[deviceKey].Keyboard.ButtonMappings!.Single(item => item.ButtonId == keyId).FunctionId == RazerHidMappingFunctions.Off;

        try
        {
            await mapping.ReadAsync();
            var original = runtime.GetAssignment(keyId);
            SelectMacro(0);
            failSave = true;
            await mapping.ApplyAsync();
            Require(mapping.HasError && !first.AllTriggers.Any() &&
                runtime.GetAssignment(keyId).Data.SequenceEqual(original.Data), "New binding survived a failed save.");
            failSave = false;
            SelectMacro(0);
            var previousSaves = saves;
            await mapping.ApplyAsync();
            Require(!mapping.HasError && first.AllTriggers.Count() == 1 && IsOff() && PersistedOff() &&
                saves == previousSaves + 1, "Binding did not save macro and Off exactly once: " + mapping.ErrorText);

            await mapping.ReadAsync();
            SelectMacro(0);
            await mapping.ApplyAsync();
            var retainedBinding = first.Trigger!.SoftwareBinding ?? first.SoftwareBinding!;
            Require(retainedBinding.OriginalFunctionId == original.FunctionId &&
                retainedBinding.OriginalData.SequenceEqual(original.Data), "Editing the same macro overwrote its original assignment.");

            await mapping.ReadAsync();
            SelectMacro(1);
            failSave = true;
            await mapping.ApplyAsync();
            Require(first.AllTriggers.Count() == 1 && !second.AllTriggers.Any() && IsOff(), "Replacing a macro lost the original binding.");

            var clearError = await macros.TryClearMacroTriggerAsync(first.Id, Input(keyId), false);
            Require(clearError is not null && first.AllTriggers.Count() == 1 && IsOff() && PersistedOff(),
                "Failed clear did not restore the macro and disabled assignment.");
            macros.SelectedMacro = macros.Items.Single(row => row.Id == first.Id);
            await macros.DeleteSelectedMacroAsync();
            Require(profile.Macros.Contains(first) && macros.Items.Any(row => row.Id == first.Id) && IsOff(),
                "Failed deletion did not restore the macro and disabled assignment.");

            failSave = false;
            clearError = await macros.TryClearMacroTriggerAsync(first.Id, Input(keyId), false);
            Require(clearError is null && !first.AllTriggers.Any() && !IsOff() && !PersistedOff() &&
                runtime.GetAssignment(keyId).Data.SequenceEqual(original.Data), "Successful clear did not persist the original mapping.");

            await mapping.ReadAsync();
            failSave = true;
            var failedBind = await mapping.BindSoftwareMacroAsync(second.Id, Input(keyId), MacroTriggerMode.Press,
                MacroPlaybackMode.Once, 1, false, null, CancellationToken.None);
            Require(failedBind is not null && !second.AllTriggers.Any() && !IsOff(), "Failed macro-page binding was not rolled back.");
            failSave = false;
            previousSaves = saves;
            var bindError = await mapping.BindSoftwareMacroAsync(second.Id, Input(keyId), MacroTriggerMode.Press,
                MacroPlaybackMode.Once, 1, false, null, CancellationToken.None);
            Require(bindError is null && second.AllTriggers.Count() == 1 && IsOff() && PersistedOff() &&
                saves == previousSaves + 1, "Macro-page binding did not persist Off once: " + bindError);
            macros.SelectedMacro = macros.Items.Single(row => row.Id == second.Id);
            await macros.DeleteSelectedMacroAsync();
            Require(!profile.Macros.Contains(second) && !IsOff() && !PersistedOff(), "Successful deletion left a disabled mapping.");
        }
        finally { macros.Dispose(); }
    }
}
#endif
