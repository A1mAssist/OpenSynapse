#if DEBUG
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    internal static RazerKeyboardViewModel CreateKeyEditorPreview(RazerHidMappingViewModel mapping, ushort productId) =>
        new(new("qa-keyboard", productId, "QA", 91, false), new AutoApplyTransport { DeadZone = (byte)(productId == 0x02E6 ? 12 : 5) },
            () => ProfileDocument.CreateDefault(), _ => Task.FromResult(true))
        { _mapping = mapping };

    internal void EnableKeyEditorMappingPreview() => MappingVisibility = Microsoft.UI.Xaml.Visibility.Visible;

    internal async Task VerifyDeadZoneQaAsync()
    {
        var transport = (AutoApplyTransport)_transport;
        var analog = Analog!;
        if (transport.Writes != 0 || analog.BottomDeadZoneIndex != 1)
            throw new InvalidOperationException("The initial dead-zone read changed hardware.");
        analog.ContinuousRapidTrigger = false;
        await analog.ApplyDeadZoneAsync(2);
        if (transport.Writes != 1 || transport.DeadZone != AnalogLayout!.BottomDeadZonePresets[2] ||
            analog.BottomDeadZoneIndex != 2 || analog.ContinuousRapidTrigger)
            throw new InvalidOperationException("Applying the dead zone also changed the Rapid Trigger draft.");
        transport.FailNextWrite = true;
        await analog.ApplyDeadZoneAsync(0);
        if (transport.DeadZone != AnalogLayout.BottomDeadZonePresets[2] || analog.BottomDeadZoneIndex != 2 ||
            string.IsNullOrWhiteSpace(analog.DeadZoneStatusText))
            throw new InvalidOperationException("The rejected dead-zone change did not recover the previous selection.");
        var writes = transport.Writes;
        transport.ActiveProfile = 4;
        await analog.ApplyDeadZoneAsync(0);
        if (transport.Writes != writes || analog.ActiveProfileId != 4)
            throw new InvalidOperationException("A dead-zone edit crossed a hardware slot change.");
    }

    internal async Task VerifyOnboardPresetsQaAsync()
    {
        var transport = (AutoApplyTransport)_transport;
        var analog = Analog!;
        var writes = transport.Writes;
        if (PresetProfileIndex != 3 || PresetProfileOptions.Count != 6)
            throw new InvalidOperationException("The preset selector did not reflect the active slot.");
        await SelectPresetProfileAsync(1, default);
        if (transport.ActiveProfile != 2 || transport.Writes != writes + 1 || PresetProfileIndex != 1 ||
            analog.CanEditDeadZone || analog.CanEditRapidTrigger || analog.CanEditActuation || analog.CanApplySnapTap)
            throw new InvalidOperationException("Selecting the factory preset rewrote its contents or left it editable.");
        await analog.ApplyDeadZoneAsync(0);
        if (transport.Writes != writes + 1) throw new InvalidOperationException("Factory preset accepted a dead-zone edit.");
        transport.FailNextWrite = true;
        await SelectPresetProfileAsync(4, default);
        if (transport.ActiveProfile != 2 || PresetProfileIndex != 1 || PresetProfileStatus.Length == 0)
            throw new InvalidOperationException("A rejected preset switch changed the displayed selection.");
        transport.ActiveProfile = 6;
        await analog.RefreshForProfileAsync(6);
        if (PresetProfileIndex != 5 || !analog.CanEditDeadZone)
            throw new InvalidOperationException("A hardware preset switch did not update the selector or unlock the editor.");
        await ApplyPersistedMappingsAsync([new() { ButtonId = 31, FunctionId = 0 }], 3, default);
        if (transport.Writes != writes + 3)
            throw new InvalidOperationException("A mapping snapshot was replayed into a different onboard preset.");
        await VerifyPresetSettingsAsync();
    }

    private static async Task VerifyPresetSettingsAsync()
    {
        var profile = ProfileDocument.CreateDefault();
        var transport = new AutoApplyTransport { ActiveProfile = 4 };
        var vm = new RazerKeyboardViewModel(new("qa-keyboard", 0x02D0, "QA", 91, false), transport,
            () => profile, _ => Task.FromResult(true));
        vm.ApplyState(new(null, null, null, null, false, 1000, []) { GameModeOptions = new(true, false, false) });
        var analog = vm.Analog!;
        await analog.LoadAsync();
        vm.SelectedPollingIndex = Array.IndexOf(vm.PollingRates, 500);
        vm.GameModeDisableAltTab = true;
        var polling = vm.PreparePollingAutoApply(default)!;
        var options = vm.PrepareGameModeOptionsAutoApply(default)!;
        transport.ActiveProfile = 3;
        await analog.RefreshForProfileAsync(3);
        if (string.IsNullOrEmpty(await polling()) || string.IsNullOrEmpty(await options()) ||
            vm.SelectedPollingIndex != vm._appliedPollingIndex || vm.GameModeDisableAltTab || transport.Writes != 0)
            throw new InvalidOperationException("A queued polling or game-mode edit followed the keyboard to a new slot.");

        transport.ActiveProfile = 2;
        await analog.RefreshForProfileAsync(2);
        profile.Devices[vm.ProfileDeviceKey] = new DeviceProfileSettings
        {
            Keyboard = new() { PollingRateHertz = 500, GameModeDisableAltTab = true },
        };
        await vm.ApplyPersistedProfileAsync(OpenSynapse.Core.Sensors.PowerSourceKind.Unknown);
        if (vm.CanEditPresetSettings || !vm.CanEdit || transport.Writes != 0)
            throw new InvalidOperationException("The factory preset accepted restored options or locked unrelated controls.");
        transport.ActiveProfile = 6;
        await analog.RefreshForProfileAsync(6);
        await vm.ApplyPersistedProfileAsync(OpenSynapse.Core.Sensors.PowerSourceKind.Unknown);
        if (!vm.CanEditPresetSettings || transport.Writes != 2 || transport.Polling != 0x10 || transport.Selection != 7)
            throw new InvalidOperationException("Writable preset did not restore polling and game-mode options.");
    }

    internal static RazerKeyboardViewModel CreateFullscreenPollingPreview(
        ProfileDocument profile, Func<CancellationToken, Task<bool>> save)
    {
        var vm = new RazerKeyboardViewModel(new("qa-keyboard", 0x02E6, "Razer Huntsman V3 Pro Low-Profile TKL 8KHz · QA", 91, false),
            new AutoApplyTransport(), () => profile, save);
        vm.ApplyState(new(null, null, null, null, false, 1000, []));
        profile.Devices[vm.ProfileDeviceKey] = new DeviceProfileSettings
        {
            Keyboard = new() { FullscreenPollingRateHertz = 8000 },
        };
        return vm;
    }

    internal static RazerKeyboardViewModel CreateAutoApplyPreview()
    {
        var profile = ProfileDocument.CreateDefault();
        var vm = new RazerKeyboardViewModel(new("qa-keyboard", 0x02E6, "Razer Huntsman V3 Pro Low-Profile TKL 8KHz · QA", 91, false),
            new AutoApplyTransport(), () => profile, _ => Task.FromResult(true));
        vm.ApplyState(new(null, null, null, null, false, 1000, []));
        vm.ApplyLighting(new(60, RazerChromaEffect.Spectrum, [], null, null, null, null, []));
        return vm;
    }

    internal static async Task<string> VerifyAutoApplyAsync()
    {
        var profile = ProfileDocument.CreateDefault();
        var transport = new AutoApplyTransport();
        var failSave = false;
        var vm = new RazerKeyboardViewModel(new("qa-keyboard", 0x02E6, "QA", 91, false), transport,
            () => profile, _ => { var saved = !failSave; failSave = false; return Task.FromResult(saved); });
        var token = CancellationToken.None;
        void Check(bool condition, string detail)
        {
            if (!condition) throw new InvalidOperationException("Keyboard auto apply: " + detail);
        }
        vm.ApplyState(new(null, null, null, null, false, 1000, []));
        vm.ApplyLighting(new(60, RazerChromaEffect.Spectrum, [], null, null, null, null, []));
        Check(vm.PrepareGameModeAutoApply(token) is null && vm.PreparePollingAutoApply(token) is null &&
            vm.PrepareBrightnessAutoApply(token) is null && transport.Writes == 0, "readback wrote");

        vm.GameModeEnabled = true;
        var game = vm.PrepareGameModeAutoApply(token)!;
        vm.GameModeEnabled = false;
        Check(await game() is null && transport.GameMode &&
            profile.Devices[vm.ProfileDeviceKey].Keyboard.GamingModeEnabled == true, "game mode snapshot");

        vm.SelectedPollingIndex = 4;
        var polling = vm.PreparePollingAutoApply(token)!;
        vm.SelectedPollingIndex = 6;
        Check(await polling() is null && transport.Polling == 0x10 &&
            profile.Devices[vm.ProfileDeviceKey].Keyboard.PollingRateHertz == 500, "polling snapshot");

        vm.Brightness = 80;
        var brightness = vm.PrepareBrightnessAutoApply(token)!;
        failSave = true;
        Check(!string.IsNullOrEmpty(await brightness()) && vm.Brightness == 60 &&
            transport.Brightness == RazerChromaStandardProtocol.ToBrightnessLevel(60), "save rollback");
        Check(await brightness() is null && profile.Devices[vm.ProfileDeviceKey].Chroma?.BrightnessPercent == 80,
            "retry did not save captured brightness");
        Check(vm.PrepareBrightnessAutoApply(token) is null, "saved brightness remained dirty");

        vm.GameModeEnabled = false;
        var failed = vm.PrepareGameModeAutoApply(token)!;
        transport.FailNextWrite = true;
        Check(!string.IsNullOrEmpty(await failed()) &&
            profile.Devices[vm.ProfileDeviceKey].Keyboard.GamingModeEnabled == true, "rejected write persisted");
        Check(await failed() is null, "rejected write could not retry");

        vm.SelectedPollingIndex = 3;
        var stale = vm.PreparePollingAutoApply(token)!;
        var before = transport.Writes;
        profile.ActiveProfileName = "Other";
        Check(!string.IsNullOrEmpty(await stale()) && transport.Writes == before, "active profile crossed");
        stale = vm.PreparePollingAutoApply(token)!;
        profile = ProfileDocument.CreateDefault();
        Check(!string.IsNullOrEmpty(await stale()) && transport.Writes == before, "document crossed");
        using var cancelled = new CancellationTokenSource();
        var cancel = vm.PreparePollingAutoApply(cancelled.Token)!;
        cancelled.Cancel();
        Check(!string.IsNullOrEmpty(await cancel()) && transport.Writes == before, "cancelled write ran");
        vm._restoringProfile = true;
        Check(vm.PreparePollingAutoApply(token) is null, "profile restore prepared another write");
        return "PASS keyboard: readback, captured values, rollback/retry, rejected write, profile/cancellation guards";
    }

    private sealed class AutoApplyTransport : IRazerFeatureTransport
    {
        internal bool GameMode;
        internal byte Polling = 0x08;
        internal byte Selection = 3;
        internal byte Brightness = 153;
        internal byte DeadZone = 5;
        internal byte ActiveProfile = 3;
        internal int Writes;
        internal bool FailNextWrite;

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass,
            byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait,
            CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false) =>
            throw new NotSupportedException();

        public Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request,
            TimeSpan deviceWait, CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (devicePath != "qa-keyboard") throw new InvalidOperationException("Unexpected QA target");
            var bytes = request.ToArray();
            var command = (bytes[7], bytes[8]);
            if (command is (0x00, 0x08) or (0x00, 0x40) or (0x00, 0x5A) or (0x10, 0x05) or (0x02, 0x28) or (0x05, 0x04))
            {
                Writes++;
                if (FailNextWrite) { FailNextWrite = false; throw new IOException("QA rejected write"); }
                if (command == (0x00, 0x08)) GameMode = bytes[9] != 0;
                else if (command == (0x00, 0x40)) Polling = bytes[10];
                else if (command == (0x00, 0x5A)) Selection = bytes[10];
                else if (command == (0x02, 0x28)) DeadZone = bytes[10];
                else if (command == (0x05, 0x04)) ActiveProfile = bytes[9];
                else Brightness = bytes[11];
            }
            byte[] data = command switch
            {
                (0x05, 0x84) or (0x05, 0x04) => [ActiveProfile],
                (0x05, 0x81) => [6, 1, 2, 3, 4, 5, 6],
                (0x05, 0x88) => bytes[9..(9 + bytes[6])],
                (0x02, 0x99) or (0x02, 0x9A) => bytes[9..(9 + bytes[6])],
                (0x02, 0xA0) => [bytes[9], 1],
                (0x02, 0xA8) or (0x02, 0x28) => [bytes[9], DeadZone],
                (0x02, 0xA7) => [bytes[9], 1, 1, 31, 33, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0],
                (0x00, 0x88) or (0x00, 0x08) => [(byte)(GameMode ? 1 : 0), 0, 0, 0],
                (0x00, 0xC0) or (0x00, 0x40) => [bytes[9], Polling],
                (0x00, 0xDA) or (0x00, 0x5A) => [bytes[9], Selection, 0],
                (0x10, 0x85) or (0x10, 0x05) => [Brightness],
                _ => throw new NotSupportedException(),
            };
            if (command == (0x02, 0x99))
                for (var offset = 2; offset < data.Length; offset += 5)
                {
                    data[offset + 1] = 0x79;
                    data[offset + 3] = 0x7F;
                    data[offset + 4] = 0xF8;
                }
            var response = new byte[RazerFeatureReport.Length];
            response[1] = 2; response[2] = bytes[2]; response[6] = (byte)data.Length;
            response[7] = bytes[7]; response[8] = bytes[8];
            data.CopyTo(response, RazerFeatureReport.ArgumentsOffset);
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return Task.FromResult(response);
        }
    }
}
#endif
