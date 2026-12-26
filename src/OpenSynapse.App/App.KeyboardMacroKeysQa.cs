#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task<string> VerifyDedicatedMacroKeysAsync()
    {
        foreach (ushort pid in new ushort[] { 0x02C2, 0x02C4, 0x02CC, 0x02C9 })
        {
            var fake = new Views.DevicesPage.KeyboardMappingPreviewTransport { KeyList = [31, 160] };
            var service = new RazerKeyboardService(fake, "qa", TimeSpan.Zero, productId: pid);
            var ids = await service.GetMappingButtonIdsAsync();
            int count = pid is 0x02C2 or 0x02C4 ? 5 : 4;
            Require(ids.Count == count + 1 && ids[0] == 31 && fake.Writes == 0, $"{pid:X4}: partial key list");
            for (byte i = 0; i < count; i++)
            {
                var key = ids[i + 1];
                var input = RazerKeyboardMacroTriggerResolver.Resolve(key, pid);
                Require(key == 160 + i && input is { Kind: MacroInputKind.RazerKey } && input.DeviceId == pid &&
                    input.RazerKeyCode == 32 + i && new RazerKeyboardMappingActionCatalog(pid).DescribeButton(key) == $"M{i + 1}",
                    $"{pid:X4}: wrong private input or label for {key}");
            }
        }
        foreach (ushort pid in new ushort[] { 0x02D4, 0x02D2, 0x02C3, 0x02CA, 0x02CD })
            Require(RazerKeyboardExtraKeyCatalog.KeyTableMacroIds(pid).Count == 0 &&
                RazerKeyboardExtraKeyCatalog.DescribeResourceKey(pid, 160) is null, $"{pid:X4}: phantom M keys");

        var mixed = new Views.DevicesPage.KeyboardMappingPreviewTransport { ButtonList = [31] };
        var dual = new RazerKeyboardService(mixed, "qa", TimeSpan.Zero, productId: 0x02C4);
        Require(await dual.GetMappingButtonIdsAsync() is [31, 160, 161, 162, 163, 164] &&
            (await dual.GetMappingAssignmentAsync(31, 0)).Data is [0, 5] &&
            (await dual.GetMappingAssignmentAsync(160, 0)).Data is [0, 4] && mixed.Writes == 0,
            "M keys displaced the normal button protocol");
        var hid = new Views.DevicesPage.KeyboardMappingPreviewTransport { Unreadable = 160 };
        var blocked = new RazerKeyboardService(hid, "qa", TimeSpan.Zero, productId: 0x02C2);
        Require((await blocked.GetMappingButtonIdsAsync()).Count == 0 && hid.Writes == 0, "Unverified key table admitted");
        await VerifyWirelessMacroKeyAsync(hid);
        return "PASS dedicated M keys: wired/dongle IDs, mixed tables, native F13, private M5, instance, rollback, unbind";
    }

    private static async Task VerifyWirelessMacroKeyAsync(Views.DevicesPage.KeyboardMappingPreviewTransport hid)
    {
        hid.Unreadable = 162;
        var document = ProfileDocument.CreateDefault();
        var profile = document.Profiles[document.ActiveProfileName];
        var macro = new MacroDefinition { Id = "test", Name = "Test", Enabled = true,
            Steps = [new MacroStep { Kind = MacroStepKind.Text, Text = "demo" }] };
        profile.Macros.Add(macro);
        var canSaveMacro = true;
        var macros = new MacroWorkspace(() => profile, _ => Task.FromResult(canSaveMacro), new LocalDiagnosticLog(), new KeypadQaSink());
        try
        {
            macros.RefreshMacroState();
            var fail = false;
            var device = new WindowsHidDiscovery.HidInterfaceDescriptor("qa-input", "keyboard-A", 0x1532, 0x02C2,
                16, 0, 0, 1, 0, DeviceAccessState.Available, "Ergo");
            var connection = RazerKeyboardService.SelectConnections([device with { DevicePath = "qa", FeatureReportByteLength = 91 }]).Single();
            Require(connection.ProductId == 0x02C4 && connection.DisplayProductId == 0x02C2, "Ergo discovery");
            var detail = new RazerKeyboardViewModel(connection, hid, () => document, _ => Task.FromResult(!fail))
            {
                Onboard = { LocalMacroProvider = () => macros.Items.Select(row => row.Definition).ToArray() },
                SoftwareMacroBinder = macros.TryApplyMacroBindingAsync,
                SoftwareMacroClearer = macros.TryClearMacroTriggerAsync,
            };
            await using var devices = new RazerHidWorkspace(new RazerHidDeviceService(), null, () => PowerSourceKind.FullPowerAdapter,
                () => document, () => profile, _ => Task.FromResult(true), new LocalDiagnosticLog(), () => false,
                () => profile.Macros, macros.TryApplyMacroBindingAsync, macros.TryClearMacroTriggerAsync,
                () => new MachineSettings(), _ => Task.FromResult(true), _ => Task.CompletedTask, () => { }, _ => { }, null)
                { FindMacroKeyboard = binding => detail.OwnsMacroKey(binding) ? detail : null };
            macros.SoftwareBindingRestoreTransactionFactory = devices.BeginSoftwareBindingRestoreAsync;
            var mapping = detail.Mapping;
            await mapping.ReadAsync();
            RazerHidMappingRowViewModel Key(byte id) => mapping.Rows.Single(r => r.ButtonId == id);
            Require(mapping.IsLoaded && !mapping.CanApply && hid.Writes == 0 && !Key(162).IsAssignmentReadable &&
                Key(164).IsAssignmentReadable && (mapping.TableRows.Contains(Key(164)) ||
                    mapping.KeyboardLayout?.ButtonIdsByKeyName.Values.Contains((byte)164) == true), "Missing M5 or unreadable M3");
            hid.Unreadable = null;
            await mapping.ReadAsync();
            Key(160).GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
            Key(160).OptionIndex = RazerHidMappingActions.KeyOptionIndex(0x68);
            await mapping.ApplyAsync();
            Require(!mapping.HasError && hid.Writes == 1 && document.Devices[detail.ProfileDeviceKey].Keyboard.ButtonMappings is
                [{ ButtonId: 160, FunctionId: 2, FunctionData: [0, 0x68] }], "Native F13 save: " + mapping.ErrorText);
            Key(164).GroupIndex = (int)RazerHidMappingGroup.Macro;
            Key(164).MacroTargetIndex = (int)MacroExecutionTarget.Software;
            Key(164).OptionIndex = 0;
            await mapping.ApplyAsync();
            Require(mapping.HasError && hid.Writes == 1 && !macro.AllTriggers.Any(), "Missing reader disabled M5");
            Require(!RazerPrivateKeyInput.IsPrivateCollection(device with { Usage = 6 }), "Typing stream accepted");
            var status = device with { UsagePage = 0xFF00 };
            var vendor = status with { DevicePath = "qa-private", Usage = 1 };
            WindowsHidDiscovery.HidInterfaceDescriptor[] collections = [status];
            var stream = new MouseHostQaStream();
            var press = new TaskCompletionSource<MacroInput>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<MacroInput>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var reader = new RazerPrivateKeyInput((input, down) => (down ? press : release).TrySetResult(input),
                findInterfaces: _ => Task.FromResult<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>(collections),
                openStream: input => input == vendor ? stream : new MouseHostQaStream())
                { SupportsInputReport = (input, id) => input == vendor && id == 8 };
            detail.PrivateKeyReader = reader.GetReaderCompletionAsync;
            await mapping.ApplyAsync();
            Require(mapping.HasError && hid.Writes == 1 && !macro.AllTriggers.Any(), "Status-only receiver disabled M5");
            collections = [status, vendor];
            await mapping.ApplyAsync();
            var binding = macro.Trigger?.SoftwareBinding ?? macro.SoftwareBinding;
            Require(!mapping.HasError && hid.Writes == 2 && macro.Trigger is not null &&
                binding is { ButtonId: 164, OriginalFunctionId: 2, InstanceId: "keyboard-A" },
                $"M5 software bind: {mapping.ErrorText} writes={hid.Writes}, binding={binding?.ButtonId}, input={macro.Trigger?.Input.DeviceId:X4}");
            stream.Send([8, 36]);
            stream.Send([8, 0]);
            var actual = await press.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Require(macro.Trigger!.Input.Matches(actual) && actual.Matches(await release.Task.WaitAsync(TimeSpan.FromSeconds(2))),
                "Wireless M5 press/release mismatch");
            actual.InstanceId = "keyboard-B";
            Require(!macro.Trigger.Input.Matches(actual), "Another keyboard inherited M5");
            await mapping.ReadAsync();
            Require(Key(164).SoftwareMacroId == macro.Id && !mapping.CanApply, "Lost M5 after reload");
            Key(164).ExecutionModeIndex = (int)MacroPlaybackMode.Repeat;
            Key(164).ExecutionRepeatCount = 3;
            await mapping.ApplyAsync();
            Require(!mapping.HasError && macro.Trigger is { PlaybackMode: MacroPlaybackMode.Repeat, RepeatCount: 3 } &&
                hid.Writes == 2, "M5 playback change lost or unrelated keys written");
            fail = true;
            Key(160).OptionIndex = RazerHidMappingActions.KeyOptionIndex(0x69);
            await mapping.ApplyAsync();
            Require(mapping.HasError && hid.Writes == 4, "Expected F14 write and rollback");
            await mapping.ReadAsync();
            Require(Key(160).CreateAction() is { FunctionId: 2, Data: [0, 0x68] }, "M1 rollback lost F13");
            fail = false;
            canSaveMacro = false;
            var error = await macros.TryClearMacroTriggerAsync(macro.Id, macro.Trigger!.Input, false);
            Require(error is not null && macro.Trigger is not null && hid.Writes == 6 &&
                document.Devices[detail.ProfileDeviceKey].Keyboard.ButtonMappings!.Single(m => m.ButtonId == 164).FunctionId == RazerHidMappingFunctions.Off,
                "Failed unbind did not roll back M5");
            canSaveMacro = true;
            error = await macros.TryClearMacroTriggerAsync(macro.Id, macro.Trigger!.Input, false);
            await mapping.ReadAsync();
            Require(error is null && !macro.AllTriggers.Any() && hid.Writes == 7 &&
                Key(164).CreateAction() is { FunctionId: 2, Data: [0, 4] } &&
                document.Devices[detail.ProfileDeviceKey].Keyboard.ButtonMappings!.Single(m => m.ButtonId == 164).FunctionData is [0, 4],
                "Clearing M5 did not restore its assignment: " + error);
        }
        finally { macros.Dispose(); }
    }
}
#endif
