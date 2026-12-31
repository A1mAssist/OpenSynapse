using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

// Keep the HID five-stage limit and firmware metadata out of the shared mouse editor.
internal static class RazerDpiTable
{
    internal static RazerHidDpiStages Capture(RazerHidDeviceViewModel mouse) => new(mouse.ActiveDpiStage,
        mouse.DpiStages.Select(row => new RazerHidDpiStage(row.Number, row.X, row.Y, row.Z)).ToArray());

    internal static RazerHidDpiStages Toggle(RazerHidDeviceViewModel mouse, int x, int y, bool enabled,
        ref RazerHidDpiStages? remembered)
    {
        if (!enabled)
        {
            remembered = Capture(mouse);
            return new(1, [new(1, x, y, remembered.Active.Z)]);
        }

        var stages = remembered?.Stages.ToArray() ?? new[] { 400, 800, 1600, 3200, 6400 }
            .Select((dpi, index) => new RazerHidDpiStage((byte)(index + 1),
                Math.Min(dpi, mouse.MaximumDpi), Math.Min(dpi, mouse.MaximumDpi))).ToArray();
        var active = remembered is null ? 0 : remembered.ActiveStage - 1;
        if ((stages[active].X, stages[active].Y) != (x, y))
        {
            var matching = Array.FindIndex(stages, stage => (stage.X, stage.Y) == (x, y));
            if (matching >= 0) active = matching;
        }
        // Enabling stages must not change the pointer's current sensitivity.
        stages[active] = new((byte)(active + 1), x, y, stages[active].Z);
        return new((byte)(active + 1), stages);
    }

    internal static RazerHidDpiStages Add(RazerHidDeviceViewModel mouse, int x, int y)
    {
        var table = Capture(mouse);
        return new(table.ActiveStage, [.. table.Stages, new((byte)(table.Stages.Count + 1), x, y, table.Active.Z)]);
    }

    internal static RazerHidDpiStages Remove(RazerHidDeviceViewModel mouse, RazerHidDpiStageRowViewModel row)
    {
        var active = mouse.ActiveDpiStage - 1;
        if (mouse.DpiStages.IndexOf(row) <= active) active = Math.Max(0, active - 1);
        var stages = mouse.DpiStages.Where(candidate => !ReferenceEquals(candidate, row))
            .Select((candidate, index) => new RazerHidDpiStage((byte)(index + 1), candidate.X, candidate.Y, candidate.Z)).ToArray();
        return new((byte)(active + 1), stages);
    }

    internal static RazerHidDpiStages? Remembered(ViperDpiStagesProfile? profile, int maximum)
    {
        if (profile?.RememberedStages is not { Count: >= 2 and <= 5 } stages ||
            profile.RememberedActiveStage < 1 || profile.RememberedActiveStage > stages.Count ||
            stages.Where((stage, index) => stage.Number != index + 1 ||
                stage.X < 100 || stage.Y < 100 || stage.X > maximum || stage.Y > maximum).Any()) return null;
        return new(profile.RememberedActiveStage,
            stages.Select(stage => new RazerHidDpiStage(stage.Number, stage.X, stage.Y, stage.Z)).ToArray());
    }

    internal static ViperDpiStagesProfile ToProfile(RazerHidDpiStages table, RazerHidDpiStages? remembered, bool sync) => new()
    {
        ActiveStage = table.ActiveStage, SynchronizeActiveDpi = sync,
        Stages = ToDpiStageProfiles(table), RememberedActiveStage = remembered?.ActiveStage ?? 0,
        RememberedStages = ToDpiStageProfiles(remembered),
    };

    private static List<ViperDpiStageProfile> ToDpiStageProfiles(RazerHidDpiStages? state) =>
        state?.Stages.Select(stage => new ViperDpiStageProfile
            { Number = stage.Number, X = stage.X, Y = stage.Y, Z = stage.Z }).ToList() ?? [];
}
