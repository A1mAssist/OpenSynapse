#if DEBUG
using System.Collections.Concurrent;
using System.Threading.Channels;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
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
                await File.WriteAllTextAsync(output, "PASS fixed/multi-slot reads; Viper firmware DPI/power; stage selection frames; shared button fallback; Basilisk/Viper/Naga private-key identities; missing/denied/wrong-device input; concurrent reader reuse; request cancellation; report dispatch; disconnect/reconnect; stopped channel rejects takeover");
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
