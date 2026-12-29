using System.Diagnostics;
using System.Text;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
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
        var recovered = CheckHungHostAsync(valid, writing: false, inheritedPipe: true);
        var truncated = CheckHungHostAsync(valid[..^2], writing: false, inheritedPipe: true);
        var interruptedWrite = CheckHungHostAsync(valid, writing: true);
        Check("complete response is recovered without stdout EOF", recovered.GetAwaiter().GetResult());
        Check("unterminated partial output does not extend the read deadline", truncated.GetAwaiter().GetResult());
        Check("a hung write still reports unknown hardware state", interruptedWrite.GetAwaiter().GetResult());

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

    private static async Task<bool> CheckHungHostAsync(string json, bool writing, bool inheritedPipe = false)
    {
        var start = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-NoProfile", "-NonInteractive", "-EncodedCommand" }) start.ArgumentList.Add(arg);
        var complete = json.EndsWith('}');
        // The child outlives its parent, so killing the parent cannot deliver EOF.
        var holdPipe = inheritedPipe
            ? "[void](Start-Process powershell.exe '-NoProfile -NonInteractive -Command Start-Sleep -Seconds 4' -NoNewWindow)"
            : "Start-Sleep -Seconds 20";
        var command = $"[void][Console]::ReadLine(); [Console]::Write{(complete ? "Line" : "")}('{json}'); {holdPipe}";
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        using var process = Process.Start(start)!;
        var request = new IntelXtuRequest { ProductId = 0x02C7, Pl1 = writing ? 70 : null };
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try
        {
            var report = await RazerIntelXtu.RunHostAsync(process, request, TimeSpan.FromSeconds(2), CancellationToken.None)
                .WaitAsync(safety.Token).ConfigureAwait(false);
            return !writing && complete && report is { Backend: CpuPowerLimitBackend.RazerIntelXtu, Xtu.Pl1: 70, Xtu.Pl2: 95 };
        }
        catch (TimeoutException) { return !writing && !complete; }
        catch (IOException error) { return writing && error.Message.Contains("hardware state unknown"); }
        catch (OperationCanceledException) { return false; }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
