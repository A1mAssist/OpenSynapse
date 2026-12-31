#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Cap = OpenSynapse.Windows.Devices.RazerHidBackendCapability;

namespace OpenSynapse.App.Views;

internal sealed class DpiStagesQaFixture(ushort pid, LocalDiagnosticLog? log = null)
{
    internal readonly DpiStagesQaTransport Transport = new();
    private readonly ProfileStore _store = new(AppDataPaths.Combine($"dpi-qa-{Guid.NewGuid():N}.json"));
    internal ProfileDocument Document = ProfileDocument.CreateDefault();
    internal RazerHidDeviceViewModel Vm = null!;
    internal bool FailSave;
    internal bool FailRollback;
    internal bool FailLiveRollback;
    internal ViperDpiStagesProfile Saved => Document.Profiles[Document.ActiveProfileName].Devices.Values.Single().Viper.DpiStages!;

    internal async Task OpenAsync(IReadOnlySet<RazerHidBackendCapability>? capabilities = null)
    {
        if (Vm is not null) await Vm.DisposeAsync();
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, Transport, log);
        var connection = new RazerHidDeviceConnection(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, pid)!,
            "qa-only", "dpi-qa", RazerHidEndpointState.Resolved,
            capabilities ?? new HashSet<RazerHidBackendCapability> { RazerHidBackendCapability.DpiRead, RazerHidBackendCapability.DpiWrite,
                RazerHidBackendCapability.DpiStagesRead, RazerHidBackendCapability.DpiStagesWrite },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        Vm = new RazerHidDeviceViewModel(service, connection,
            getActiveProfile: () => Document.Profiles[Document.ActiveProfileName], getProfileDocument: () => Document,
            saveProfileAsync: async token =>
            {
                if (FailSave)
                {
                    if (FailRollback) Transport.FailNext = "stage-write";
                    if (FailLiveRollback) Transport.FailNext = "live-write";
                    return false;
                }
                await _store.SaveAsync(Document, token);
                return true;
            });
        await Vm.LoadBasicStateAsync();
        await Vm.LoadDpiStagesAsync();
        if (capabilities is null && !Vm.CanToggleDpiStages) throw new InvalidOperationException("DPI toggle unavailable: " + Vm.ErrorText);
    }

    internal async Task ReloadAsync(IReadOnlySet<RazerHidBackendCapability>? capabilities = null)
    {
        Document = await _store.LoadAsync();
        await OpenAsync(capabilities);
    }

    internal static HashSet<Cap> StageOnlyCapabilities() =>
        [Cap.DpiWrite, Cap.DpiStagesRead, Cap.DpiStagesWrite];

    internal static DpiStagesQaFixture CreateStageOnlyFixture()
    {
        var fixture = new DpiStagesQaFixture(0x00E6);
        var hid = fixture.Transport;
        hid.Stages = new(3, [new(1, 400, 400), new(2, 800, 800), new(3, 1250, 1250), new(4, 3200, 3200), new(5, 6400, 6400)]);
        hid.X = hid.Y = hid.Stages.Active.X;
        return fixture;
    }

    internal static async Task VerifyStageOnlyReadAsync()
    {
        var fixture = CreateStageOnlyFixture();
        var hid = fixture.Transport;
        var capabilities = StageOnlyCapabilities();
        await fixture.OpenAsync(capabilities);
        var vm = fixture.Vm;
        Check(vm.DpiX == 1250 && vm.DpiY == 1250 && vm.ActiveDpiStage == 3 && vm.CanToggleDpiStages &&
            vm.DpiStages.All(row => row.IsSelectable) && vm.PrepareDpiAutoApply(default) is null && hid.Writes == 0,
            "stage-derived sensitivity must be usable without a legacy read: " + vm.ErrorText);
        for (byte number = 1; number <= 5; number++)
        {
            await vm.SwitchDpiStageAsync(number);
            Check(hid.Stages.ActiveStage == number && vm.ActiveDpiStage == number && fixture.Saved.ActiveStage == number &&
                hid.X == vm.DpiX && hid.X == hid.Stages.Stages[number - 1].X, "active stage write " + number + ": " + vm.ErrorText);
        }
        var table = hid.Stages;
        (vm.DpiX, vm.DpiY) = (1350, 1450);
        Check(await vm.PrepareDpiAutoApply(default)!() is null && hid.X == 1350 && hid.Y == 1450 &&
            !fixture.Saved.SynchronizeActiveDpi && hid.Stages == table, "independent write must not change the stage table");
        await vm.LoadDpiStagesAsync();
        Check(vm.DpiX == 1350 && vm.DpiY == 1450 && hid.LiveReads == 0, "unchanged stages overrode independent DPI");
        hid.FailNext = "live-write";
        await vm.SwitchDpiStageAsync(2);
        Check(vm.ActiveDpiStage == 5 && hid.Stages.ActiveStage == 5 && hid.X == 1350 && vm.ErrorText.Length > 0,
            "partial write must restore the table and the separate live DPI");
        fixture.FailSave = fixture.FailLiveRollback = true;
        vm.DpiX = 1550;
        Check(await vm.PrepareDpiAutoApply(default)!() is not null && vm.RequiresRescan && vm.DpiX == 0 &&
            vm.Connection.GetAcknowledgedDpi(1) is null, "failed live rollback left a stale acknowledgement or value");
        capabilities.Remove(Cap.DpiWrite);
        await fixture.OpenAsync(capabilities);
        Check(fixture.Vm.DpiStages.All(row => row.IsEditable && !row.IsSelectable) && !fixture.Vm.CanWriteDpi,
            "stage editing alone must not enable an unproven switch command");
        Check(!((IMouseDpiStageEditor)fixture.Vm).SelectDpiStage(fixture.Vm.DpiStages[0]), "shared editor bypassed HID switch guard");
        await fixture.Vm.DisposeAsync();
    }

    internal static async Task VerifyPhysicalDpiAsync()
    {
        var fixture = new DpiStagesQaFixture(0x00E5);
        var hid = fixture.Transport;
        hid.Stages = new(1, [new(1, 400, 400), new(2, 400, 400), new(3, 1250, 1250)]);
        await fixture.OpenAsync(StageOnlyCapabilities());
        var vm = fixture.Vm;
        hid.Stages = hid.Stages with { ActiveStage = 2 };
        var startReads = hid.StageReads;
        await vm.RefreshDpiStageAsync(force: true, visible: () => hid.StageReads == startReads);
        Check(hid.StageReads == startReads + 1 && vm.ActiveDpiStage == 1, "late DPI reply changed an inactive page");
        await vm.RefreshDpiStageAsync(force: true);
        Check(vm.ActiveDpiStage == 2 && vm.DpiX == 400 && vm.DpiStages[1].IsActive, "equal DPI does not identify a stage");
        var reads = hid.StageReads;
        await vm.RefreshDpiStageAsync();
        await vm.RefreshDpiStageAsync(force: true, visible: () => false);
        vm.DpiStages[1].X = 900;
        hid.Stages = hid.Stages with { ActiveStage = 3 };
        await vm.RefreshDpiStageAsync(force: true);
        Check(hid.StageReads == reads && vm.DpiStages[1].X == 900, "polling ignored throttle, visibility or draft");
        vm.DpiStages[1].X = 400;
        await vm.RefreshDpiStageAsync(force: true);
        Check(vm.DpiX == 1250 && vm.DpiY == 1250 && vm.ActiveDpiStage == 3 && vm.PrepareDpiStagesAutoApply(default) is null &&
            vm.PrepareDpiAutoApply(default) is null && hid.LiveReads == 0 && hid.Writes == 0, "hardware changed without user write");
        await vm.DisposeAsync();

        fixture = new DpiStagesQaFixture(0x00A6);
        hid = fixture.Transport;
        hid.Stages = new(1, [new(1, 400, 400), new(2, 800, 800)]);
        hid.X = hid.Y = 600;
        await fixture.OpenAsync();
        Check(fixture.Vm.DpiX == 600, "live DPI takes priority over the active stage");
        hid.Stages = hid.Stages with { ActiveStage = 2 };
        hid.X = hid.Y = 950;
        await fixture.Vm.RefreshDpiStageAsync(force: true);
        Check(fixture.Vm.ActiveDpiStage == 2 && fixture.Vm.DpiX == 950 && hid.Writes == 0, "live DPI changed separately");
        await fixture.Vm.DisposeAsync();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void VerifyCatalogEvidence()
    {
        static IReadOnlySet<Cap> For(ushort id) => RazerHidDeviceService.GetCapabilities(
            RazerHidDeviceCatalog.BuiltIn.Find(0x1532, id)!);
        var host = For(0x0F59);
        Check(host.Contains(Cap.HostButtonMapping) && !host.Contains(Cap.MappingRead) && !host.Contains(Cap.MappingWrite),
            "host-only mapping must not publish a firmware table");
        var keyboard = For(0x02B0);
        Check(keyboard.Contains(Cap.ModTapWrite) && keyboard.Contains(Cap.GameModeWrite) &&
            !keyboard.Contains(Cap.TimeToDimWrite), "keyboard controls must ignore inherited misc builders");
        var mouse = For(0x00E2);
        Check(mouse.Contains(Cap.BatteryRead) && !mouse.Contains(Cap.LkScrollWheelModeWrite) &&
            !mouse.Contains(Cap.SmartReelWrite), "profile-addressed scroll must wait for a successful probe");
    }

    internal static async Task<string> VerifyCatalogAsync()
    {
        await VerifyDiagnosticsAsync();
        VerifyCatalogEvidence();
        var withoutLiveRead = new List<string>();
        var withLiveRead = 0;
        var readOnly = 0;
        var legacy = 0;
        var liveOnly = 0;
        var unavailable = 0;
        foreach (var mouse in RazerHidDeviceCatalog.BuiltIn.Devices.Where(d => d.Category == DeviceCategory.Mouse))
        {
            var caps = RazerHidDeviceService.GetCapabilities(mouse).Where(c =>
                c is Cap.DpiRead or Cap.DpiWrite or Cap.DpiStagesRead or Cap.DpiStagesWrite).ToHashSet();
            var pid = mouse.ProductId;
            var readsLive = caps.Contains(Cap.DpiRead);
            var fixture = new DpiStagesQaFixture(pid);
            var hid = fixture.Transport;
            if (!caps.Contains(Cap.DpiStagesRead))
            {
                await fixture.OpenAsync(caps);
                await using var single = fixture.Vm;
                var byteRead = mouse.Transactions.ContainsKey("razer_chroma_misc_get_dpi_xy_byte");
                var expected = !readsLive ? 0 : !byteRead ? hid.X : mouse.UsesP1DpiScale ? 950 : 900;
                if ((single.DpiX, single.DpiY) != (expected, expected) || single.CanToggleDpiStages ||
                    single.CanWriteDpi != caps.Contains(Cap.DpiWrite) || hid.StageReads != 0 || hid.Writes != 0 ||
                    readsLive != (hid.LiveReads > 0) || single.PrepareDpiAutoApply(default) is not null)
                    throw new InvalidOperationException($"Non-stage DPI load {pid:X4}: {single.DpiText} {single.ErrorText}");
                if (!readsLive) unavailable++;
                else if (byteRead) legacy++;
                else
                {
                    liveOnly++;
                    single.DpiX = single.DpiY = 1200;
                    var apply = single.PrepareDpiAutoApply(default);
                    if (single.CanWriteDpi ? apply is null || await apply() is not null || hid.Writes != 1 ||
                        (hid.X, hid.Y) != (1200, 1200) || hid.StageReads != 0 : apply is not null)
                        throw new InvalidOperationException($"Independent DPI edit {pid:X4}: {single.ErrorText}");
                }
                continue;
            }
            hid.Stages = new(3, [new(1, 400, 400), new(2, 800, 800), new(3, 1250, 1250)]);
            hid.X = hid.Y = 1600;
            await fixture.OpenAsync(caps);
            await using var vm = fixture.Vm;
            var canEdit = caps.Contains(Cap.DpiStagesWrite);
            var canSwitch = canEdit && caps.Contains(Cap.DpiWrite);
            if (vm.ActiveDpiStage != 3 || vm.DpiX != (readsLive ? 1600 : 1250) || vm.DpiY != vm.DpiX ||
                vm.CanWriteDpiStages != canEdit || vm.CanToggleDpiStages != canSwitch || hid.Writes != 0 ||
                vm.DpiStages.Any(row => row.IsSelectable != canSwitch || row.IsEditable != canEdit))
                throw new InvalidOperationException($"Catalog DPI load {pid:X4}: {vm.DpiText} {vm.ErrorText}");
            await vm.SwitchDpiStageAsync(2);
            if (canSwitch ? hid.Writes != 2 || hid.Stages.ActiveStage != 2 || (hid.X, hid.Y) != (800, 800) ||
                vm.ActiveDpiStage != 2 || vm.DpiX != 800 || hid.StageReads < 2 : hid.Writes != 0 || vm.ActiveDpiStage != 3)
                throw new InvalidOperationException($"Catalog DPI switch {pid:X4}: {vm.ErrorText}");
            if (!readsLive && hid.LiveReads != 0) throw new InvalidOperationException($"Unexpected legacy DPI read {pid:X4}");
            if (!canSwitch) readOnly++;
            else if (readsLive) withLiveRead++;
            else withoutLiveRead.Add(pid.ToString("X4"));
        }
        if (withLiveRead == 0 || withoutLiveRead.Count == 0) throw new InvalidOperationException("Missing DPI catalog family");
        return $"stage + live read={withLiveRead}, no live read={withoutLiveRead.Count} [{string.Join(",", withoutLiveRead)}], " +
            $"switch unavailable={readOnly}, byte read={legacy}, live only={liveOnly}, no DPI read={unavailable}";
    }

    private static async Task VerifyDiagnosticsAsync()
    {
        var log = new LocalDiagnosticLog(AppDataPaths.Combine("dpi-qa.log"), minimumLevel: DiagnosticLogLevel.Info);
        var fixture = new DpiStagesQaFixture(0x00E6, log);
        var hid = fixture.Transport;
        hid.Stages = new(2, [new(1, 400, 400), new(2, 1250, 1250)]);
        var caps = new HashSet<Cap> { Cap.DpiStagesRead, Cap.DpiStagesWrite, Cap.DpiWrite, Cap.DeviceModeRead };
        await fixture.OpenAsync(caps);
        var vm = fixture.Vm;
        await vm.RefreshDpiStageAsync(force: true);
        await vm.LoadDpiStagesAsync();
        hid.Mode = RazerHidStandardProtocol.DriverDeviceMode;
        await vm.LoadBasicStateAsync();
        hid.Stages = hid.Stages with { ActiveStage = 1 };
        await vm.RefreshDpiStageAsync(force: true);
        await vm.RefreshDpiStageAsync(force: true);
        await vm.SwitchDpiStageAsync(2);
        hid.FailNext = "stage-readback";
        await vm.SwitchDpiStageAsync(1);
        var lines = log.SnapshotRecentLines().Where(s => s.Contains("[dpi]") && !s.Contains("source=read ")).ToArray();
        if (lines.Length != 5 || !lines[0].Contains("source=connect slot=1 active=2 stages=2 x=1250 y=1250") ||
            !lines[1].Contains("driverMode=True") || !lines[2].Contains("source=hardware slot=1 active=1") ||
            !lines[3].Contains("table=verified live=acknowledged") || !lines[4].Contains("failed=") ||
            lines.Any(s => !s.Contains("pid=00E6 connection=receiver instance=dpi-qa")))
            throw new InvalidOperationException("DPI diagnostic transitions: " + string.Join("; ", lines));

        caps.Remove(Cap.DpiWrite);
        await fixture.OpenAsync(caps);
        await using var tableOnly = fixture.Vm;
        tableOnly.DpiStages[1].X = 1500;
        if (await tableOnly.PrepareDpiStagesAutoApply(default)!() is not null || tableOnly.DpiX != 1500 ||
            fixture.Saved.SynchronizeActiveDpi || fixture.Document.Devices.Values.Single().Viper.DpiX is not null)
            throw new InvalidOperationException("A table-only edit retained a stale synchronized DPI");
    }
}

internal sealed class DpiStagesQaTransport : IRazerFeatureTransport
{
    internal RazerHidDpiStages Stages = new(1, [new(1, 400, 400, 71)]);
    internal int X = 400, Y = 400, Writes, LiveReads, StageReads, Requests;
    internal byte Mode;
    internal string? FailNext;
    public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass,
        byte commandId, ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch = false) => throw new InvalidOperationException("QA cannot access hardware.");

    public Task<byte[]> QueryPreparedAsync(string devicePath, ReadOnlyMemory<byte> request, TimeSpan deviceWait,
        CancellationToken cancellationToken, bool allowRemainingPacketsMismatch = false)
    {
        Requests++;
        var response = request.ToArray();
        var args = response.AsSpan(RazerFeatureReport.ArgumentsOffset);
        if (response[7] == 0 && response[8] == 0x82) "QA-MOUSE-A"u8.CopyTo(args);
        else if (response[7] == 0 && response[8] == 0x84) args[0] = Mode;
        else if (response[7] == 0x05 && response[8] == 0x84) args[0] = 1;
        else if (response[7] == 0x04)
        {
            switch (response[8])
            {
                case 0x81:
                    LiveReads++;
                    args[0] = args[1] = 34;
                    break;
                case 0x06:
                    Writes++;
                    if (Consume("stage-write")) throw new RazerDeviceTimeoutException("QA stage timeout", retryableBusy: false);
                    if (!Consume("stage-readback"))
                    {
                        var rows = new RazerHidDpiStage[args[2]];
                        for (var i = 0; i < rows.Length; i++)
                        {
                            var offset = 3 + i * 7;
                            if (args[offset] != i) throw new InvalidOperationException("expected zero-based wire indices");
                            rows[i] = new((byte)(i + 1), (args[offset + 1] << 8) | args[offset + 2],
                                (args[offset + 3] << 8) | args[offset + 4], (args[offset + 5] << 8) | args[offset + 6]);
                        }
                        Stages = new(args[1], rows);
                    }
                    break;
                case 0x86:
                    StageReads++;
                    args[1] = Stages.ActiveStage;
                    args[2] = (byte)Stages.Stages.Count;
                    for (var i = 0; i < Stages.Stages.Count; i++)
                    {
                        var stage = Stages.Stages[i];
                        var offset = 3 + i * 7;
                        args[offset] = stage.Number;
                        Put(args, offset + 1, stage.X); Put(args, offset + 3, stage.Y); Put(args, offset + 5, stage.Z);
                    }
                    break;
                case 0x05:
                    Writes++;
                    if (Consume("live-write-unsupported")) throw new NotSupportedException("QA DPI write unavailable");
                    if (Consume("live-write")) throw new RazerDeviceTimeoutException("QA live DPI timeout", retryableBusy: false);
                    X = (args[1] << 8) | args[2]; Y = (args[3] << 8) | args[4];
                    if (Consume("live-readback")) X += 50;
                    break;
                case 0x85:
                    LiveReads++;
                    Put(args, 1, X); Put(args, 3, Y);
                    break;
                default: throw new InvalidOperationException($"Unexpected QA DPI command {response[8]:X2}");
            }
        }
        else throw new InvalidOperationException($"Unexpected QA command {response[7]:X2}:{response[8]:X2}");
        response[1] = 0x02;
        response[89] = RazerFeatureReport.CalculateCrc(response);
        return Task.FromResult(response);
    }

    private bool Consume(string failure)
    {
        if (FailNext != failure) return false;
        FailNext = null;
        return true;
    }

    private static void Put(Span<byte> data, int offset, int value)
    {
        data[offset] = (byte)(value >> 8); data[offset + 1] = (byte)value;
    }
}
#endif
