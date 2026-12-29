using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

/// <summary>
/// Directed checks for the XTU timeout/readback recovery. Run the app with
/// --qa-xtu-recovery: it prints PASS/FAIL lines and exits 0 when all pass.
/// </summary>
internal static class XtuRecoveryQa
{
    public static int Run()
    {
        var failures = 0;

        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
            if (!passed) failures++;
        }

        const string valid =
            """{"Pl1":70.0,"Pl2":95.0,"MinPl1":8.0,"MaxPl1":120.0,"MinPl2":8.0,"MaxPl2":160.0,"Locked":false,"CanSetPl2":true,"Current":{"Pl2Enabled":true,"WindowSeconds":56.0,"OffsetMillivolts":-1},"CanTogglePl2":true,"Windows":[1.0,56.0],"Offsets":[-1,0]}""";
        Check("complete valid state is accepted", RazerIntelXtu.TryReadState(valid) is not null);
        Check("truncated output is rejected", RazerIntelXtu.TryReadState(valid[..^2]) is null);
        Check("empty output is rejected", RazerIntelXtu.TryReadState("  ") is null);
        Check("out-of-range PL1 is rejected",
            RazerIntelXtu.TryReadState(valid.Replace("\"Pl1\":70.0", "\"Pl1\":1.0")) is null);
        Check("out-of-range PL2 is rejected",
            RazerIntelXtu.TryReadState(valid.Replace("\"Pl2\":95.0", "\"Pl2\":300.0")) is null);

        var telemetry = new SystemTelemetryViewModel();
        telemetry.Apply(new PerformanceSnapshot("CPU", null, 55, 40.0, 3000, "GPU",
            null, null, null, null, null, null, null, null, null, null, DateTimeOffset.UtcNow));
        Check("CPU live metrics show with local readings and no XTU sensors",
            telemetry.HasCpuLiveMetrics && !telemetry.HasCpuSensors);
        telemetry.Apply(new PerformanceSnapshot("CPU", null, null, null, null, "GPU",
            null, null, null, null, null, null, null, null, null, null, DateTimeOffset.UtcNow));
        Check("CPU live metrics hide when every reading is absent", !telemetry.HasCpuLiveMetrics);

        Console.WriteLine(failures == 0
            ? "xtu-recovery QA: PASS"
            : $"xtu-recovery QA: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }
}
