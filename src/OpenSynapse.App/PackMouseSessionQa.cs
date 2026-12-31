#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App;

internal static class PackMouseSessionQa
{
    internal static async Task RunAsync()
    {
        var pack = DevicePackImportQa.ReadSixStage();
        var a = new FixtureMouse("A");
        var b = new FixtureMouse("B");
        PackMouseSession Open(string name, IPackMouseReader reader, long generation) =>
            new(pack, FixtureMouse.Endpoint(pack.Name, name) with { Open = () => reader }, generation, _ => { });
        using var first = Open("A", a, 1);
        using var second = Open("B", b, 2);
        await first.RefreshAsync();
        await second.RefreshAsync();
        var target = (await new FixtureMouse("A").ReadAsync(default)).Stages!;
        await CheckIndependentDpiAsync(pack, target);
        using (var navigation = new CancellationTokenSource())
        {
            var reader = new DelayedMouse();
            using var session = Open("A", reader, 13);
            await session.RefreshAsync();
            var confirmed = session.State;
            reader.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var poll = session.RefreshAsync(navigation.Token);
            navigation.Cancel();
            await session.RefreshAsync();
            if (reader.Reads != 2) throw new InvalidOperationException("Overlapping reads after leaving device page");
            reader.Pending.SetResult(second.State);
            await poll;
            if (session.Closed || session.Uncertain || session.State != confirmed || session.Error is not null)
                throw new InvalidOperationException("Navigation retired a healthy mouse or published a late read");
            await session.RefreshAsync();
            if (session.State != second.State || reader.Reads != 3) throw new InvalidOperationException("Polling did not resume");
        }
        var samples = new DelayedMouse();
        var levels = pack with { Capabilities = pack.Capabilities with { BatteryUnit = PackBatteryUnit.Level } };
        using var battery = new PackMouseSession(levels, FixtureMouse.Endpoint(pack.Name, "L") with { Open = () => samples }, 10, _ => { });
        samples.Pending = new();
        samples.Pending.SetResult(new(42, true, target, 500, ChargeLevel: PackChargeLevel.Low));
        await battery.RefreshAsync();
        if (battery.State is not { BatteryPercent: null, ChargeLevel: PackChargeLevel.Low, Charging: true } || battery.Error is not null)
            throw new InvalidOperationException("Level turned into a percent");
        samples.Pending = new();
        samples.Pending.SetResult(new(73, false, target, 500, ChargeLevel: (PackChargeLevel)99));
        await battery.RefreshAsync();
        if (battery.State.HasBatteryReading || battery.Error != "PackReadFailed" || battery.State.Stages != target || battery.Uncertain)
            throw new InvalidOperationException("Invalid charge level leaked or broke other capabilities");
        var empty = new DelayedMouse { Pending = new() };
        empty.Pending.SetResult(new(0, false, target, 500, ChargeLevel: PackChargeLevel.Full));
        using var zero = Open("Z", empty, 11);
        await zero.RefreshAsync();
        if (zero.State is not { BatteryPercent: 0, ChargeLevel: null } || zero.Error is not null)
            throw new InvalidOperationException("A real zero percent became unknown or full");
        using var readOnly = new PackMouseSession(pack with { Capabilities = pack.Capabilities with { StageSwitch = PackStageSwitch.None, PollingRates = [] } },
            FixtureMouse.Endpoint(pack.Name, "A"), 0, _ => { });
        await readOnly.RefreshAsync();
        if (readOnly.Writable || PackMouseProfileApplier.SupportsReplay(readOnly) ||
            (await readOnly.ApplyAsync(target, null, "qa", () => true, default)).Status != ProfileSettingApplyStatus.Failed ||
            !readOnly.Fixture!.Trace.SequenceEqual(["read:3:500"])) throw new InvalidOperationException("Read-only fixture was writable");
        Task<ProfileSettingApplyResult> Select(PackMouseSession session, byte row)
        {
            return session.ApplyAsync(target with { ActiveStage = row }, null, "qa", () => true, default);
        }
        if (first.State.BatteryPercent != 73 || first.State.Stages?.ActiveStage != 3 ||
            !(await Select(first, 4)).Changed || !(await Select(first, 6)).Changed || (await Select(first, 6)).Changed ||
            (await Select(first, 7)).Status != ProfileSettingApplyStatus.Failed ||
            (await first.ApplyAsync(null, 8000, "qa", () => true, default)).Status != ProfileSettingApplyStatus.Failed ||
            !a.Trace.SequenceEqual(["read:3:500", "table:4", "read:4:500", "table:6", "read:6:500"]) ||
            !b.Trace.SequenceEqual(["read:2:500"])) throw new InvalidOperationException("Unexpected six-stage I/O");
        var invalid = target with { ActiveStage = 2, Stages = target.Stages.SetItem(1, new(2, 800, 801)) };
        if ((await first.ApplyAsync(invalid, null, "qa", () => true, default)).Status != ProfileSettingApplyStatus.Failed || a.Trace.Count != 5)
            throw new InvalidOperationException("Step or independent axis accepted");

        var slow = new DelayedMouse();
        using var old = Open("A", slow, 3);
        await old.RefreshAsync();
        var oldWrite = Select(old, 6);
        var queued = old.ApplyAsync(null, 250, "qa", () => true, default);
        await old.RefreshAsync();
        old.Dispose();
        using var replacement = Open("A", new FixtureMouse("A"), 4);
        await replacement.RefreshAsync();
        if (slow.Closed || (await oldWrite).Status != ProfileSettingApplyStatus.Failed ||
            (await queued).Status != ProfileSettingApplyStatus.Failed)
            throw new InvalidOperationException("Retired handle was reused or released early");
        slow.Finish.SetResult();
        await old.Drained;
        if (!slow.Closed || slow.Reads != 1 || slow.Writes != 1 || replacement.State.Stages?.ActiveStage != 3 ||
            old.State.Stages?.ActiveStage != 3 || b.Trace.Count != 1)
            throw new InvalidOperationException("Late request changed another generation");

        var physical = new DelayedMouse();
        var document = ProfileDocument.CreateDefault();
        using var editing = new PackMouseEditor(Open("A", physical, 7), new(), () => document, _ => document.ActiveProfileName,
            () => default, _ => throw new InvalidOperationException("A read tried to save"));
        using var view = new PackMouseViewModel(editing);
        await editing.RefreshAsync();
        physical.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var reading = editing.RefreshAsync();
        view.DpiStages[0].X = 450;
        physical.Pending.SetResult(await new FixtureMouse("B").ReadAsync(default)); // Physical selection is now 2.
        await reading;
        if (!view.IsEditing || view.DpiStages[0].X != 450 || !view.DpiStages[2].IsActive || editing.State.Stages?.ActiveStage != 2)
            throw new InvalidOperationException("Late physical stage read replaced a draft");
        view.DiscardDraft();
        if (!view.DpiStages[1].IsActive || view.DpiStages[0].X != 400 || physical.Writes != 0 || document.Devices.Count != 0)
            throw new InvalidOperationException("Discard did not reveal the physical stage without a write");
        physical.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateRead = editing.RefreshAsync();
        editing.Dispose();
        await lateRead;
        physical.Pending.SetResult(await new FixtureMouse("A").ReadAsync(default));
        await editing.Session.Drained;
        if (!physical.Closed || editing.State.Stages?.ActiveStage != 2) throw new InvalidOperationException("Retired read was published");

        var mismatch = new DelayedMouse();
        mismatch.Finish.SetResult();
        using var stale = Open("A", mismatch, 5);
        await stale.RefreshAsync();
        if ((await Select(stale, 6)).Status != ProfileSettingApplyStatus.Failed || stale.State.Stages?.ActiveStage != 3)
            throw new InvalidOperationException("Acknowledged write without matching readback accepted");
        mismatch.Fail = true;
        if ((await Select(stale, 6)).Status != ProfileSettingApplyStatus.Failed ||
            (await Select(stale, 6)).Status != ProfileSettingApplyStatus.Failed || mismatch.Writes != 2)
            throw new InvalidOperationException("Uncertain write was retried without a fresh read");

        foreach (var (error, reason) in new (Exception, string)[]
        {
            (new InvalidDataException("profile.slot"), "PackWrongSlot"),
            (new InvalidDataException("firmware.version"), "PackUnsupportedDevice"),
            (new UnauthorizedAccessException("private-hid-path"), "PackAccessDenied"),
            (new TimeoutException(), "PackReadTimeout"),
        })
        {
            var faulty = new DelayedMouse();
            var log = new List<string>();
            using var failed = new PackMouseSession(pack, FixtureMouse.Endpoint(pack.Name, "A") with { Open = () => faulty }, 6, log.Add);
            await failed.RefreshAsync();
            faulty.ReadError = error;
            await failed.RefreshAsync();
            if (failed.Error != reason || !failed.Uncertain || string.IsNullOrWhiteSpace(AppStrings.TryGet(reason)) ||
                log.Any(line => line.Contains("private-hid-path")) || !log.Any(line => line.Contains(reason)) ||
                (await Select(failed, 6)).Status != ProfileSettingApplyStatus.Failed || faulty.Writes != 0)
                throw new InvalidOperationException("Missing read failure boundary: " + reason);
            if (reason != "PackWrongSlot") continue;
            if (failed.State.Stages is not null) throw new InvalidOperationException("Showing the previous onboard slot");
            faulty.ReadError = null;
            await failed.RefreshAsync();
            if (failed.Error is not null || failed.State.Stages?.ActiveStage != 3) throw new InvalidOperationException("Slot did not recover");
        }
    }

    private static async Task CheckIndependentDpiAsync(DevicePack pack, PackStageTable table)
    {
        var source = new DelayedMouse();
        var document = ProfileDocument.CreateDefault();
        var mixed = pack with { Capabilities = pack.Capabilities with { CurrentDpi = LiveDpiMouse.Limits } };
        var session = new PackMouseSession(mixed, FixtureMouse.Endpoint(pack.Name, "C") with { Open = () => source }, 12, _ => { });
        using var editor = new PackMouseEditor(session, new(), () => document, _ => document.ActiveProfileName,
            () => default, _ => throw new InvalidOperationException("Saved a DPI read"));
        using var view = new PackMouseViewModel(editor);
        source.Pending = new();
        source.Pending.SetResult(new(0, false, table, 500, (1600, 1200)));
        await editor.RefreshAsync();
        if (session.Error is not null || !view.SummaryText.Contains("1600 × 1200") || !view.SummaryText.Contains("1250 × 1250") ||
            !view.DpiStages[2].IsActive) throw new InvalidOperationException("Live DPI changed the selected row");
        source.Pending = new();
        source.Pending.SetResult(new(0, false, table, 500, (1600, 1201)));
        await editor.RefreshAsync();
        if (session.State.CurrentDpi is not null || session.Error != "PackReadFailed" || !view.SummaryText.Contains("1250 × 1250") ||
            view.SummaryText.Contains("1600") || source.Writes != 0 || document.Devices.Count != 0)
            throw new InvalidOperationException("Invalid axis merged with stage data or caused writes");
    }

    private sealed class DelayedMouse : IPackTableWriter, IPackPollingWriter
    {
        internal readonly TaskCompletionSource Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Reads, Writes;
        internal Exception? ReadError;
        internal TaskCompletionSource<PackMouseState>? Pending;
        internal bool Closed, Fail;
        public Task<PackMouseState> ReadAsync(CancellationToken token)
        {
            Reads++;
            if (ReadError is not null) throw ReadError;
            return Pending?.Task ?? new FixtureMouse("A").ReadAsync(token);
        }
        public Task WriteTableAsync(PackStageTable table, CancellationToken token)
        {
            Writes++;
            return Fail ? throw new IOException() : Finish.Task;
        }
        public Task WritePollingAsync(int hz, CancellationToken token) => throw new InvalidOperationException("Queued write escaped");
        public void Dispose() => Closed = true;
    }
}
#endif
