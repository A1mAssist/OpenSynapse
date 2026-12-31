#if DEBUG
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading.Channels;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchMouseHostMappingQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_MOUSE_HOST_QA_RESULT") is not { Length: > 0 } output)
            return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Mouse host mapping QA requires an isolated instance.");
        Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
        {
            try
            {
                await VerifyMouseHostMappingInputsAsync();
                await File.WriteAllTextAsync(output, "PASS Basilisk V3 X 00B9 media/HyperShift readback and replay; Basilisk Ultimate 0086/0088 tilt macros; fixed/multi-slot reads; Viper firmware DPI/power; stage selection frames; shared button fallback; Basilisk/Viper/Naga private-key identities; missing/denied/wrong-device input; concurrent reader reuse; request cancellation; report dispatch; disconnect/reconnect; stopped channel rejects takeover");
            }
            catch (Exception exception) { await File.WriteAllTextAsync(output, "FAIL " + exception); }
            finally { Exit(); }
        });
        return true;
    }

    private static async Task VerifyMouseHostMappingInputsAsync()
    {
        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(reply =>
        {
            reply[1] = 0x02;
            reply[9] = (reply[7], reply[8]) switch
            {
                (0x05, 0x84) => 3,
                (0x03, 0x83) => 1,
                _ => throw new InvalidOperationException("Unexpected mouse profile command."),
            };
            reply[89] = RazerFeatureReport.CalculateCrc(reply);
            return reply;
        });
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        static RazerHidDeviceConnection Mouse(ushort pid) => new(
            RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!, $"qa-{pid:X4}", $"mouse-{pid:X4}",
            RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.OnboardProfileRead },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        await VerifyBasiliskButtonRepliesAsync();
        foreach (ushort pid in new ushort[] { 0x0086, 0x0088 }) await VerifyBasiliskTiltAsync(Mouse(pid));
        foreach (var pid in new ushort[] { 0x00B4, 0x00C8, 0x00E5, 0x00E6 })
        {
            var mouse = Mouse(pid);
            Require(await service.GetActiveOnboardProfileIdAsync(mouse) == 1 &&
                await service.ResolveActiveProfileIdAsync(mouse, allowFallback: false) == 1 && transport.Requests.Count == 0,
                $"Fixed-slot mouse {pid:X4} queried or selected a different profile.");
        }
        Require(await service.GetActiveOnboardProfileIdAsync(Mouse(0xB00A)) == 3 &&
            await service.GetActiveOnboardProfileIdAsync(Mouse(0x00BF)) == 1 && transport.Requests.Count == 2,
            "Multi-slot or alternate profile dialect stopped reading hardware.");
        RazerMouseStageSelectionQa.Verify();
        ushort[] firmwareMice = [0x00E5, 0x00E6];
        var journal = new MouseModeQaJournal(firmwareMice);
        var runtime = new RazerMousePrivateKeyRuntime(transport: transport, modeStore: journal,
            findInterfaces: _ => throw new InvalidOperationException("Firmware DPI must not open a host channel."));
        await runtime.SyncAsync(firmwareMice, CancellationToken.None,
            prepareHost: (_, _) => throw new InvalidOperationException("Firmware DPI must not prepare host input."));
        foreach (var pid in firmwareMice)
            Require(!RazerMouseHostMappingSession.IsEnabled(pid) &&
                !RazerHidDeviceService.GetCapabilities(Mouse(pid).Definition).Contains(RazerHidBackendCapability.DeviceModeWrite) &&
                !runtime.IsDriverMode(pid) && !await runtime.HandleAsync(pid, 82, default) &&
                !await runtime.HandleDpiActionAsync(pid, 1, default) && !await runtime.RestoreNormalModeAsync(pid, default),
                $"Viper {pid:X4} DPI/power button was taken away from firmware.");
        Require(!RazerMousePrivateKeyRuntime.NeedsRetry(firmwareMice, new Dictionary<ushort, bool>()) &&
            !runtime.HasPendingModeRestore && journal.Load().Count == 0 &&
            await runtime.SuspendConnectedMiceAsync(firmwareMice, default) &&
            await runtime.ResumePausedMiceAsync(default) && transport.Requests.Count == 2,
            "Viper firmware DPI/power modes must be left alone during normal operation and system pause.");
        await runtime.ResetAsync();

        var modes = new StageKeyQaTransport(mode: 3);
        var ordinaryMouse = new WindowsHidDiscovery.HidInterfaceDescriptor("qa-mouse-mode", "mouse-mode",
            0x1532, 0x00CC, 0, 0, RazerFeatureReport.Length, 1, 2, DeviceAccessState.Available, "Mouse QA");
        var ordinaryRuntime = new RazerMousePrivateKeyRuntime(transport: modes, findInterfaces: _ =>
            Task.FromResult<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>([ordinaryMouse]));
        Require(await ordinaryRuntime.SuspendConnectedMiceAsync([0x00CC], default) && modes.Mode == 0 &&
            await ordinaryRuntime.ResumePausedMiceAsync(default) && modes.Mode == 3,
            "Ordinary mice must still release driver mode on pause and restore it on resume.");
        await ordinaryRuntime.ResetAsync();

        {
            const ushort pid = 0x00A6;
            var fake = new StageKeyQaTransport();
            var mouse = new WindowsHidDiscovery.HidInterfaceDescriptor($"qa-keys-{pid}", $"qa-mouse-{pid}",
                0x1532, pid, 0, 0, 91, 1, 2, DeviceAccessState.Available, "QA");
            var keys = new RazerMousePrivateKeyRuntime(transport: fake,
                findInterfaces: _ => Task.FromResult<IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor>>([mouse]));
            try
            {
                await keys.SyncAsync([pid], default);
                Require(!await keys.HandleDpiActionAsync(pid, 1, default) && fake.Writes == 0,
                    "DPI up wrapped past the last stage.");
                Require(await keys.HandleAsync(pid, 82, default) && fake.Writes == 1,
                    "Private DPI cycle did not write the first stage.");
                Require(await keys.HandleAsync(pid, 33, default) && fake.Writes == 1,
                    "A firmware stage change was applied twice.");
            }
            finally { await keys.ResetAsync(); }
            Require(fake.Mode == 0 && !keys.HasPendingModeRestore, "Original mode was not restored.");
        }

        byte[] buttonIds = [1, 2, 3, 4, 5, 9, 10, 0x0F, 0x34, 0x35, 0x60, 0x6A];
        var visual = new RazerMappingVisual(new(new Uri("file:///mouse-qa.png"), 900, 1024,
            new Dictionary<byte, RazerMappingPoint>())
        { ButtonNames = buttonIds.Reverse().ToDictionary(id => id, id => $"Button {id}") }, null, null);
        foreach (var productId in new ushort[] { 0x0099, 0x00AA, 0x00CB, 0x00CC, 0x00CD, 0x00D6 })
        {
            Require(RazerMappingAssetService.GetFallbackButtonIds(productId, RazerMappingDeviceKind.Mouse, visual)
                .SequenceEqual(buttonIds), $"Product {productId:X4} lost its official button fallback.");
            foreach (var (button, code) in new (byte, byte)[] { (0x6A, 84), (0x60, 82) })
            {
                var input = RazerMouseMacroTriggerResolver.Resolve(productId, button, isNaga: false);
                Require(input is { Kind: MacroInputKind.RazerKey } && input.RazerKeyCode == code &&
                    RazerSpecialKeyMap.TryResolveButtonId(productId, code, out var canonical) && canonical == button,
                    $"Product {productId:X4} private button {button:X2} did not round trip.");
            }
        }
        foreach (var (pid, button, code) in new (ushort, byte, byte)[]
            { (0x00B9, 0x39, 89), (0x0091, 0x60, 82), (0x0078, 0x60, 82), (0x008F, 0x0B, 32) })
            Require(RazerSpecialKeyMap.TryResolve(pid, button, out var actual) && actual == code,
                $"Related mouse {pid:X4} private key changed.");
        foreach (var pid in new ushort[] { 0x0089, 0x00B9, 0x00D3, 0x00D4 })
            Require(RazerPrivateKeyCatalog.CanObserveHyperShift(pid) &&
                RazerPrivateKeyCatalog.IsHyperShift(pid, 89),
                $"Mouse {pid:X4} HyperShift key was not recognized from its Synapse bundle.");
        Require(RazerMappingAssetService.GetFallbackButtonIds(0xFFFF, RazerMappingDeviceKind.Mouse,
            RazerMappingVisual.Empty).Length == 0, "An unknown mouse invented a button table.");
        Require((await RazerMappingAssetService.Shared.GetFallbackButtonIdsAsync(0x008F,
            RazerMappingDeviceKind.Mouse, CancellationToken.None)).Length > 0, "Naga's offline fallback disappeared.");

        var device = new WindowsHidDiscovery.HidInterfaceDescriptor("qa-private", "mouse-a", 0x1532,
            0x00CC, 16, 0, 0, 1, 0, DeviceAccessState.Available, "Mouse QA");
        var events = new ConcurrentQueue<(MacroInput Input, bool Down)>();
        var cancelled = new TaskCompletionSource<MacroInput>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pressed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var present = false;
        var readable = false;
        var opens = 0;
        var stream = new MouseHostQaStream();
        using var reader = new RazerPrivateKeyInput((input, down) =>
        {
            events.Enqueue((input, down));
            if (down && input.RazerKeyCode == 82) pressed.TrySetResult();
        }, cancelled: input => cancelled.TrySetResult(input),
            findInterfaces: async _ => { await Task.Yield(); return present ? [device] : []; },
            openStream: _ =>
            {
                if (!readable) throw new UnauthorizedAccessException("Simulated unreadable private collection.");
                Interlocked.Increment(ref opens);
                return stream;
            });
        Require(await reader.GetReaderCompletionAsync(0x00CC, "mouse-a", CancellationToken.None) is null,
            "A missing private collection was considered ready.");
        present = true;
        Require(await reader.GetReaderCompletionAsync(0x00CC, "mouse-a", CancellationToken.None) is null,
            "A denied private collection was considered ready.");
        readable = true;
        using var save = new CancellationTokenSource();
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            reader.GetReaderCompletionAsync(0x00CC, "mouse-a", index == 0 ? save.Token : CancellationToken.None)));
        var lifetime = concurrent[0] ?? throw new InvalidOperationException("A readable matching mouse was rejected.");
        Require(opens == 1 && concurrent.All(task => ReferenceEquals(task, lifetime)),
            "Concurrent readiness checks reopened the active collection.");
        Require(await reader.GetReaderCompletionAsync(0x00CC, "mouse-b", CancellationToken.None) is null,
            "Another physical mouse's reader was accepted.");
        Require(await reader.GetReaderCompletionAsync(0x00AA, "mouse-a", CancellationToken.None) is null,
            "Another PID's reader was accepted.");
        Require(ReferenceEquals(await reader.GetReaderCompletionAsync(0x00CC, "MOUSE-A", save.Token), lifetime),
            "Physical device identity comparison became case sensitive.");
        save.Cancel();
        Require(!lifetime.IsCompleted, "Cancelling a save stopped the private input reader.");
        stream.Send([4, 84]);
        stream.Send([4, 0]);
        stream.Send([8, 82]);
        await pressed.Task.WaitAsync(TimeSpan.FromSeconds(3));
        stream.Send([]);
        await lifetime.WaitAsync(TimeSpan.FromSeconds(3));
        var held = await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(3));
        Require(held.RazerKeyCode == 82 && held.InstanceId == "mouse-a", "Disconnect failed to cancel a held key.");
        Require(events.Select(item => (item.Input.RazerKeyCode, item.Down))
                .SequenceEqual(new[] { (84, true), (84, false), (82, true) }) &&
            events.All(item => item.Input.DeviceId == 0x00CC && item.Input.InstanceId == "mouse-a"),
            "Private report 4/8 keys were lost, duplicated or attributed to another mouse.");
        stream = new MouseHostQaStream();
        var replacement = await reader.GetReaderCompletionAsync(0x00CC, "mouse-a", CancellationToken.None);
        Require(replacement is { IsCompleted: false } && !ReferenceEquals(replacement, lifetime) && opens == 2,
            "A disconnected reader was reused instead of reopened.");
        reader.Dispose();
        await replacement!.WaitAsync(TimeSpan.FromSeconds(3));
        Require(await reader.GetReaderCompletionAsync(0x00CC, "mouse-a", CancellationToken.None) is null,
            "A disposed reader was considered ready.");

        try
        {
            await RazerMouseHostMappingSession.StartAsync("qa-no-hardware", 0x00CC, "mouse-a", [], [], lifetime,
                (_, _, _) => false, (_, _, _) => Task.CompletedTask, null, CancellationToken.None);
            throw new InvalidOperationException("Takeover accepted a stopped private input channel.");
        }
        catch (IOException exception) when (exception.Message == "The mouse private-key input reader has stopped.") { }
    }

    private static async Task VerifyBasiliskButtonRepliesAsync()
    {
        const ushort pid = 0x00B9;
        var mouse = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!,
            "qa-basilisk", "mouse-00B9", RazerHidEndpointState.Resolved,
            new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.MappingRead, RazerHidBackendCapability.MappingWrite },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var transport = new RazerHidDeviceViewModel.KeyboardAutoApplyQaTransport(reply =>
        {
            // Both HyperShift replies echo layer zero. The private macro owns 39 on the base layer.
            if (reply[7] != 2) throw new InvalidOperationException("Unexpected Basilisk command class.");
            if (reply[8] == 0x8C)
            {
                var payload = (reply[10], reply[11]) switch
                {
                    (0x39, 0) => "01390000000000000000",
                    (0x39, 1) => "0139000C010000000000",
                    (0x60, 1) => "0160000A0100E2000000",
                    _ => throw new InvalidOperationException("Unexpected Basilisk assignment read."),
                };
                Convert.FromHexString(payload).CopyTo(reply, RazerFeatureReport.ArgumentsOffset);
            }
            else if (reply[8] != 0x0C || !reply.AsSpan(9, 6).SequenceEqual(new byte[] { 1, 0x39, 1, 0x0C, 1, 1 }))
                throw new InvalidOperationException("Unexpected Basilisk assignment write.");
            reply[1] = 2;
            reply[89] = RazerFeatureReport.CalculateCrc(reply);
            return reply;
        });
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        var rows = new List<ButtonMappingProfile>();
        foreach (var (button, mode) in new (byte, byte)[] { (0x39, 0), (0x39, 1), (0x60, 1) })
        {
            var row = await service.GetButtonAssignmentAsync(mouse, button, mode);
            rows.Add(RazerHidMappingActions.ToProfileMapping(row.ButtonId, row.Mode, row.FunctionId, row.Data, null));
        }
        var assignments = RazerMouseHostMappingSession.PrepareAssignments(pid, rows);
        if (assignments[(0x39, 0)] is not { FunctionId: RazerHidMappingFunctions.Off, Data: [] } ||
            assignments[(0x39, 1)] is not { FunctionId: RazerHidMappingFunctions.ModeButtonkey, Data: [1] } ||
            assignments[(0x60, 1)] is not { FunctionId: RazerHidMappingFunctions.MediaKeys, Data: [0, 0xE2] })
            throw new InvalidOperationException("Basilisk macro, HyperShift or mute assignment changed.");

        var edges = new List<(int Key, bool Down, bool Shift)>();
        await using var host = RazerKeypadMappingRuntime.CreateForMouse(mouse.InstanceId, pid, assignments,
            new KeypadQaSink(), (input, down, shift) => edges.Add((input.RazerKeyCode, down, shift)));
        await host.ProcessButtonAsync(0x39, true);
        if (host.IsHyperShiftHeld) throw new InvalidOperationException("The base-layer macro activated HyperShift.");
        await host.ProcessButtonAsync(0x39, false);
        if (edges is not [(89, true, false), (89, false, false)])
            throw new InvalidOperationException("Basilisk macro did not receive a paired base-layer press and release.");

        rows[1].FunctionData = [0];
        rows[2].FunctionData = [0];
        var document = ProfileDocument.CreateDefault();
        document.Profiles[document.ActiveProfileName].Global.Viper.ButtonMappings = rows;
        var coordinator = new DeviceProfileApplyCoordinator([new RazerHidProfileApplier(service, _ => mouse)]);
        var replay = await coordinator.ApplyAsync(document, [mouse.ToDescriptor()], Core.Sensors.PowerSourceKind.FullPowerAdapter);
        if (!replay.Succeeded || !replay.Devices.Single().Items.Any(item => item.Key == "mapping.1.96" &&
            item.Status == ProfileSettingApplyStatus.Skipped) || transport.Requests.Any(request => request[8] != 0x8C))
            throw new InvalidOperationException("Legacy snapshot overwrote a live Basilisk action: " + string.Join("; ", replay.Errors));
        await service.SetButtonAssignmentAsync(mouse, 0x39, 1, RazerHidMappingFunctions.ModeButtonkey, [0]);
        if (transport.Requests.TakeLast(2).Select(request => request[8]).ToArray() is not [0x0C, 0x8C])
            throw new InvalidOperationException("HyperShift write was not verified.");
        var truncated = RazerFeatureReport.CreateRequest(0x1F, 6, 2, 0x8C, [1, 0x60, 0, 0x0A, 1, 0]);
        truncated[1] = 2;
        truncated[89] = RazerFeatureReport.CalculateCrc(truncated);
        try
        {
            RazerHidMappingProtocol.ParseAssignment(truncated);
            throw new InvalidOperationException("A truncated media key was accepted.");
        }
        catch (InvalidDataException) { }
    }

    private static async Task VerifyBasiliskTiltAsync(RazerHidDeviceConnection mouse)
    {
        var pid = mouse.Definition.ProductId;
        void Check(bool ok, string error)
        {
            if (!ok) throw new InvalidOperationException($"{pid:X4}: {error}");
        }
        Check(RazerMousePrivateKeyRuntime.NeedsRetry([pid], new Dictionary<ushort, bool>()),
            "Mouse excluded from driver-mode synchronization.");
        byte[] buttons = [1, 2, 3, 4, 5, 11, 12, 0x34, 0x35, 15, 14, 9, 10];
        var transport = new MappingReviewQaTransport(buttons);
        foreach (var id in buttons)
        {
            var native = RazerMappingDefaults.Get(pid, false, id, 0)!;
            await transport.SetAssignmentAsync(id, 0, native.FunctionId, native.Data);
        }
        transport.WrittenButtons.Clear();
        var fixture = new MacroExecutionQaFixture();
        await fixture.OpenAsync();
        var workspace = fixture.Workspace;
        try
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var runtime = (MacroRuntime)typeof(MacroWorkspace).GetField("_macroRuntime", flags)!.GetValue(workspace)!;
            typeof(MacroRuntime).GetField("_installInputHooks", flags)!.SetValue(runtime, false);
            fixture.Profile.Macros.Add(new() { Name = "Right", Steps = [new() { Kind = MacroStepKind.Delay, DelayMilliseconds = 10 }] });
            workspace.RefreshMacroState();
            var ready = false;
            var mapping = new RazerHidMappingViewModel(transport, true, productId: pid,
                localMacros: () => fixture.Profile.Macros,
                softwareTriggerResolver: id => RazerMouseMacroTriggerResolver.Resolve(pid, id, false),
                softwareTriggerBinder: workspace.TryApplyMacroBindingAsync,
                softwareTriggerClearer: workspace.TryClearMacroTriggerAsync,
                softwareMappingPreflightAsync: _ => ready ? Task.CompletedTask : throw new IOException("No tilt endpoint"),
                mappingCompletedAsync: _ => Task.CompletedTask) { DeviceInstanceId = mouse.InstanceId };
            await mapping.ReadAsync();
            foreach (var row in mapping.Rows.Where(row => row.ButtonId is 0x34 or 0x35))
            {
                row.GroupIndex = (int)RazerHidMappingGroup.Macro;
                row.MacroTargetIndex = (int)MacroExecutionTarget.Software;
                row.OptionIndex = row.ButtonId - 0x34;
            }
            await mapping.ApplyAsync();
            Check(mapping.HasError && transport.Writes == 0 && fixture.Saves == 0, "Missing filter modified a binding.");
            ready = true;
            await mapping.ApplyAsync();
            Check(!mapping.HasError && transport.Writes == 2,
                $"Tilt save failed: {mapping.ErrorText} {mapping.StatusText} writes={string.Join(',', transport.WrittenButtons)}");
            var saved = await fixture.Store.LoadAsync();
            var macros = saved.Profiles[saved.ActiveProfileName].Macros;
            Check(macros.Count == 2 && !mapping.CanApply, "Tilt edits did not commit cleanly.");
            foreach (var macro in macros)
                Check(macro.Trigger is { } trigger && RazerHidWorkspace.RequiresMouseHostMapping(macro, trigger, mouse),
                    "Reloaded base-layer tilt did not request its device channel.");
            var rows = new List<ButtonMappingProfile>();
            foreach (var id in buttons)
            {
                var row = await transport.GetAssignmentAsync(id, 0);
                var native = RazerMappingDefaults.Get(pid, false, id, 0)!;
                Check(id is 0x34 or 0x35 ? row.FunctionId == RazerHidMappingFunctions.ButtonCode &&
                    row.Data.SequenceEqual(new byte[] { id == 0x34 ? (byte)0x68 : (byte)0x69 }) :
                    row.FunctionId == native.FunctionId && row.Data.SequenceEqual(native.Data), $"Unexpected output for {id:X2}.");
                rows.Add(new() { ButtonId = id, Mode = 0, FunctionId = row.FunctionId, FunctionData = row.Data.ToList() });
            }
            var assignments = RazerMouseHostMappingSession.PrepareAssignments(pid, rows);
            var hooks = RazerMouseHostMappingSession.MouseHooksFor(pid, assignments);
            Check(hooks[^2] == RazerFilterInputProtocol.MouseTiltLeftHook && hooks[^1] == RazerFilterInputProtocol.MouseTiltRightHook,
                "Missing physical tilt switch hooks.");
            runtime.UpdateMacros(macros);
            var started = Channel.CreateUnbounded<string>();
            runtime.PlaybackStarted += (macro, _, _) => started.Writer.TryWrite(macro.Id);
            var handle = typeof(MacroRuntime).GetMethod("HandleInput", flags)!.CreateDelegate<Func<MacroInputEvent, bool>>(runtime);
            var wheel = RazerMouseMacroTriggerResolver.Resolve(pid, 0x34, false)!;
            Check(!handle(new(wheel, false, 1)), "A global horizontal scroll claimed a device tilt.");
            wheel.DeviceId = pid;
            wheel.InstanceId = "another-mouse";
            Check(!runtime.HandleDeviceInput(wheel, true, false), "Another mouse fired the binding.");
            await using var host = RazerKeypadMappingRuntime.CreateForMouse(mouse.InstanceId, pid, assignments,
                new KeypadQaSink(), tryHandleInput: runtime.HandleDeviceInput);
            void Edge(byte edge)
            {
                var frame = new byte[RazerFilterInputProtocol.InputFrameLength];
                frame[8] = frame[16] = 2;
                frame[26] = edge;
                Check(RazerFilterInputProtocol.TryParseInputFrame(frame, out var input), "Tilt frame rejected.");
                RazerMouseHostMappingSession.Dispatch(host, input, null);
            }
            async Task ExpectAsync(int index)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                Check(await started.Reader.ReadAsync(timeout.Token) == macros[index].Id, "Wrong tilt direction.");
                while (runtime.IsPlaying) await Task.Delay(1, timeout.Token);
            }
            await host.ProcessButtonAsync(9, true);
            await host.ProcessButtonAsync(10, true);
            Edge(1);
            await ExpectAsync(0);
            Edge(1);
            await host.ProcessButtonAsync(0x34, true);
            Edge(2);
            Edge(4);
            Edge(8);
            await ExpectAsync(1);
            macros[0].Trigger!.Mode = MacroTriggerMode.HoldRepeat;
            macros[0].Trigger!.PlaybackMode = MacroPlaybackMode.RepeatUntilStopped;
            Edge(1);
            Check(await started.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2)) == macros[0].Id,
                "Repeat failed to start.");
            Edge(2);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            while (runtime.IsPlaying) await Task.Delay(1, stop.Token);
            await host.ProcessButtonAsync(0x34, true);
            await ExpectAsync(0);
            Check(!started.Reader.TryPeek(out _), "A pulse or release replayed a tilt.");
            runtime.StartRecording(new() { RecordOwnWindow = true });
            Edge(4);
            Edge(8);
            Check(runtime.StopRecording() is [{ Input: { WheelHorizontal: true, WheelDelta: 120, MouseButton: 0 } }],
                "Physical tilt must record as one plain horizontal scroll.");
            await mapping.ReadAsync();
            var right = mapping.Rows.Single(row => row.ButtonId == 0x35);
            right.GroupIndex = (int)RazerHidMappingGroup.KeyboardKey;
            right.OptionIndex = 0;
            await mapping.ApplyAsync();
            Check(!mapping.HasError && transport.Writes == 3 && transport.WrittenButtons[^1].ButtonId == 0x35 &&
                fixture.Profile.Macros.SelectMany(m => m.AllTriggers).Single().Input.WheelDelta == -120,
                "Reassigning the right tilt changed another key or lost the left macro.");
        }
        finally { workspace.Dispose(); }
    }

    private sealed class MouseModeQaJournal(ushort[] products) : IDriverModeOwnershipStore
    {
        private readonly Dictionary<ushort, byte> _modes = products.ToDictionary(pid => pid, _ => (byte)0);
        public IReadOnlyDictionary<ushort, byte> Load() => _modes;
        public void Remove(ushort productId) => _modes.Remove(productId);
        public void Save(ushort productId, byte originalMode) => throw new InvalidOperationException("Unexpected mode ownership.");
    }

    private sealed class StageKeyQaTransport(byte mode = 0) : IRazerFeatureTransport
    {
        internal byte Mode { get; private set; } = mode;
        internal int Writes { get; private set; }

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass,
            byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false)
        {
            var frame = RazerFeatureReport.CreateRequest(transactionId, dataSize, commandClass, commandId, arguments.Span);
            var request = Convert.ToHexString(frame, 6, 3 + arguments.Length);
            if (deviceWait.TotalMilliseconds != 300) throw new Exception("Unexpected private-key wait.");
            if ((commandClass, commandId) is (0, 0x84) or (1, 0x82)) frame[9] = Mode;
            else if ((commandClass, commandId) is (0, 4) or (1, 2)) Mode = frame[9];
            else if (transactionId == 31 && request == "50048601")
            {
                frame[6] = 17;
                Convert.FromHexString("01090203019001C2ABCD09032003E81234").CopyTo(frame, 9);
            }
            else if (transactionId == 31 && request == "11040601030203019001C2ABCD09032003E81234") Writes++;
            else throw new Exception($"Unexpected private-key frame: {request}");
            frame[1] = 2;
            frame[89] = RazerFeatureReport.CalculateCrc(frame);
            return Task.FromResult(frame);
        }
    }

    private sealed class MouseHostQaStream : Stream
    {
        private readonly Channel<byte[]> _reports = Channel.CreateUnbounded<byte[]>();
        public void Send(byte[] report) => _reports.Writer.TryWrite(report);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try
            {
                var report = await _reports.Reader.ReadAsync(cancellationToken);
                report.CopyTo(buffer);
                return report.Length;
            }
            catch (ChannelClosedException) { return 0; }
        }
        protected override void Dispose(bool disposing) { _reports.Writer.TryComplete(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
#endif
