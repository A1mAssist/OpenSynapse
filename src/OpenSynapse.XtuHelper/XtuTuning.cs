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

internal sealed class XtuTuning(IntelXtuPlatform platform,
    Func<Dictionary<uint, XtuControl>> read, Action<Dictionary<uint, decimal>> submit)
{
    internal const uint Pl1 = 48, Pl2 = 47, ShortEnabled = 49, Window = 66, CoreOffset = 34;
    // Razer's newer SDK sends one proposal for all 8 P-cores and 16 E-cores.
    private readonly uint[] _offsetIds = platform.PerCore
        ? Enumerable.Range(164, 8).Concat(Enumerable.Range(3500, 16)).Select(i => (uint)i).ToArray()
        : [CoreOffset];

    internal bool Uses(uint id) => id is Pl1 or Pl2 or ShortEnabled or Window || _offsetIds.Contains(id);

    public IntelXtuState Execute(IntelXtuRequest request)
    {
        var before = read();
        var state = Describe(before);
        if (request.Pl1 is null && request.Pl2 is null) return state;
        if (request.Pl1 is not { } pl1 || request.Pl2 is not { } pl2 || state.Locked ||
            pl1 < 8 || pl2 < 8 || pl1 > 250 || pl2 > 250 ||
            (!request.Restore && (pl2 < pl1 || pl1 > state.MaxPl1 || pl2 > state.MaxPl2)) ||
            !state.Supports(request.Settings))
            throw new InvalidDataException("unsupported or locked request.");

        var targets = new Dictionary<uint, decimal> { [Pl1] = pl1, [Pl2] = pl2 };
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
        try
        {
            submit(changes);
            return Verify(targets);
        }
        catch (Exception failure)
        {
            try
            {
                var current = read();
                var rollback = original.Where(p => current[p.Key].Value != p.Value)
                    .ToDictionary(p => p.Key, p => p.Value);
                if (rollback.Count != 0) submit(rollback);
                Verify(original);
            }
            catch (Exception recovery)
            {
                throw new IOException($"{failure.Message} rollback failed: {recovery.Message}");
            }
            throw;
        }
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
            longWall.Value is < 8 or > 250 || shortWall.Value is < 8 or > 250)
            throw new InvalidDataException("missing or invalid package limits.");

        var longValues = Offered(longWall, 8, IntelXtuState.MaxLongWatts);
        var shortValues = Offered(shortWall, 8, IntelXtuState.MaxShortWatts);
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
