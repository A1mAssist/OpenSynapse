using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.App.ViewModels.DeviceReadoutKind;

var blade = new DeviceDescriptor("blade", "Blade", 0x1532, 0x02C7, DeviceAccessState.Available,
    DeviceCapabilityState.PendingValidation, 91, 0, 0, DeviceProtocolFamilies.Blade);
var viper = blade with { Id = "mouse", ProtocolFamily = DeviceProtocolFamilies.Viper, ProductId = 0x00B8 };
var status = new DeviceQueryStatus();
var schedule = new DeviceReadoutSchedule();
DeviceReadoutKind Read(long now, bool force = false, bool available = true,
    DeviceDescriptor[]? devices = null, CancellationToken token = default) =>
    schedule.BeginRead(devices ?? [blade], now, available, force, status.ShouldRetryFullRead(now), token);

foreach (var lite in new[] { false, true })
{
    schedule = new DeviceReadoutSchedule();
    var devices = lite ? new[] { viper } : [blade];
    Check(Read(0, devices: devices) == Live, "generic wake must not force a snapshot");
    schedule.DiagnosticsVisible = true;
    schedule.RequestSnapshot();
    var step = (long)LiteModePolicy.DeviceReadoutInterval(lite).TotalMilliseconds;
    Check(step == (lite ? 3000 : 1000), "readout interval");
    foreach (var wake in new[] { 1000, 250, 100, 733 })
    {
        var clock = new DeviceReadoutSchedule();
        var interval = TimeSpan.FromMilliseconds(step);
        var polls = 0;
        for (long now = 0; now < 2 * step;)
        {
            now += Math.Min(wake, (long)clock.PollDelay(now, interval).TotalMilliseconds);
            if (!clock.TakePoll(now, interval)) continue;
            Check(now == ++polls * step, $"wake every {wake}ms shifted the poll to {now}");
            clock.PollCompleted(now);
        }
        Check(polls == 2, "foreground wake storm must not amplify or starve reads");
        clock.RequestPoll();
        Check(clock.TakePoll(2 * step, interval) && !clock.TakePoll(2 * step, interval), "explicit readout request");
    }
    for (long now = 0; now <= 60_000; now += step)
        Check(Read(now, devices: devices) == (now % 30_000 == 0 ? Full : Live), $"cadence at {now}");
    Console.WriteLine($"PASS {(lite ? "Lite" : "normal")}: Full at 0/30/60s, Live every {step}ms between");
}

schedule = new DeviceReadoutSchedule();
Check(!schedule.TakeBladeSettings(0), "overlay-only poll must not read unrelated settings");
schedule.BladeVisible = true;
Check(Read(10) == Live && schedule.TakeBladeSettings(10), "Blade controls should refresh on entry");
Check(!schedule.TakeBladeSettings(20) && schedule.TakeBladeSettings(1010), "coalesce rapid foreground wakes");
schedule.BladeVisible = false;
schedule.DiagnosticsVisible = true;
Check(Read(2000) == Full && !schedule.TakeBladeSettings(2001), "full read satisfies controls");
Check(Read(3000) == Live && schedule.TakeBladeSettings(3000), "diagnostic controls must not wait for full scan");
Console.WriteLine("PASS visible Blade settings at 1s; no overlay-only or duplicate probes");

schedule.DiagnosticsVisible = false;
status.FullReadStarted(60_000);
status.TelemetryReadCompleted(["Fan target: timeout"], fullRead: true);
Check(Read(69_999) == Live && Read(70_000) == Full, "10s retry outside diagnostics");
status.FullReadStarted(70_000);
status.TelemetryReadCompleted([], fullRead: true);
Check(Read(90_000) == Live, "no periodic snapshot while hidden");
Console.WriteLine("PASS query error retry at 10s; hidden recovery returns to Live");

schedule.DiagnosticsVisible = true;
Check(Read(90_001, force: true) == Full, "discovery");
schedule.RequestSnapshot();
var gate = new DeviceOperationGate();
Task<bool> busy;
await gate.WaitAsync();
using (ExecutionContext.SuppressFlow())
    busy = Task.Run(() => schedule.TryEnterPoll(gate, true, default));
Check(!await busy, "poll must not queue behind a write");
gate.Release();
Check(schedule.TryEnterPoll(gate, true, default), "free gate");
Check(Read(90_002, available: false) == Skip, "paused after gate acquisition");
Check(Read(90_003, devices: []) == Skip && Read(90_004, force: true, devices: []) == Full, "empty discovery");
foreach (var blocked in new[] { blade with { Access = DeviceAccessState.BusyOrUnavailable },
    blade with { Capability = DeviceCapabilityState.Blocked }, blade with { ProtocolFamily = "other" } })
    Check(Read(90_005, devices: [blocked]) == Skip, "no eligible base device");
schedule.SamplingEnabled = false;
Check(Read(90_006) == Skip, "sampling disabled");
schedule.SamplingEnabled = true;
schedule.DiagnosticsVisible = false;
Check(Read(90_007) == Live && Read(90_008, force: true) == Full, "off-page readback");
schedule.DiagnosticsVisible = true;
try
{
    Read(90_009, token: new CancellationToken(true));
    throw new InvalidOperationException("cancelled poll started");
}
catch (OperationCanceledException) { }
Check(Read(90_010) == Full, "blocked starts lost the pending request");
// A restore arrives after the reader has started but before publication/release.
await Task.Run(schedule.RequestSnapshot);
status.TelemetryReadCompleted([], fullRead: true);
gate.Release();
Check(Read(90_011) == Full && Read(90_012) == Live, "mid-read request must survive exactly once");
schedule.RequestSnapshot();
schedule.RequestSnapshot();
Check(Read(90_013, force: true) == Full && Read(90_014) == Live, "post-write readback satisfies pending requests");
Console.WriteLine("PASS busy, paused, empty, blocked, hidden and cancelled starts; mid-read, coalescing and readback");

var rows = new DiagnosticReadouts();
var full = new RazerDeviceTelemetry(110, BladePerformanceMode.Balanced, BladeFanMode.Automatic,
    null, 80, 70, 1000, 1600, 1600, 300, [], DateTimeOffset.UnixEpoch);
rows.Capture([blade, viper], full);
var live = new RazerDeviceLiveTelemetry(BladePerformanceMode.Gaming, BladeFanMode.Manual,
    3200, 3100, 3300, new(1, 0, 0), 220, 62, false, [], DateTimeOffset.UnixEpoch.AddSeconds(1));
Check(rows.ApplyLive(live, status) && !rows.ApplyLive(live, status), "unchanged data should not repaint");
Check(rows.Capture([blade, viper], full) is { BladeCurrentFanCpuRpm: 3100, BladeCurrentFanGpuRpm: 3300,
    BladeFanMode: BladeFanMode.Manual, BladePerformanceMode: BladePerformanceMode.Gaming,
    BladeKeyboardBrightness: 220, BladeGameMode.GameMode: 1, ViperBatteryPercent: 62, ViperDpiX: 1600 } &&
    full.ViperBatteryPercent == 70, "localization replay or profile cache overwritten");
var settings = new BladeLiveSettings(65, true, BladeCpuBoostMode.High, BladeGpuBoostMode.Low,
    BladeMaxFanMode.Disabled, true, false, BladeLighting2023Effect.Wave, new(7, 14, 100, 250));
var controls = live with { BladeSettings = settings };
Check(rows.ApplyLive(controls, status) && !rows.ApplyLive(controls, status) &&
    rows.Current is { BladeChargeLimitPercent: 65, BladeOneTimeFullChargeEnabled: true,
        BladeCpuBoostMode: BladeCpuBoostMode.High, BladeGpuBoostMode: BladeGpuBoostMode.Low,
        BladeKeyboardEffect: BladeLighting2023Effect.Wave, BladeAdapterPower.IsLimitedAdapter: true } &&
    full.BladeChargeLimitPercent == 80 && full.BladeCpuBoostMode is null, "live controls must not replace profile inputs");
Check(!rows.ApplyLive(live, status), "an ordinary poll must retain the new settings");
rows.ApplyLive(controls with { BladeLightingSuspended = true, BladeSettings = settings with
    { OneTimeFullChargeEnabled = false, KeyboardEffect = BladeLighting2023Effect.Off } }, status);
Check(rows.Current is { BladeOneTimeFullChargeEnabled: false, BladeKeyboardEffect: BladeLighting2023Effect.Wave },
    "a suspended keyboard must not block power updates or lose the last effect");
status.TelemetryReadCompleted([BladeCapabilityErrors.FanZonesFanMismatch], fullRead: false);
status.TelemetryReadCompleted(["Fan mode: timeout"], fullRead: false);
rows.ApplyLive(live with { BladeFanMode = null, ViperWirelessLinkDown = true, ViperBatteryPercent = null }, status);
Check(rows.Current is { BladeFanModeConflict: true, ViperBatteryPercent: 62 }, "split and sleeping battery retained");
status.TelemetryReadCompleted([], fullRead: false, confirmedFanMode: true);
rows.ApplyLive(live with { BladeFanMode = null, BladeFanModeRaw = 7 }, status);
Check(rows.Current is { BladeFanModeConflict: false, BladeFanModeRaw: 7 }, "raw fan mode resolves split");
Check(rows.Capture([viper], full with { ViperWirelessLinkDown = true }).ViperBatteryPercent == 62,
    "sleeping full read rolled battery back");
Console.WriteLine("PASS live projection, localization replay, thermal conflict, sleeping battery and full-cache isolation");

static void Check(bool passed, string message)
{
    if (!passed) throw new InvalidOperationException(message);
}
