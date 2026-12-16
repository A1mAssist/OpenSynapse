namespace OpenSynapse.Core.Profiles;

public sealed class MouseLightingPowerProfile
{
    public bool OffWhenDisplayOff { get; set; } = true;
    public bool IdleEnabled { get; set; }
    public int IdleMinutes { get; set; } = 3;

    public MouseLightingPowerProfile Clone() => new()
    {
        OffWhenDisplayOff = OffWhenDisplayOff,
        IdleEnabled = IdleEnabled,
        IdleMinutes = IdleMinutes,
    };

    public void Validate()
    {
        if (IdleMinutes is < 1 or > 15)
            throw new InvalidDataException("Lighting idle time must be between 1 and 15 minutes.");
    }

    public bool ShouldTurnOff(bool displayAvailable, TimeSpan idle) =>
        OffWhenDisplayOff && !displayAvailable || IdleEnabled && idle >= TimeSpan.FromMinutes(IdleMinutes);
}

public enum MouseSmartDimmingMode
{
    Off,
    Quarter,
    Half,
}

public sealed class MouseSmartDimmingProfile
{
    public bool Enabled { get; set; } = true;
    public MouseSmartDimmingMode Mode { get; set; } = MouseSmartDimmingMode.Quarter;

    public MouseSmartDimmingProfile Clone() => new()
    {
        Enabled = Enabled,
        Mode = Mode,
    };

    public void Validate()
    {
        if (!Enum.IsDefined(Mode))
        {
            throw new InvalidDataException("Mouse smart dimming mode is not recognized.");
        }
    }
}

public sealed class MouseHapticBrowserModeProfile
{
    public const int MaximumApplications = 64;

    public bool Enabled { get; set; }
    public bool HighResolutionScrolling { get; set; }
    public List<string> ApplicationPaths { get; set; } = [];

    public MouseHapticBrowserModeProfile Clone() => new()
    {
        Enabled = Enabled,
        HighResolutionScrolling = HighResolutionScrolling,
        ApplicationPaths = [.. ApplicationPaths],
    };

    public void Validate()
    {
        if (ApplicationPaths is null)
        {
            throw new InvalidDataException("Haptic browser application list cannot be null.");
        }

        if (ApplicationPaths.Count > MaximumApplications)
        {
            throw new InvalidDataException(
                $"Haptic browser mode accepts at most {MaximumApplications} applications.");
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in ApplicationPaths)
        {
            var normalized = MouseApplicationIdentity.Normalize(path);
            if (normalized.Length == 0 || normalized.Length > 520)
            {
                throw new InvalidDataException(
                    "Haptic browser application paths must be non-empty executable paths.");
            }

            if (!seen.Add(normalized))
            {
                throw new InvalidDataException("Haptic browser application paths must be unique.");
            }
        }
    }
}

public static class MouseApplicationIdentity
{
    public static string Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var value = path.Trim().Trim('"').Replace('/', '\\');
        if (value.Length == 0)
        {
            return string.Empty;
        }

        try
        {
            if (Path.IsPathFullyQualified(value))
            {
                value = Path.GetFullPath(value);
            }
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }

        return value.ToString().ToLowerInvariant();
    }

    public static bool Matches(string? configuredPath, string? foregroundPath)
    {
        var configured = Normalize(configuredPath);
        var foreground = Normalize(foregroundPath);
        if (configured.Length == 0 || foreground.Length == 0)
        {
            return false;
        }

        if (Path.IsPathFullyQualified(configured) && Path.IsPathFullyQualified(foreground))
        {
            return StringComparer.OrdinalIgnoreCase.Equals(configured, foreground);
        }

        // Razer's application list also permits a bare executable name. Preserve its
        // original spaces/case-insensitive basename semantics for those entries.
        return StringComparer.OrdinalIgnoreCase.Equals(
            NormalizeBasename(configured),
            NormalizeBasename(foreground));
    }

    private static string NormalizeBasename(string path)
    {
        var separator = path.LastIndexOf('\\');
        var basename = separator >= 0 ? path[(separator + 1)..] : path;
        return basename.Replace(" ", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
    }
}
