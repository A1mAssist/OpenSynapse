using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.XtuHelper;

internal sealed class XtuControl(uint id, decimal value, bool writable, decimal[] values, string units)
{
    public uint Id { get; } = id;
    public decimal Value { get; } = value;
    public bool Writable { get; } = writable;
    public decimal[] Values { get; } = values;
    public string Units { get; } = units;
    public bool Accepts(decimal target) => Writable && Values.Contains(target);
}

internal readonly struct XtuProposedChange
{
    public XtuProposedChange(uint id, decimal value, bool rebootRequired)
    {
        Id = id;
        Value = value;
        RebootRequired = rebootRequired;
    }

    public uint Id { get; }
    public decimal Value { get; }
    public bool RebootRequired { get; }
}

internal static class XtuProposalValidation
{
    public static HashSet<uint> Validate(
        IReadOnlyDictionary<uint, decimal> changes,
        IReadOnlyList<XtuProposedChange> proposed,
        IReadOnlyDictionary<uint, decimal> expectedExtras)
    {
        var pending = new HashSet<uint>(changes.Keys);
        var extras = new HashSet<uint>();
        foreach (var change in proposed)
        {
            if (change.RebootRequired)
                throw Unexpected(change, changes, proposed);

            if (pending.Remove(change.Id))
            {
                if (changes[change.Id] != change.Value)
                    throw Unexpected(change, changes, proposed);
                continue;
            }

            if (expectedExtras.TryGetValue(change.Id, out var expected) &&
                expected == change.Value && extras.Add(change.Id))
                continue;

            throw Unexpected(change, changes, proposed);
        }

        if (pending.Count != 0)
            throw new InvalidOperationException($"omitted control {pending.First()}.");
        return extras;
    }

    private static InvalidOperationException Unexpected(
        XtuProposedChange change,
        IReadOnlyDictionary<uint, decimal> changes,
        IReadOnlyList<XtuProposedChange> proposed) =>
        new($"proposed an unexpected change to {change.Id} (value {change.Value}, reboot {change.RebootRequired}); " +
            $"requested {string.Join(", ", changes.Select(item => $"#{item.Key}={item.Value}"))}; " +
            $"proposed {string.Join(", ", proposed.Select(item => $"#{item.Id}={item.Value}"))}.");
}

internal sealed class XtuTuning(IntelXtuPlatform platform,
    Func<Dictionary<uint, XtuControl>> read,
    Action<Dictionary<uint, decimal>, Action<IReadOnlyList<XtuProposedChange>>> submit)
{
    internal const uint Pl1 = 48, Pl2 = 47, ShortEnabled = 49, Window = 66, CoreOffset = 34;
    // Razer's newer SDK sends one proposal for all 8 P-cores and 16 E-cores.
    private readonly uint[] _offsetIds = platform.PerCore
        ? Enumerable.Range(164, 8).Concat(Enumerable.Range(3500, 16)).Select(i => (uint)i).ToArray()
        : [CoreOffset];

    internal bool Uses(uint id) => id is Pl1 or Pl2 or ShortEnabled or Window or CoreOffset || _offsetIds.Contains(id);

    public IntelXtuState Execute(IntelXtuRequest request)
    {
        var before = read();
        var state = Describe(before);
        if (!request.IsWrite)
        {
            if (!request.Settings.Equals(default(IntelXtuSettings)))
                throw new InvalidDataException("Settings require an explicit write request.");
            return state;
        }
        var extrasOnly = request.Restore && request.Pl1 is null && request.Pl2 is null;
        if (state.Locked || (!extrasOnly && (request.Pl1 is not (>= 8 and <= IntelXtuState.MaximumRequestWatts) ||
            request.Pl2 is not (>= 8 and <= IntelXtuState.MaximumRequestWatts) ||
            (!request.Restore && request.Pl2 < request.Pl1))) ||
            !state.Supports(request.Settings))
            throw new InvalidDataException("unsupported or locked request.");

        // An extras-only restore must never pin the EC's moving package limits.
        var targets = new Dictionary<uint, decimal>();
        if (!extrasOnly) { targets[Pl1] = request.Pl1!.Value; targets[Pl2] = request.Pl2!.Value; }
        if (request.Settings.Pl2Enabled is { } enabled) targets[ShortEnabled] = enabled ? 1 : 0;
        if (request.Settings.WindowSeconds is { } seconds) targets[Window] = seconds;
        if (request.Settings.OffsetMillivolts is { } mv)
            foreach (var id in _offsetIds) targets[id] = mv / MillivoltsPerUnit(before[id]);

        var changes = targets.Where(p => before[p.Key].Value != p.Value)
            .ToDictionary(p => p.Key, p => p.Value);
        if (changes.Count == 0) return state;
        foreach (var change in changes)
        {
            var control = before[change.Key];
            if (!control.Accepts(change.Value) || !control.Accepts(control.Value))
                throw new InvalidDataException($"unsupported value for control {change.Key}.");
        }

        var original = targets.ToDictionary(p => p.Key, p => before[p.Key].Value);
        var extras = ExpectedExtras(before, changes);
        // A power-only request may repeat the current voltage, but must never change it.
        var originalExtras = ExpectedExtras(before, original);
        if (extras.TryGetValue(CoreOffset, out var aggregate) &&
            (!before.TryGetValue(CoreOffset, out var previous) || previous.Value != aggregate &&
                (!originalExtras.TryGetValue(CoreOffset, out var baseline) || baseline != previous.Value)))
            extras.Clear();

        try
        {
            submit(changes, proposed =>
            {
                foreach (var id in XtuProposalValidation.Validate(changes, proposed, extras))
                {
                    original[id] = before[id].Value;
                    targets[id] = extras[id];
                }
            });
            return Verify(targets);
        }
        catch (Exception failure)
        {
            try
            {
                var current = read();
                var rollbackExtras = ExpectedExtras(current, original);
                if (!rollbackExtras.TryGetValue(CoreOffset, out var derived) ||
                    !(original.TryGetValue(CoreOffset, out var saved) ? saved == derived :
                        current.TryGetValue(CoreOffset, out var control) && control.Value == derived))
                    rollbackExtras.Clear();
                var rollback = original.Where(p => !current.TryGetValue(p.Key, out var control) || control.Value != p.Value)
                    .ToDictionary(p => p.Key, p => p.Value);
                // XTU can restore a derived, read-only aggregate as part of the core rollback.
                if (platform.PerCore && (rollback.Keys.Any(_offsetIds.Contains) ||
                    !before.TryGetValue(CoreOffset, out var previousAggregate) || !previousAggregate.Accepts(previousAggregate.Value)))
                    rollback.Remove(CoreOffset);
                if (rollback.Count != 0)
                    submit(rollback, proposed =>
                    {
                        foreach (var id in XtuProposalValidation.Validate(rollback, proposed, rollbackExtras))
                            original[id] = rollbackExtras[id];
                    });
                Verify(original);
            }
            catch (Exception recovery)
            {
                throw new IOException($"{failure.Message} rollback failed: {recovery.Message}");
            }
            throw;
        }
    }

    // XTU syncs CpuVoltageOffset (34) from the complete per-core offset set.
    // When every core agrees, the service's aggregate is that value times 1000.
    // Allow only that exact extra; mixed or unrelated states still fail closed.
    internal Dictionary<uint, decimal> ExpectedExtras(
        IReadOnlyDictionary<uint, XtuControl> before,
        IReadOnlyDictionary<uint, decimal> changes)
    {
        var extras = new Dictionary<uint, decimal>();
        if (!platform.PerCore || !_offsetIds.All(before.ContainsKey))
            return extras;

        var first = changes.TryGetValue(_offsetIds[0], out var target) ? target : before[_offsetIds[0]].Value;
        if (_offsetIds.Any(id => (changes.TryGetValue(id, out var value) ? value : before[id].Value) != first))
            return extras;
        var scale = MillivoltsPerUnit(before[_offsetIds[0]]);
        if (scale == 0 || _offsetIds.Any(id => MillivoltsPerUnit(before[id]) != scale) ||
            Math.Abs(scale * first) > 1000m ||
            first >= 4294967293m)
            return extras;

        extras[CoreOffset] = first * 1000m;
        return extras;
    }

    // The Blade EC applies power limits asynchronously, so give the readback time to
    // settle before concluding the write did not take effect.
    private static readonly int[] VerifyDelays = [0, 100, 200, 400, 800, 1200, 1600];

    private IntelXtuState Verify(Dictionary<uint, decimal> expected)
    {
        Dictionary<uint, XtuControl>? last = null;
        foreach (var delay in VerifyDelays)
        {
            if (delay != 0) Thread.Sleep(delay);
            last = read();
            if (expected.All(p => last.TryGetValue(p.Key, out var control) && control.Value == p.Value))
                return Describe(last);
        }

        var mismatches = last is null
            ? "no controls were read"
            : string.Join(", ", expected
                .Where(p => !last.TryGetValue(p.Key, out var control) || control.Value != p.Value)
                .Select(p => last.TryGetValue(p.Key, out var control)
                    ? $"{ControlName(p.Key)} expected {p.Value}, read {control.Value}"
                    : $"{ControlName(p.Key)} expected {p.Value}, missing"));
        throw new IOException($"hardware readback did not match the request ({mismatches}).");
    }

    private static string ControlName(uint id) => id switch
    {
        Pl1 => "PL1",
        Pl2 => "PL2",
        ShortEnabled => "PL2-enable",
        Window => "turbo-window",
        CoreOffset => "core-offset",
        _ when id >= 164 && id <= 171 => $"P-core-offset#{id - 164}",
        _ when id >= 3500 => $"E-core-offset#{id - 3500}",
        _ => $"#{id}",
    };

    private IntelXtuState Describe(Dictionary<uint, XtuControl> controls)
    {
        if (!controls.TryGetValue(Pl1, out var longWall) || !controls.TryGetValue(Pl2, out var shortWall) ||
            longWall.Value is < 8 or > IntelXtuState.MaximumRequestWatts ||
            shortWall.Value is < 8 or > IntelXtuState.MaximumRequestWatts)
            throw new InvalidDataException("missing or invalid package limits.");

        var longValues = Offered(longWall, 8, IntelXtuState.MaximumRequestWatts);
        var shortValues = Offered(shortWall, 8, IntelXtuState.MaximumRequestWatts);
        controls.TryGetValue(ShortEnabled, out var toggle);
        controls.TryGetValue(Window, out var window);
        var settings = new IntelXtuSettings
        {
            Pl2Enabled = toggle?.Value switch { 1 => true, 0 => false, _ => null },
            WindowSeconds = window?.Value,
        };
        var state = new IntelXtuState
        {
            Pl1 = longWall.Value, Pl2 = shortWall.Value,
            MinPl1 = longValues.DefaultIfEmpty(longWall.Value).Min(),
            MaxPl1 = longValues.DefaultIfEmpty(longWall.Value).Max(),
            MinPl2 = shortValues.DefaultIfEmpty(shortWall.Value).Min(),
            MaxPl2 = shortValues.DefaultIfEmpty(shortWall.Value).Max(),
            CanSetPl2 = shortValues.Length != 0,
            Locked = longValues.Length == 0,
            CanTogglePl2 = settings.Pl2Enabled.HasValue && toggle!.Accepts(0) && toggle.Accepts(1),
            Windows = window?.Value is >= 0.001m and <= IntelXtuState.MaxWindowSeconds
                ? Offered(window, 0.001m, IntelXtuState.MaxWindowSeconds) : [],
        };

        // Never flatten a mixed per-core profile or guess whether the SDK uses V or mV.
        if (_offsetIds.All(controls.ContainsKey))
        {
            var cores = _offsetIds.Select(id => controls[id]).ToArray();
            var scale = MillivoltsPerUnit(cores[0]);
            var mv = cores[0].Value * scale;
            if (scale != 0 && cores.All(c => MillivoltsPerUnit(c) == scale && c.Value == cores[0].Value) &&
                mv == decimal.Truncate(mv) && mv is >= -1000 and <= 1000)
            {
                settings.OffsetMillivolts = (int)mv;
                if (mv is >= IntelXtuState.MinOffsetMillivolts and <= 0)
                    state.Offsets = Enumerable.Range(IntelXtuState.MinOffsetMillivolts,
                        1 - IntelXtuState.MinOffsetMillivolts)
                        .Where(offset => cores.All(c => c.Accepts(c.Value) && c.Accepts(offset / scale))).ToArray();
            }
        }
        state.Current = settings;
        return state;
    }

    private static decimal MillivoltsPerUnit(XtuControl control) => control.Units.Trim() switch
    {
        "mV" => 1m,
        "V" => 1000m,
        _ => 0m,
    };

    private static decimal[] Offered(XtuControl control, decimal min, decimal max) =>
        control.Accepts(control.Value)
            ? control.Values.Where(v => v >= min && v <= max).Distinct().OrderBy(v => v).ToArray()
            : [];
}
