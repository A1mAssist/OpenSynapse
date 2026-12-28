#if DEBUG
using System.Buffers.Binary;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

internal static class RazerBleDpiQa
{
    internal static async Task VerifyAsync()
    {
        await VerifyCompactRepliesAsync();
        await VerifyStageReadRecoveryAsync();
        await using var fixture = new RazerBleDeviceViewModel.DpiStagesQaFixture();
        var mouse = fixture.Transport;
        mouse.RejectLiveRead = true;
        mouse.Stages = new(3, [new(1, 400, 400, 71), new(2, 800, 800, 71), new(3, 1250, 1300, 71)]);
        await fixture.OpenAsync();
        var vm = fixture.Vm;
        Require(vm.DpiStagesVisibility == Visibility.Visible && vm.CanToggleDpiStages && vm.CanWriteDpi &&
            vm.ActiveDpiStage == 3 && vm.DpiX == 1250 && vm.DpiY == 1300 && mouse.Writes == 0,
            "stage read survives unsupported live read");
        vm.ActiveDpiStage = 2;
        Require(await vm.PrepareDpiStagesAutoApply(default)!() is null && mouse.X == 800 &&
            mouse.Stages.ActiveStage == 2 && fixture.Saved.SynchronizeActiveDpi, "verified table and live command");
        vm.DpiX = 900;
        vm.DpiY = 950;
        Require(await vm.PrepareDpiAutoApply(default)!() is null && mouse.X == 900 && mouse.Y == 950 &&
            mouse.Stages.Stages[1].X == 800 && !fixture.Saved.SynchronizeActiveDpi, "manual live override");
        await vm.LoadDpiStagesAsync();
        Require(vm.DpiX == 900 && mouse.Frames.Count(frame => frame[5] == 0x81) == 1,
            "unchanged stage cannot displace an acknowledged write or repeat unsupported probes");

        var writes = mouse.Writes;
        mouse.Stages = mouse.Stages with { ActiveStage = 1 };
        mouse.X = mouse.Y = 400;
        vm.DpiX = 1750;
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.ActiveDpiStage == 2 && vm.DpiX == 1750, "poll preserves edit");
        vm.DpiX = 900;
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.ActiveDpiStage == 1 && vm.DpiX == 400 && vm.PrepareDpiAutoApply(default) is null &&
            vm.PrepareDpiStagesAutoApply(default) is null && fixture.Saved.ActiveStage == 2, "physical button only refreshes UI");
        await vm.ApplyPersistedProfileAsync(PowerSourceKind.Unknown, MouseDpiReplayKind.Reconnect, default);
        Require(mouse.Writes == writes && vm.ActiveDpiStage == 1, "reconnect does not replay");
        await vm.ApplyPersistedProfileAsync(PowerSourceKind.Unknown, MouseDpiReplayKind.Wake, default);
        Require(mouse.Writes == writes && vm.ActiveDpiStage == 1, "wake keeps a physical stage change");
        await vm.ApplyPersistedProfileAsync(PowerSourceKind.Unknown);
        Require(mouse.Stages.ActiveStage == 2 && mouse.X == 900 && vm.DpiY == 950, "independent XY replay");
        fixture.Saved.SynchronizeActiveDpi = true;
        fixture.Saved.ActiveStage = 3;
        await vm.ApplyPersistedProfileAsync(PowerSourceKind.Unknown);
        Require(mouse.X == 1250 && mouse.Y == 1300 && vm.ActiveDpiStage == 3, "stage beats stale XY");
        var profile = fixture.Document.Devices[vm.ProfileDeviceKey].Viper;
        profile.DpiX = profile.DpiY = null;
        fixture.Saved.SynchronizeActiveDpi = false;
        fixture.Saved.ActiveStage = 2;
        writes = mouse.Writes;
        await vm.ApplyPersistedProfileAsync(PowerSourceKind.Unknown);
        Require(mouse.Writes == writes + 1 && mouse.Stages.ActiveStage == 2 && mouse.X == 1250, "table-only replay");

        mouse.RejectLiveWrite = true;
        vm.ActiveDpiStage = 1;
        Require(await vm.PrepareDpiStagesAutoApply(default)!() is not null && mouse.Stages.ActiveStage == 2 &&
            vm.ActiveDpiStage == 2 && !vm.CanToggleDpiStages && !vm.CanWriteDpi, "unsupported live write restores table");
        writes = mouse.Writes;
        vm.DpiStages[0].X = 450;
        Require(vm.CanEditDpiStages && await vm.PrepareDpiStagesAutoApply(default)!() is null &&
            mouse.Writes == writes + 1 && mouse.Stages.Stages[0].X == 450 && !fixture.Saved.SynchronizeActiveDpi &&
            profile.DpiX is null && profile.DpiY is null, "editing an existing row needs only table write support");
        vm.DpiStages[1].X = 850;
        Require(await vm.PrepareDpiStagesAutoApply(default)!() is null && vm.DpiX == 850 &&
            mouse.Stages.Stages[1].X == 850 && mouse.X == 1250, "an active table edit must refresh the derived value only");
        mouse.ConnectionVersion = null;
        var count = mouse.Frames.Count;
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(mouse.Frames.Count == count && !vm.CanEditDpiStages, "no disconnected polls");
        mouse.ConnectionVersion = 1;
        mouse.RejectLiveRead = mouse.RejectLiveWrite = false;
        mouse.FailNext = "live-read";
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.CanToggleDpiStages && vm.DpiX == 850, "new session retries capability and falls back on transient error");
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.DpiX == 1250 && vm.DpiY == 1300, "live read wins after recovery");
        mouse.OnStageWrite = () => mouse.ConnectionVersion = 2;
        writes = mouse.Writes;
        vm.ActiveDpiStage = 3;
        Require(await vm.PrepareDpiStagesAutoApply(default)!() is not null && mouse.Writes == writes + 1,
            "no follow-up writes or restore on another connection");
        mouse.Stages = mouse.Stages with { ActiveStage = 1 };
        mouse.X = 450; mouse.Y = 400;
        mouse.Slot = 4;
        mouse.Frames.Clear();
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.CanToggleDpiStages && vm.ActiveDpiStage == 1 && vm.DpiX == 450 &&
            mouse.Frames.Any(frame => frame[4] == 0x0B && frame[5] == 0x84 && frame[6] == 4),
            "a stale draft and slot do not survive a connection change");
        profile.ActiveOnboardProfileId = 1;
        await vm.ApplyPersistedProfileAsync(PowerSourceKind.Unknown, MouseDpiReplayKind.Wake, default);
        Require(mouse.Writes == writes + 1 && vm.ActiveDpiStage == 1 && !vm.HasError &&
            mouse.Frames.All(frame => frame[4] != 0x03 || frame[5] == 0x82), "wake does not reselect the saved slot");
    }

    private static async Task VerifyStageReadRecoveryAsync()
    {
        await using var fixture = new RazerBleDeviceViewModel.DpiStagesQaFixture();
        var mouse = fixture.Transport;
        mouse.FailNext = "short-table";
        await fixture.OpenAsync();
        var vm = fixture.Vm;
        Require(vm.DpiX == mouse.X && vm.CanWriteDpi && !vm.CanEditDpiStages && vm.DpiStages.Count == 0,
            "bad table must not block live DPI or synthesize stages");
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.CanEditDpiStages && vm.DpiStages.Count == 1, "retry must restore stage controls");
        mouse.FailNext = "short-table";
        mouse.X = 1250;
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.DpiX == 1250 && vm.DpiStages.Count == 1 && !vm.CanEditDpiStages && vm.DpiStagesStatusText.Length > 0,
            "stale table cannot overwrite the new reading");
        await vm.RefreshDpiStagesIfDueAsync(default, force: true);
        Require(vm.CanEditDpiStages && vm.DpiStagesStatusText.Length == 0 && mouse.Writes == 0, "read-only recovery");

        using var stop = new CancellationTokenSource();
        var original = mouse.Stages;
        mouse.OnStageWrite = stop.Cancel;
        vm.DpiStagesEnabled = true;
        await vm.ApplyDpiStagesAsync(stop.Token);
        Require(mouse.Writes == 2 && mouse.Stages.Stages.SequenceEqual(original.Stages) && mouse.X == 1250 &&
            mouse.Frames.All(frame => frame[5] != 0x01), "cancelled readback restores only the attempted table");
    }

    private static async Task VerifyCompactRepliesAsync()
    {
        using var service = new RazerBleDeviceService(new RazerBleSession(new CompactTransport()),
            "BSK V3 PRO", productId: 0x00AC);
        Require(await service.TryReadEditionAsync(default) == 0, "reserved header on edition read");
        var read = RazerBleProtocol30.CreateGetDpiStages(3);
        byte[] combined = [3, 3, 0, 0, 0, 0, 0, 2, 1, 0, 0];
        Require(new RazerBleResponseBuffer(read).Append(combined)?.SequenceEqual(combined) == true,
            "single notification compact reply");
        var longReply = new byte[43];
        longReply[0] = 3; longReply[1] = 23; longReply[7] = 2; longReply[21] = 3;
        var split = new RazerBleResponseBuffer(read);
        Require(split.Append(longReply[..8]) is null && split.Append(longReply[8..20]) is null &&
            split.Append(longReply[20..40]) is null && split.Append(longReply[40..])?.SequenceEqual(longReply) == true,
            "split long header");
        var truncated = new RazerBleResponseBuffer(read);
        Require(truncated.Append(longReply[..20]) is null && truncated.Append(longReply[20..31]) is null &&
            truncated.Finish() is null, "partial long reply must not become a compact reply at timeout");
        var buttons = await service.GetMappingButtonIdsAsync();
        Require(buttons.Count == 13, "compact button list");
        foreach (var button in buttons)
        {
            var normal = await service.GetButtonAssignmentAsync(button);
            var shifted = await service.GetButtonAssignmentAsync(button, 1);
            Require(normal.Data is [var id] && id == button && shifted.Data is [2, 6], "compact button layers");
        }
        var table = await service.ReadDpiStagesAsync(1);
        Require(table.ActiveStage == 2 && table.Stages.Count == 3 && table.Stages[1].X == 800,
            "split DPI table with a padded final notification");
    }

    private sealed class CompactTransport : IRazerBleTransport
    {
        public Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken token)
        {
            var frame = request.ToArray();
            byte[] data = (frame[4], frame[5]) switch
            {
                (1, 0x86) => [1, 0, 0],
                (8, 0x80) => [1, 2, 3, 4, 5, 0x34, 0x35, 0x60, 14, 15, 0x6A, 9, 10],
                (8, 0x84) => [frame[7], 0, 1, 2, 1, 2, frame[7], 2, 0, 6],
                (11, 0x84) => [2, 3, 1, 144, 1, 144, 1, 0, 0, 2, 32, 3, 32, 3, 0, 0, 3, 64, 6, 64, 6, 0, 0],
                _ => throw new InvalidOperationException("Unexpected BLE command during read.")
            };
            var buffer = new RazerBleResponseBuffer(frame);
            Require(buffer.Append([frame[0], (byte)data.Length, 0, 0, 0, 0, 0, 2]) is null, "header alone");
            if (data.Length > 20)
            {
                Require(buffer.Append(data[..20]) is null && buffer.Finish() is null, "truncated table");
                data = data[20..];
                Array.Resize(ref data, 20);
            }
            return Task.FromResult<byte[]?>(buffer.Append(data) ?? throw new InvalidOperationException("BLE waited for timeout."));
        }

        public void Dispose() { }
    }

    private static void Require(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException("BLE DPI: " + message);
    }

    internal sealed class Transport : IRazerBleTransport
    {
        internal RazerBleDpiStages Stages = new(1, [new(1, 400, 400, 71)]);
        internal int X = 400, Y = 400, Writes;
        internal byte Slot = 1;
        internal bool RejectLiveRead, RejectLiveWrite;
        public long? ConnectionVersion { get; set; } = 0;
        internal string? FailNext;
        internal Action? OnStageWrite;
        internal readonly List<byte[]> Frames = [];

        public Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var frame = request.ToArray();
            Frames.Add(frame);
            byte[] payload = [];
            switch (frame[4], frame[5])
            {
                case (0x03, 0x82):
                    payload = [Slot];
                    break;
                case (0x0B, 0x84):
                    if (Consume("short-table")) { payload = [1, 2]; break; }
                    payload = new byte[2 + Stages.Stages.Count * 7];
                    payload[0] = Stages.ActiveStage; payload[1] = (byte)Stages.Stages.Count;
                    for (var index = 0; index < Stages.Stages.Count; index++)
                    {
                        var stage = Stages.Stages[index];
                        var offset = 2 + index * 7;
                        payload[offset] = stage.Index;
                        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + 1), (ushort)stage.X);
                        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + 3), (ushort)stage.Y);
                        BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset + 5), (ushort)stage.Z);
                    }
                    break;
                case (0x0B, 0x04):
                    Writes++;
                    var onWrite = OnStageWrite;
                    OnStageWrite = null;
                    onWrite?.Invoke();
                    if (Consume("stage-write")) throw new InvalidOperationException("QA stage write failure");
                    if (!Consume("stage-readback"))
                    {
                        var stages = new List<RazerBleDpiStage>();
                        for (var index = 0; index < frame[9]; index++)
                        {
                            var offset = 10 + index * 7;
                            if (frame[offset] != index) throw new InvalidOperationException("QA expected zero-based SET records");
                            stages.Add(new((byte)(index + 1),
                                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(offset + 1)),
                                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(offset + 3)),
                                BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(offset + 5))));
                        }
                        Stages = new(frame[8], stages);
                    }
                    break;
                case (0x0B, 0x81):
                    if (Consume("live-read")) throw new InvalidOperationException("QA temporary read failure");
                    if (RejectLiveRead) break;
                    payload = new byte[6];
                    BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)X);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)Y);
                    break;
                case (0x0B, 0x01):
                    Writes++;
                    if (RejectLiveWrite) break;
                    if (Consume("live-write")) throw new InvalidOperationException("QA live DPI write failure");
                    X = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(8));
                    Y = BinaryPrimitives.ReadUInt16LittleEndian(frame.AsSpan(10));
                    if (Consume("live-readback")) X++;
                    break;
                default: throw new InvalidOperationException($"QA cannot access command {frame[4]:X2}:{frame[5]:X2}");
            }
            var response = new byte[20 + payload.Length];
            response[0] = frame[0]; response[1] = (byte)payload.Length;
            response[4] = frame[4]; response[5] = frame[5]; response[7] = 2;
            if ((frame[5] == 0x81 && RejectLiveRead) || (frame[5] == 1 && RejectLiveWrite)) response[7] = 5;
            payload.CopyTo(response, 20);
            return Task.FromResult<byte[]?>(response);
        }

        private bool Consume(string failure)
        {
            if (FailNext != failure) return false;
            FailNext = null;
            return true;
        }

        public void Dispose() { }
    }
}
#endif
