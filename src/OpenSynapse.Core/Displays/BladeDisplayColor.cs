namespace OpenSynapse.Core.Displays;

public sealed record DisplayColorProfile(string Id, string Name, bool IsFactory, string? FileName = null);

public enum BladeDisplayColorState
{
    Ready,
    IccOnly,
    NoProfiles,
    ComponentMissing,
    CalibrationMissing,
    HdrEnabled,
    Unsupported,
    NoInternalDisplay,
    Failed,
}

public sealed record BladeDisplayColorSnapshot(
    string DisplayKey,
    IReadOnlyList<DisplayColorProfile> Profiles,
    string? CurrentProfileId,
    BladeDisplayColorState State,
    bool CanRestoreCalibration,
    bool CanInstallComponent,
    string? Error = null);
