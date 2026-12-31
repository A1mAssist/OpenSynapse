using System.Diagnostics;
using System.Text;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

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
        const string denied = "stage=ServiceInfo.IServiceInfoLibrary wcf=AddressAccessDeniedException";
        const string repeated = denied + " repeated=true";
        var recovered = CheckHungHostAsync(valid, writing: false, inheritedPipe: true, diagnostic: repeated);
        var truncated = CheckHungHostAsync(valid[..^2], writing: false, inheritedPipe: true);
        Check("complete response is recovered without stdout EOF", recovered.GetAwaiter().GetResult());
        Check("unterminated partial output does not extend the read deadline", truncated.GetAwaiter().GetResult());
        var firstDenial = CheckHungHostAsync("", writing: false, diagnostic: denied);
        var repeatedDenial = CheckHungHostAsync("", writing: false, diagnostic: repeated,
            expectedTimeout: "XTU service repeatedly denied access.");
        Check("one WCF access denial is still a generic timeout", firstDenial.GetAwaiter().GetResult());
        Check("repeated access denial is reported separately", repeatedDenial.GetAwaiter().GetResult());
        var laterStage = CheckHungHostAsync("", writing: false, diagnostic: repeated + "|stage=ServiceInfo.GetInfo");
        var interruptedWrite = CheckHungHostAsync(valid, writing: true, diagnostic: repeated);
        Check("progress to another stage supersedes earlier access denials", laterStage.GetAwaiter().GetResult());
        Check("a hung write still reports unknown hardware state", interruptedWrite.GetAwaiter().GetResult());
        Check("only a denied read switches routes; service reads skip the local timeout", CheckRoutesAsync().GetAwaiter().GetResult());
        Check("XTU service only accepts scoped reads, writes and restores", CheckServiceRequests());
        Check("Auto merges same-mode firmware walls with old and new XTU controls", CheckFirmwareWalls());
        Check("manual limits follow XTU ranges and survive profile reload", CheckEditorLimitsAsync().GetAwaiter().GetResult());

        var rapl = new CpuPowerLimitReport(CpuPowerLimitAvailability.Available, null, 70, 95, 70, 95, 120,
            IsLocked: false, SupportsSeparateLimits: true, Backend: CpuPowerLimitBackend.IntelRapl);
        Check("RAPL retains its 100 W manual cap",
            CpuPowerLimitProfile.Validate(new(false, 70, 101), rapl) == CpuPowerLimitIntentValidation.OutOfRange);
        foreach (var auto in new[] { false, true })
        {
            var intent = new CpuPowerLimitProfileIntent(auto, 70, 95, new IntelXtuSettings());
            Check($"XTU {(auto ? "Auto" : "manual")} stays off the RAPL writer",
                CpuPowerLimitProfile.Validate(intent, rapl) == CpuPowerLimitIntentValidation.XtuUnavailable &&
                CpuPowerLimitProfile.Validate(intent with { Xtu = null }, rapl) == CpuPowerLimitIntentValidation.Valid);
        }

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

    private static async Task<bool> CheckEditorLimitsAsync()
    {
        var document = ProfileDocument.CreateDefault();
        var target = document.Global.Blade;
        var editor = new CpuPowerLimitProfileEditor(() => target, () => true, () => false,
            () => BladePerformanceMode.Custom, _ => throw new InvalidOperationException(), () => { });
        var report = new CpuPowerLimitReport(CpuPowerLimitAvailability.Available, null, 150, 175, 150, 175, 190,
            false, SupportsSeparateLimits: true, Backend: CpuPowerLimitBackend.RazerIntelXtu,
            Xtu: new() { MinPl1 = 8, MinPl2 = 25, MaxPl1 = 155, MaxPl2 = 190, CanSetPl2 = true });
        editor.AttachReportSource(() => report);
        if (!editor.IsAuto || editor.CanEditNumbers || editor.Pl1Watts != 150 || editor.Pl2Watts != 175 ||
            editor.MaximumPl1Watts < 150 || editor.MaximumWatts < 175) return false;
        editor.IsAuto = false;
        if (editor.MaximumPl1Watts != 155 || editor.MaximumWatts != 190 ||
            editor.Pl1Watts != 150 || editor.Pl2Watts != 175) return false;
        var intent = editor.Xtu.Intent(false, editor.Pl1Watts, editor.Pl2Watts);
        editor.Pl1Watts = 65;
        editor.IsAuto = true;
        if (editor.Pl1Watts != 150 || editor.Pl2Watts != 175) return false;
        editor.IsAuto = false;
        if (editor.Pl1Watts != 65 || CpuPowerLimitProfile.Read(target) is not null || intent.Xtu is null ||
            CpuPowerLimitProfile.Validate(intent, report) != CpuPowerLimitIntentValidation.Valid ||
            CpuPowerLimitProfile.Validate(new(false, 156, 175), report) != CpuPowerLimitIntentValidation.OutOfRange ||
            CpuPowerLimitProfile.Validate(new(false, 70, 191), report) != CpuPowerLimitIntentValidation.OutOfRange) return false;
        var folder = Directory.CreateTempSubdirectory("opensynapse-xtu-profile-");
        try
        {
            var path = Path.Combine(folder.FullName, "profiles.json");
            CpuPowerLimitProfile.Write(target, intent);
            await ProfileStore.ExportAsync(document, path);
            var restored = CpuPowerLimitProfile.Read((await ProfileStore.ImportAsync(path)).Global.Blade);
            return restored == intent && CpuPowerLimitProfile.Validate(intent,
                report with { Xtu = new() { MaxPl1 = 120, MaxPl2 = 160 } }) == CpuPowerLimitIntentValidation.OutOfRange;
        }
        finally { folder.Delete(recursive: true); }
    }

    private static bool CheckFirmwareWalls()
    {
        var folder = Directory.CreateTempSubdirectory("opensynapse-xtu-");
        var path = Path.Combine(folder.FullName, "xtu.txt");
        try
        {
            var firmware = new CpuPowerBaselineStore(Path.Combine(folder.FullName, "mode.txt"));
            var settings = new IntelXtuSettings { Pl2Enabled = true, WindowSeconds = 56, OffsetMillivolts = -20 };
            var report = new CpuPowerLimitReport(CpuPowerLimitAvailability.Available, null, 46, 95, 46, 95, 100,
                false, Backend: CpuPowerLimitBackend.RazerIntelXtu, Xtu: new() { Current = settings,
                    CanTogglePl2 = true, Windows = [56], Offsets = [-20] });
            var xtu = new CpuPowerBaselineStore(path, firmware: firmware);
            xtu.Capture(report);
            if (xtu.Current != new CpuPowerLimitBaseline(46, 95, Xtu: settings)) return false;
            firmware.Capture(report with { Backend = CpuPowerLimitBackend.IntelRapl, Pl1Watts = 150, Pl2Watts = 175, Xtu = null });
            var expected = new CpuPowerLimitBaseline(150, 175, Xtu: settings);
            if (xtu.Current != expected || new CpuPowerBaselineStore(path, firmware: firmware).Current != expected ||
                new CpuPowerBaselineStore(path).Current?.Pl1Watts != 46) return false;
            var fresh = Path.Combine(folder.FullName, "fresh.txt");
            new CpuPowerBaselineStore(fresh, firmware: firmware).Capture(report);
            return new CpuPowerBaselineStore(fresh).Current == expected &&
                CpuPowerLimitBaseline.FromReport(report) == new CpuPowerLimitBaseline(46, 95, Xtu: settings);
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task<bool> CheckRoutesAsync()
    {
        var localCalls = 0;
        var serviceCalls = 0;
        Task<CpuPowerLimitReport> Probe(ushort pid, bool viaService = false) => RazerIntelXtu.ProbeAsync(pid, default, viaService,
            (request, _, _) =>
            {
                localCalls++;
                if (request.ProductId == 0x02C7) throw new RazerIntelXtu.AccessRepeatedlyDeniedException("WCF");
                throw new TimeoutException();
            }, (request, _) =>
            {
                serviceCalls++;
                return Task.FromResult(new CpuPowerLimitReport(CpuPowerLimitAvailability.Available, null,
                    70, 95, 70, 95, 160, false, Backend: CpuPowerLimitBackend.RazerIntelXtu,
                    BladeProductId: request.ProductId, Xtu: new() { Pl1 = 70, Pl2 = 95 }) { XtuViaService = true });
            });
        if (!(await Probe(0x02C7)).XtuViaService || !(await Probe(0x02C7, viaService: true)).XtuViaService) return false;
        try { await Probe(0x02E1); return false; }
        catch (TimeoutException) { return localCalls == 2 && serviceCalls == 2; }
    }

    private static bool CheckServiceRequests()
    {
        static bool Accepted(OpenSynapseServiceRequest r) =>
            OpenSynapseServiceRequestParser.Parse(r) == OpenSynapseServiceAction.IntelXtu;
        var read = new OpenSynapseServiceRequest(OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.IntelXtuReadOperation, null, ProductId: 0x02C7);
        var write = read with { Operation = OpenSynapseServiceProtocol.IntelXtuWriteOperation,
            Pl1Watts = 70, Pl2Watts = 95, XtuSettings = new IntelXtuSettings { OffsetMillivolts = -50 } };
        var restore = write with { Operation = OpenSynapseServiceProtocol.IntelXtuRestoreOperation, Pl1Watts = 150, Pl2Watts = 175 };
        return Accepted(read) && Accepted(write) && Accepted(restore) && !Accepted(read with { ProductId = 0x02E0 }) &&
            Accepted(write with { Pl1Watts = 150, Pl2Watts = 175 }) && !Accepted(write with { Pl2Watts = 251 }) &&
            !Accepted(read with { PackagePath = "user" }) && !Accepted(read with { Pl1Watts = 70 }) &&
            !Accepted(write with { Pl1Watts = double.NaN }) && !Accepted(write with { Pl2Watts = null }) &&
            !Accepted(write with { Pl2Watts = 69 }) && !Accepted(write with { Pl1Watts = 7 }) &&
            !Accepted(write with { XtuSettings = new IntelXtuSettings { OffsetMillivolts = 1 } }) &&
            !Accepted(write with { XtuSettings = new IntelXtuSettings { WindowSeconds = 129 } }) &&
            !Accepted(restore with { Pl1Watts = 251 });
    }

    private static async Task<bool> CheckHungHostAsync(string json, bool writing, bool inheritedPipe = false,
        string? diagnostic = null, string expectedTimeout = "XTU read timed out.")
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
        var stderr = diagnostic is null ? "" : string.Concat(diagnostic.Split('|')
            .Select(line => $"[Console]::Error.WriteLine('{line}');"));
        var command = $"[void][Console]::ReadLine(); {stderr} [Console]::Write{(complete ? "Line" : "")}('{json}'); {holdPipe}";
        start.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(command)));
        using var process = Process.Start(start)!;
        var request = new IntelXtuRequest { ProductId = 0x02C7, Pl1 = writing ? 70 : null };
        using var safety = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            var report = await RazerIntelXtu.RunHostAsync(process, request, TimeSpan.FromSeconds(3), CancellationToken.None)
                .WaitAsync(safety.Token).ConfigureAwait(false);
            return !writing && complete && report is { Backend: CpuPowerLimitBackend.RazerIntelXtu, Xtu.Pl1: 70, Xtu.Pl2: 95 };
        }
        catch (TimeoutException error)
        {
            var matched = !writing && !complete && error.Message.StartsWith(expectedTimeout, StringComparison.Ordinal) &&
                (error is RazerIntelXtu.AccessRepeatedlyDeniedException) == (diagnostic?.EndsWith(" repeated=true") == true) &&
                (diagnostic is null || error.Message.Contains(diagnostic.Split('|')[^1], StringComparison.Ordinal));
            if (!matched) Console.WriteLine(error.Message);
            return matched;
        }
        catch (IOException error) { return writing && error.Message.Contains("hardware state unknown"); }
        catch (OperationCanceledException) { return false; }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }
}
