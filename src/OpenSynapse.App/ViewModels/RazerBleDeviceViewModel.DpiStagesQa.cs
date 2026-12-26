#if DEBUG
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    internal static async Task VerifyDpiStageEditsAsync()
    {
        await RazerBleDpiQa.VerifyAsync();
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
        internal readonly RazerBleDpiQa.Transport Transport = new();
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
}
#endif
