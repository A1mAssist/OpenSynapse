using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.XtuHelper;

internal static class XtuTuningQa
{
    public static int Run()
    {
        var failures = 0;

        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
            if (!passed) failures++;
        }

        var platform = IntelXtuPlatform.For(0x029F)
            ?? throw new InvalidOperationException("The QA platform is unavailable.");
        Check("delayed EC readback is accepted", DelayedReadbackSucceeds(platform));
        Check("stalled readback reports the mismatched control and values",
            ReadbackMismatchIsReported(platform));

        Console.WriteLine(failures == 0
            ? "xtu-tuning QA: PASS"
            : $"xtu-tuning QA: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    private static bool DelayedReadbackSucceeds(IntelXtuPlatform platform)
    {
        var state = InitialState();
        var pending = (Dictionary<uint, decimal>?)null;
        var readsUntilApplied = 0;

        Dictionary<uint, XtuControl> Read()
        {
            if (pending is not null && --readsUntilApplied <= 0)
            {
                foreach (var change in pending)
                    state[change.Key] = WithValue(state[change.Key], change.Value);
                pending = null;
            }

            return new Dictionary<uint, XtuControl>(state);
        }

        void Submit(Dictionary<uint, decimal> changes)
        {
            pending = new Dictionary<uint, decimal>(changes);
            readsUntilApplied = 5;
        }

        try
        {
            var result = new XtuTuning(platform, Read, Submit).Execute(
                new IntelXtuRequest { ProductId = 0x029F, Pl1 = 60, Pl2 = 95 });
            return result.Pl1 == 60 && result.Pl2 == 95;
        }
        catch
        {
            return false;
        }
    }

    private static bool ReadbackMismatchIsReported(IntelXtuPlatform platform)
    {
        var state = InitialState();
        var tuning = new XtuTuning(platform,
            () => new Dictionary<uint, XtuControl>(state),
            _ => { });
        try
        {
            tuning.Execute(new IntelXtuRequest { ProductId = 0x029F, Pl1 = 60, Pl2 = 95 });
            return false;
        }
        catch (IOException error)
        {
            return error.Message.Contains("hardware readback did not match the request") &&
                error.Message.Contains("PL1 expected 60") &&
                error.Message.Contains("read 70");
        }
    }

    private static Dictionary<uint, XtuControl> InitialState() => new()
    {
        [XtuTuning.Pl1] = new(XtuTuning.Pl1, 70, true, [8m, 20m, 45m, 60m, 70m, 80m, 120m], "W"),
        [XtuTuning.Pl2] = new(XtuTuning.Pl2, 95, true, [8m, 45m, 70m, 95m, 120m, 160m], "W"),
        [XtuTuning.ShortEnabled] = new(XtuTuning.ShortEnabled, 1, true, [0m, 1m], ""),
        [XtuTuning.Window] = new(XtuTuning.Window, 56, true, [1m, 4m, 8m, 16m, 32m, 56m, 64m, 128m], "s"),
        [XtuTuning.CoreOffset] = new(XtuTuning.CoreOffset, 0, true, [0m], "mV"),
    };

    private static XtuControl WithValue(XtuControl control, decimal value) =>
        new(control.Id, value, control.Writable, control.Values, control.Units);
}
