using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Core.Profiles;

/// <summary>The existing viper fields are a storage contract, not part of the device protocol.</summary>
public static class PackDpiProfiles
{
    public static PackStageTable Snapshot(this ViperDpiStagesProfile profile) =>
        new(profile.ActiveStage, [.. profile.Stages.Select(Row)]);

    public static PackStageTable? Remembered(this ViperDpiStagesProfile profile) => profile.RememberedStages.Count == 0
        ? null : new(profile.RememberedActiveStage, [.. profile.RememberedStages.Select(Row)]);

    public static ViperDpiStagesProfile ToProfile(this PackStageTable table, PackStageTable? remembered = null)
    {
        if (table.Stages.Length > 1) remembered = table;
        return new()
        {
            ActiveStage = table.ActiveStage,
            SynchronizeActiveDpi = true,
            Stages = table.Stages.Select(SavedRow).ToList(),
            RememberedActiveStage = remembered?.ActiveStage ?? 0,
            RememberedStages = remembered?.Stages.Select(SavedRow).ToList() ?? [],
        };
    }

    private static PackDpiStage Row(ViperDpiStageProfile row) => new(row.Number, row.X, row.Y, row.Z);
    private static ViperDpiStageProfile SavedRow(PackDpiStage row) => new() { Number = row.Number, X = row.X, Y = row.Y, Z = row.Z };
}
