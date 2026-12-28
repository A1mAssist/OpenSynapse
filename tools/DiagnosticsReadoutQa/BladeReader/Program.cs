using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

var io = new SimulatedBlade();
var reader = new RazerDeviceTelemetryReader(io);
DeviceDescriptor[] blade = [new("blade", "Blade", 0x1532, 0x02E0, DeviceAccessState.Available,
    DeviceCapabilityState.PendingValidation, 91, 1, 2, DeviceProtocolFamilies.Blade2023, DeviceCategory.Laptop, "A")];
var rows = new DiagnosticReadouts();
var status = new DeviceQueryStatus();
var full = await reader.ReadAsync(blade);
status.TelemetryReadCompleted(full.Errors, fullRead: true);
rows.Capture(blade, full);
Check(full is { BladeChargeLimitPercent: 80, BladeKeyboardEffect: BladeLighting2023Effect.Static,
    BladeAdapterPower.ActualWatts: 310, BladeCurrentFanCpuRpm: 2700, BladeCurrentFanGpuRpm: 2800 } &&
    status.FailureCount == 0, string.Join("; ", full.Errors));

async Task<bool> Poll(bool lighting = true)
{
    io.Reports.Clear();
    var live = await reader.ReadLiveAsync(blade, default, lighting, readBladeSettings: true);
    status.TelemetryReadCompleted(live.Errors, fullRead: false);
    return rows.ApplyLive(live, status);
}

io.Transient = true;
await Poll();
Check(status.FailureCount == 2 && rows.Current?.BladeChargeLimitPercent == 80, "transient faults hidden");
io.Transient = false;
await Poll(false);
Check(!io.Reports.Contains(0x0F82) && !io.Reports.Contains(0x0383) && io.Reports.Contains(0x0792), "lighting suspension");
await Poll();
Check(status.FailureCount == 0 && io.Reports.Contains(0x0F82) && io.Reports.Contains(0x0792), "transient fault latched");

io.Refused = [0x0792, 0x0F82];
Check(await Poll() && status.FailureCount == 0 && !status.ShouldRetryFullRead(30_000), "refusal counted as a failure");
var rejected = rows.Capture(blade, full);
var declared = rejected.DeclaredCapabilities!["blade"];
var summary = DeviceCapabilitySummaryCalculator.Calculate(blade[0], rejected, declared);
Check(rejected is { BladeChargeLimitPercent: null, BladeKeyboardEffect: null } &&
    !declared.Contains(CapabilityIds.ChargeLimitGet) && !declared.Contains(CapabilityIds.KeyboardEffectGet) &&
    summary.Supported == full.CapabilitySummaries!["blade"].Supported - 2 && summary.Available == summary.Supported &&
    full.BladeChargeLimitPercent == 80 && full.DeclaredCapabilities!["blade"].Contains(CapabilityIds.ChargeLimitGet),
    "stale diagnostics or mutated profile input");
var retained = RazerDeviceTelemetryMerge.KeepLastBladeValues(rejected with { BladeHidContended = true }, full);
Check(retained is { BladeChargeLimitPercent: null, BladeKeyboardEffect: null }, "contention restored rejected values");
Check(!await Poll() && !io.Reports.Contains(0x0792) && !io.Reports.Contains(0x0F82) &&
    io.Reports.Count(key => key == 0x0D87) == 2, "repeated refused report or stopped healthy controls");
io.Reports.Clear();
try { await reader.SetBladeChargeLimitAsync(blade, 70); throw new Exception("stale limit admission"); }
catch (InvalidOperationException) when (io.Reports.Count == 0) { }
try { await reader.SetBlade2023KeyboardEffectAsync(blade, BladeLighting2023Effect.Wave); throw new Exception("stale effect admission"); }
catch (InvalidOperationException) when (io.Reports.Count == 0) { }
Console.WriteLine("PASS 02E0: retry timeout/0x03, suspend lighting, remove 0792/0F82, revoke writes, retain healthy polls");

io.Refused = [0x0383, 0x0D87, 0x078F, 0x078C, 0x0088, 0x0D81];
io.RefuseCpuFan = true;
await Poll();
Check(rows.Current is { BladeKeyboardBrightness: null, BladeOneTimeFullChargeEnabled: null,
    BladeCpuBoostMode: null, BladeGpuBoostMode: null, BladeAdapterPower: null, BladeCurrentFanGpuRpm: 2800,
    BladeCpuTachometerUnsupported: true, BladeGpuTachometerUnsupported: false }, "shared settings or tachometer selectors");
await Poll();
Check(io.Reports.SequenceEqual([0x0D82, 0x0D82, 0x0D88]), "rejected baseline report retried");
io.Refused.Clear();
io.RefuseCpuFan = false;
io.Reports.Clear();
Check((await reader.ReadBladeAdapterPowerAsync(blade))?.ActualWatts == 310 && io.Reports.SequenceEqual([0x078C]),
    "explicit adapter verification must ignore the previous refusal and read only power");
await Poll();
Check(!io.Reports.Contains(0x078C), "explicit check changed background admission");
io.Reports.Clear();
var other = await reader.ReadLiveAsync([blade[0] with { Id = "another" }], default, true, true);
Check(other is { BladeKeyboardBrightness: 155, BladeCurrentFanCpuRpm: 2700 } &&
    !io.Reports.Contains(0x0792) && !rows.ApplyLive(other, status), "another path borrowed validation or changed diagnostics");
await Poll();
Check(io.Reports.SequenceEqual([0x0D82, 0x0D82, 0x0D88]), "another path erased refusals");
io.Refused.Add(0x0D82);
await Poll();
await Poll();
Check(io.Reports.SequenceEqual([0x0D88]), "thermal rejection stopped the other tachometer or was retried");
io.Refused = [0x0792, 0x0F82, 0x0383];
var stillUnsupported = await reader.ReadAsync(blade);
rows.Capture(blade, stillUnsupported);
await Poll();
Check(!io.Reports.Any(io.Refused.Contains) && io.Reports.Contains(0x0D87), "full probe did not reconcile support");
io.Refused.Clear();
var recovered = await reader.ReadAsync(blade);
rows.Capture(blade, recovered);
await Poll();
Check(rows.Current is { BladeChargeLimitPercent: 80, BladeKeyboardEffect: BladeLighting2023Effect.Static } &&
    io.Reports.Contains(0x0792) && io.Reports.Contains(0x0F82) && io.Reports.Contains(0x0383), "full revalidation");
var replacement = await reader.ReadLiveAsync([blade[0] with { InstanceId = "B" }], default, true, true);
Check(replacement.BladeSettings?.ChargeLimitPercent is null, "new instance borrowed validation on the same path");
Console.WriteLine("PASS shared reports, individual tachometers, path and instance isolation, full revalidation");

static void Check(bool ok, string message)
{
    if (!ok) throw new InvalidOperationException(message);
}

sealed class SimulatedBlade : IRazerFeatureTransport
{
    public bool Transient, RefuseCpuFan;
    public HashSet<int> Refused = [];
    public readonly List<int> Reports = [];

    public Task<byte[]> QueryAsync(string path, byte id, byte size, byte cls, byte command, ReadOnlyMemory<byte> args,
        TimeSpan wait, CancellationToken token, bool allowRemainingPacketsMismatch = false)
    {
        var key = (cls << 8) | command;
        Reports.Add(key);
        if (command < 0x80) throw new Exception($"Unexpected write: {key:X4}");
        if (Transient && key == 0x0792) throw new RazerDeviceTimeoutException("No reply");
        if (Transient && key == 0x0F82) throw new RazerCommandRejectedException("Invalid parameter (0x03)");
        var buf = RazerFeatureReport.CreateRequest(id, size, cls, command, args.Span);
        buf[1] = 0x02;
        var data = buf.AsSpan(RazerFeatureReport.ArgumentsOffset);
        if (Refused.Contains(key) || RefuseCpuFan && key == 0x0D88 && data[1] == 1) throw Unsupported();
        switch (key)
        {
            case 0x0D82: data[2] = (byte)BladePerformanceMode.Custom; break;
            case 0x0D81: data[2] = 30; break;
            case 0x0D88: data[2] = (byte)(26 + data[1]); break;
            case 0x0D87: data[2] = 1; break;
            case 0x0792: data[0] = 128 + 80; break;
            case 0x078C: data[0] = data[1] = 15; break;
            case 0x0383: data[2] = 155; break;
            case 0x0F82: data[2] = 1; break;
            case 0x0088 or 0x078F: break;
            default: throw Unsupported();
        }
        buf[89] = RazerFeatureReport.CalculateCrc(buf);
        return Task.FromResult(buf);
    }

    private static RazerCommandUnsupportedException Unsupported() => new("The device does not support this command.");
}
