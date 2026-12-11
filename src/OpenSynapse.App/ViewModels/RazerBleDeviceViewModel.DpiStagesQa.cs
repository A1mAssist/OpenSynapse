#if DEBUG
using System.Buffers.Binary;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    internal static async Task VerifyDpiStageEditsAsync()
    {
        await using var fixture = new DpiStagesQaFixture();
        await fixture.OpenAsync();
        Require(fixture.Transport.Writes == 0, "opening BLE must not write");
        while (fixture.Vm.DpiStages.Count < 5)
        {
            Require(fixture.Vm.AddDpiStage(), "BLE add stage");
            await ApplyAsync();
            Require(fixture.Transport.X == 400 && fixture.Vm.ActiveDpiStage == 1, "BLE add keeps sensitivity");
        }
        Require(!fixture.Vm.AddDpiStage() && !fixture.Vm.CanAddDpiStage, "BLE sixth stage rejected");
        for (var index = 0; index < 5; index++)
        {
            fixture.Vm.DpiStages[index].X = (index + 1) * 400;
            fixture.Vm.DpiStages[index].Y = (index + 1) * 400 + 50;
        }
        fixture.Vm.ActiveDpiStage = 3;
        await ApplyAsync();
        fixture.Vm.RemoveDpiStage(fixture.Vm.DpiStages[0]);
        await ApplyAsync();
        Require(fixture.Vm.ActiveDpiStage == 2 && fixture.Transport.X == 1200, "BLE preceding deletion keeps sensitivity");
        fixture.Vm.RemoveDpiStage(fixture.Vm.DpiStages[^1]);
        await ApplyAsync();
        Require(fixture.Vm.ActiveDpiStage == 2 && fixture.Transport.X == 1200, "BLE later deletion keeps sensitivity");
        fixture.Vm.RemoveDpiStage(fixture.Vm.DpiStages[1]);
        await ApplyAsync();
        Require(fixture.Vm.ActiveDpiStage == 1 && fixture.Transport.X == 800, "BLE active deletion chooses previous");
        fixture.Vm.RemoveDpiStage(fixture.Vm.DpiStages[0]);
        await ApplyAsync();
        Require(fixture.Transport.X == 1600 && !fixture.Vm.RemoveDpiStage(fixture.Vm.DpiStages[0]), "BLE first deletion chooses next, minimum one");
        fixture.Vm.DpiX = 2100; fixture.Vm.DpiY = 2200;
        Require(await fixture.Vm.PrepareDpiAutoApply(default)!() is null && fixture.Saved.Stages.Single().X == 2100, "BLE single stage follows live DPI");
        fixture.Vm.DpiStagesEnabled = true;
        await ApplyAsync();
        Require(fixture.Vm.DpiStages.Count == 2 && fixture.Transport.X == 2100, "BLE remembers multi stages");
        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        await fixture.OpenAsync();
        fixture.Vm.DpiStagesEnabled = true;
        await ApplyAsync();
        Require(fixture.Vm.DpiStages.Count == 2 && fixture.Transport.X == 2100, "BLE remembered stages survive reopening");
        foreach (var failure in new[] { "stage-write", "stage-readback", "live-write", "live-readback", "save" })
        {
            var previous = fixture.Transport.Stages;
            fixture.FailSave = failure == "save";
            fixture.Transport.FailNext = fixture.FailSave ? null : failure;
            fixture.Vm.DpiStagesEnabled = false;
            var retry = fixture.Vm.PrepareDpiStagesAutoApply(default)!;
            Require(await retry() is not null, "BLE failure reported: " + failure);
            Require(fixture.Transport.X == 2100 && fixture.Transport.Stages.Stages.SequenceEqual(previous.Stages) &&
                fixture.Vm.DpiStagesEnabled && fixture.Saved.Stages.Count == 2, "BLE rollback: " + failure);
            fixture.FailSave = false;
            Require(await retry() is null && !fixture.Vm.DpiStagesEnabled, "BLE retry: " + failure);
            fixture.Vm.DpiStagesEnabled = true;
            await ApplyAsync();
        }
        fixture.Vm._service!.MappingProfileId = 5;
        await fixture.Vm.LoadDpiStagesAsync();
        var originalTargetTable = fixture.Transport.Stages;
        fixture.Transport.Frames.Clear();
        fixture.Transport.OnStageWrite = () => fixture.Vm._service!.MappingProfileId = 2;
        fixture.Vm.DpiStagesEnabled = false;
        Require(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is not null, "BLE changed onboard target cancels edit");
        Require(fixture.Transport.Stages.Stages.SequenceEqual(originalTargetTable.Stages) &&
            fixture.Transport.Frames.All(frame => frame[6] == 5) && !fixture.Vm.CanToggleDpiStages,
            "BLE restore remains on the original onboard profile and invalidates stale UI");
        fixture.Vm._service.MappingProfileId = 5;
        await fixture.Vm.LoadDpiStagesAsync();
        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        fixture.Vm.DpiStagesEnabled = true;
        var pending = fixture.Vm.PrepareDpiStagesAutoApply(default)!;
        var writes = fixture.Transport.Writes;
        fixture.Document = ProfileDocument.CreateDefault();
        Require(await pending() is not null && fixture.Transport.Writes == writes, "BLE queued edit must not cross profiles");
        await fixture.OpenAsync();
        fixture.Vm.DpiStagesEnabled = true;
        Require(fixture.Vm.DpiStages.Count == 5, "BLE new profile cannot inherit remembered table");
        fixture.FailSave = fixture.FailRollback = true;
        Require(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is not null && fixture.Vm.DpiRequiresRescan &&
            !fixture.Vm.CanEdit && !fixture.Vm.CanAddDpiStage, "BLE rollback failure requires rescan");
        fixture.FailSave = fixture.FailRollback = false;
        await fixture.Vm.LoadDpiStagesAsync();
        Require(!fixture.Vm.DpiRequiresRescan && fixture.Vm.CanToggleDpiStages, "BLE fresh detection restores control");

        async Task ApplyAsync()
        {
            Require(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is null, "BLE stage apply");
            Require(fixture.Saved.ActiveStage == fixture.Transport.Stages.ActiveStage &&
                fixture.Saved.Stages.Select(stage => (stage.Number, stage.X, stage.Y, stage.Z)).SequenceEqual(
                    fixture.Transport.Stages.Stages.Select(stage => (stage.Index, stage.X, stage.Y, stage.Z))) &&
                fixture.Saved.Stages.Select(stage => (int)stage.Number).SequenceEqual(Enumerable.Range(1, fixture.Saved.Stages.Count)) &&
                fixture.Saved.Stages.All(stage => stage.Z == 71), "BLE saved indices and metadata");
        }

        static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }

    internal sealed class DpiStagesQaFixture : IAsyncDisposable
    {
        internal readonly DpiStagesQaTransport Transport = new();
        internal ProfileDocument Document = ProfileDocument.CreateDefault();
        internal RazerBleDeviceViewModel Vm = null!;
        internal bool FailSave, FailRollback;
        internal ViperDpiStagesProfile Saved => Document.Devices[Vm.ProfileDeviceKey].Viper.DpiStages!;

        internal async Task OpenAsync()
        {
            if (Vm is not null) await Vm.DisposeAsync();
            Vm = new(new RazerBleDevice("qa-ble-dpi", "QA BLE DPI"), getProfile: () => Document, saveProfile: _ =>
            {
                if (FailSave && FailRollback) Transport.FailNext = "stage-write";
                return Task.FromResult(!FailSave);
            });
            Vm.ProfileOperationGate = new();
            Vm._service = new(new RazerBleSession(Transport, retryDelay: TimeSpan.Zero), "QA BLE DPI");
            Vm._service.MappingProfileId = 1;
            await Vm.LoadDpiStagesAsync();
        }

        public ValueTask DisposeAsync() => Vm.DisposeAsync();
    }

    internal sealed class DpiStagesQaTransport : IRazerBleTransport
    {
        internal RazerBleDpiStages Stages = new(1, [new(1, 400, 400, 71)]);
        internal int X = 400, Y = 400, Writes;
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
                case (0x0B, 0x84):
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
                    payload = new byte[6];
                    BinaryPrimitives.WriteUInt16LittleEndian(payload, (ushort)X);
                    BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(2), (ushort)Y);
                    break;
                case (0x0B, 0x01):
                    Writes++;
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
