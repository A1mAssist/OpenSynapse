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
        Check("manual limits track each SDK control and reject gaps and stale ranges", CheckPowerRanges(platform));
        Check("stalled readback reports the mismatched control and values",
            ReadbackMismatchIsReported(platform));
        Check("uniform per-core offsets permit the matching aggregate control",
            AggregateDependencyIsAccepted());
        Check("a per-core offset write permits the matching aggregate control",
            PerCoreOffsetWriteAcceptsAggregate());
        Check("power-only writes verify the proposed, unchanged aggregate", AggregateTransaction(false));
        Check("per-core rollback restores the aggregate after failed verification", AggregateTransaction(true));
        Check("power-only writes reject an unreadable or changed aggregate before applying",
            PowerOnlyRejectsUnverifiedAggregate());
        Check("a mismatched aggregate value is rejected", MismatchedAggregateIsRejected());
        Check("a mixed per-core state does not permit an aggregate control", MixedOffsetsRejectAggregate());
        Check("an unrelated extra control is rejected", UnrelatedControlIsRejected());
        Check("a reboot-required dependency is rejected", RebootDependencyIsRejected());

        Console.WriteLine(failures == 0
            ? "xtu-tuning QA: PASS"
            : $"xtu-tuning QA: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    private static bool CheckPowerRanges(IntelXtuPlatform platform)
    {
        var state = InitialState();
        state[XtuTuning.Pl1] = new(XtuTuning.Pl1, 46, true, [46, 100, 150], "W");
        state[XtuTuning.Pl2] = new(XtuTuning.Pl2, 95, true, [95, 100, 101, 175, 300], "W");
        var submissions = 0;
        var tuning = new XtuTuning(platform, () => new(state), (changes, validate) =>
        {
            submissions++;
            validate(changes.Select(p => new XtuProposedChange(p.Key, p.Value, false)).ToArray());
            foreach (var pair in changes) state[pair.Key] = WithValue(state[pair.Key], pair.Value);
        });
        bool Rejected(int pl1, int pl2)
        {
            try { tuning.Execute(new() { Pl1 = pl1, Pl2 = pl2 }); return false; }
            catch (InvalidDataException) { return true; }
        }
        if (tuning.Execute(new()) is not { MinPl1: 46, MaxPl1: 150, MinPl2: 95, MaxPl2: 175 } ||
            !Rejected(151, 175) || !Rejected(150, 300) || !Rejected(110, 175) || !Rejected(150, 101)) return false;
        if (tuning.Execute(new() { Pl1 = 150, Pl2 = 175 }) is not { Pl1: 150, Pl2: 175 } ||
            tuning.Execute(new() { Pl1 = 100, Pl2 = 101 }) is not { Pl1: 100, Pl2: 101 } ||
            tuning.Execute(new() { Restore = true, Pl1 = 150, Pl2 = 175 }) is not { Pl1: 150, Pl2: 175 }) return false;
        state[XtuTuning.Pl1] = new(XtuTuning.Pl1, 46, true, [46, 85], "W");
        return tuning.Execute(new()) is { MaxPl1: 85 } && Rejected(150, 175) && submissions == 3;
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

        void Submit(Dictionary<uint, decimal> changes, Action<IReadOnlyList<XtuProposedChange>> validate)
        {
            validate(changes.Select(p => new XtuProposedChange(p.Key, p.Value, false)).ToArray());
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
            (_, _) => { });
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

    private static bool AggregateDependencyIsAccepted()
    {
        var platform = IntelXtuPlatform.For(0x02C7)
            ?? throw new InvalidOperationException("The per-core QA platform is unavailable.");
        var before = PerCoreState(-0.001m);
        var changes = new Dictionary<uint, decimal>
        {
            [XtuTuning.Pl1] = 75m,
            [XtuTuning.Pl2] = 95m,
        };
        var tuning = new XtuTuning(platform, () => before, (_, _) => { });
        var extras = tuning.ExpectedExtras(before, changes);
        if (!extras.TryGetValue(XtuTuning.CoreOffset, out var aggregate) || aggregate != -1m)
            return false;

        var proposed = new List<XtuProposedChange>
        {
            new(XtuTuning.Pl1, 75m, false),
            new(XtuTuning.Pl2, 95m, false),
            new(XtuTuning.CoreOffset, -1m, false),
        };
        XtuProposalValidation.Validate(changes, proposed, extras);
        return true;
    }

    private static bool MismatchedAggregateIsRejected()
    {
        var before = PerCoreState(-0.001m);
        var changes = new Dictionary<uint, decimal> { [XtuTuning.Pl1] = 75m };
        var extras = new XtuTuning(IntelXtuPlatform.For(0x02C7)!, () => before, (_, _) => { })
            .ExpectedExtras(before, changes);
        var proposed = new List<XtuProposedChange>
        {
            new(XtuTuning.Pl1, 75m, false),
            new(XtuTuning.CoreOffset, -0.001m, false),
        };
        try
        {
            XtuProposalValidation.Validate(changes, proposed, extras);
            return false;
        }
        catch (InvalidOperationException error)
        {
            return error.Message.Contains($"unexpected change to {XtuTuning.CoreOffset}");
        }
    }

    private static bool PerCoreOffsetWriteAcceptsAggregate()
    {
        var platform = IntelXtuPlatform.For(0x02C7)
            ?? throw new InvalidOperationException("The per-core QA platform is unavailable.");
        var before = PerCoreState(-0.002m);
        var changes = new Dictionary<uint, decimal>
        {
            [XtuTuning.Pl1] = 75m,
            [XtuTuning.Pl2] = 95m,
        };
        foreach (var id in PerCoreIds()) changes[id] = -0.001m;
        var tuning = new XtuTuning(platform, () => before, (_, _) => { });
        var extras = tuning.ExpectedExtras(before, changes);
        if (!extras.TryGetValue(XtuTuning.CoreOffset, out var aggregate) || aggregate != -1m)
            return false;

        var proposed = new List<XtuProposedChange>
        {
            new(XtuTuning.Pl1, 75m, false),
            new(XtuTuning.Pl2, 95m, false),
            new(XtuTuning.CoreOffset, -1m, false),
        };
        proposed.AddRange(PerCoreIds().Select(id => new XtuProposedChange(id, -0.001m, false)));
        XtuProposalValidation.Validate(changes, proposed, extras);
        return true;
    }

    private static bool MixedOffsetsRejectAggregate()
    {
        var before = PerCoreState(-0.001m);
        before[164] = WithValue(before[164], -0.002m);
        var changes = new Dictionary<uint, decimal> { [XtuTuning.Pl1] = 75m };
        var extras = new XtuTuning(IntelXtuPlatform.For(0x02C7)!, () => before, (_, _) => { })
            .ExpectedExtras(before, changes);
        if (extras.Count != 0) return false;

        var proposed = new List<XtuProposedChange>
        {
            new(XtuTuning.Pl1, 75m, false),
            new(XtuTuning.CoreOffset, -1m, false),
        };
        try
        {
            XtuProposalValidation.Validate(changes, proposed, extras);
            return false;
        }
        catch (InvalidOperationException error)
        {
            return error.Message.Contains($"unexpected change to {XtuTuning.CoreOffset}");
        }
    }

    private static bool AggregateTransaction(bool failReadback)
    {
        var state = PerCoreState(-0.002m);
        var writes = 0;
        var tuning = new XtuTuning(IntelXtuPlatform.For(0x02C7)!, () => new(state), (changes, validate) =>
        {
            var effective = new Dictionary<uint, decimal>(changes);
            effective.Add(XtuTuning.CoreOffset, (changes.TryGetValue(164, out var value) ? value : state[164].Value) * 1000m);
            validate(effective.Select(p => new XtuProposedChange(p.Key, p.Value, false)).ToArray());
            writes++;
            foreach (var change in effective)
                state[change.Key] = WithValue(state[change.Key], failReadback && writes == 1 &&
                    change.Key == XtuTuning.CoreOffset ? 0m : change.Value);
        });
        try
        {
            var stateAfter = tuning.Execute(new IntelXtuRequest { ProductId = 0x02C7, Pl1 = 60, Pl2 = 95,
                Settings = new IntelXtuSettings { OffsetMillivolts = failReadback ? -1 : null } });
            return !failReadback && writes == 1 && stateAfter.Pl1 == 60 && state[XtuTuning.CoreOffset].Value == -2m;
        }
        catch (IOException error)
        {
            return failReadback && writes == 2 && error.Message.Contains("core-offset expected") &&
                !error.Message.Contains("rollback failed") && state[XtuTuning.Pl1].Value == 70m &&
                PerCoreIds().All(id => state[id].Value == -0.002m) && state[XtuTuning.CoreOffset].Value == -2m;
        }
    }

    private static bool PowerOnlyRejectsUnverifiedAggregate() => Reject(null) && Reject(0);

    private static bool Reject(decimal? oldAggregate)
    {
        var state = PerCoreState(-0.001m);
        if (oldAggregate is { } value) state[XtuTuning.CoreOffset] = WithValue(state[XtuTuning.CoreOffset], value);
        else state.Remove(XtuTuning.CoreOffset);
        var applied = false;
        var tuning = new XtuTuning(IntelXtuPlatform.For(0x02C7)!, () => new(state), (_, validate) =>
        {
            validate([new(XtuTuning.Pl1, 60, false), new(XtuTuning.CoreOffset, -1, false)]);
            applied = true;
        });
        try
        {
            tuning.Execute(new IntelXtuRequest { ProductId = 0x02C7, Pl1 = 60, Pl2 = 95 });
            return false;
        }
        catch (InvalidOperationException error)
        {
            return !applied && error.Message.Contains("unexpected change to 34");
        }
    }

    private static bool UnrelatedControlIsRejected()
    {
        var changes = new Dictionary<uint, decimal> { [XtuTuning.Pl1] = 75m };
        var extras = new Dictionary<uint, decimal> { [XtuTuning.CoreOffset] = -1m };
        var proposed = new List<XtuProposedChange>
        {
            new(XtuTuning.Pl1, 75m, false),
            new(XtuTuning.CoreOffset, -1m, false),
            new(35, -1m, false),
        };
        try
        {
            XtuProposalValidation.Validate(changes, proposed, extras);
            return false;
        }
        catch (InvalidOperationException error)
        {
            return error.Message.Contains("unexpected change to 35");
        }
    }

    private static bool RebootDependencyIsRejected()
    {
        var changes = new Dictionary<uint, decimal> { [XtuTuning.Pl1] = 75m };
        var extras = new Dictionary<uint, decimal> { [XtuTuning.CoreOffset] = -1m };
        var proposed = new List<XtuProposedChange>
        {
            new(XtuTuning.Pl1, 75m, false),
            new(XtuTuning.CoreOffset, -1m, true),
        };
        try
        {
            XtuProposalValidation.Validate(changes, proposed, extras);
            return false;
        }
        catch (InvalidOperationException error)
        {
            return error.Message.Contains($"unexpected change to {XtuTuning.CoreOffset}") &&
                error.Message.Contains("reboot True");
        }
    }

    private static Dictionary<uint, XtuControl> PerCoreState(decimal offset)
    {
        var state = InitialState();
        foreach (var id in PerCoreIds())
            state[id] = new(id, offset, true, [-0.1m, -0.002m, -0.001m, 0m, 0.001m], "V");
        state[XtuTuning.CoreOffset] = new(XtuTuning.CoreOffset, offset * 1000m, false, [], "mV");
        return state;
    }

    private static IEnumerable<uint> PerCoreIds() =>
        Enumerable.Range(164, 8).Concat(Enumerable.Range(3500, 16)).Select(id => (uint)id);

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
