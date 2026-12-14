using OpenSynapse.Core.Lighting;

namespace OpenSynapse.Core.Profiles;

/// <summary>One immutable Studio effect, including its layers, placements and output scope.</summary>
public sealed record ProfileStudioLighting(bool Enabled, string? Title = null, string? ProjectJson = null)
{
    public static ProfileStudioLighting Capture(StudioProfile profile)
    {
        var project = new StudioProject { Name = profile.Title, SelectedProfileId = profile.Id };
        project.Profiles.Add(profile);
        return new(true, profile.Title, StudioProjectCodec.Serialize(project));
    }

    public StudioProfile? OpenEffect()
    {
        if (!Enabled) return null;
        if (string.IsNullOrWhiteSpace(ProjectJson))
            throw new InvalidOperationException("Missing Lighting Studio effect.");
        return StudioProjectCodec.Deserialize(ProjectJson).SelectedProfile;
    }
}

/// <summary>Studio has a single output session, even when a rule applies to many devices.</summary>
public readonly record struct StudioLightingTarget(string? RuleId, string ProfileName,
    ProfileStudioLighting? Lighting)
{
    public bool IsRule => RuleId is not null;
    public bool PlaysEffect => Lighting?.Enabled == true;

    public static StudioLightingTarget? Resolve(ProfileDocument document, DeviceApplicationRule? foreground,
        bool manualOverride = false)
    {
        if (foreground is { Enabled: true, ApplyLighting: true } &&
            document.Profiles.TryGetValue(foreground.ProfileName, out var selected))
        {
            if (manualOverride) return null;
            return new(foreground.Id, foreground.ProfileName, selected.StudioLighting);
        }

        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var active) &&
            active.StudioLighting is not null)
            return new(null, document.ActiveProfileName, active.StudioLighting);
        return null;
    }
}
