using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

/// <summary>
/// Persists the selected interface font separately from behavior.json so a
/// damaged presentation preference cannot block device or notification settings.
/// An empty value selects the bundled Titillium Web faces.
/// </summary>
internal static class AppUiFontSettings
{
    public const string BuiltInFamily = "";
    public const int MaximumFamilyNameLength = 128;

    private static readonly string SettingsPath = AppDataPaths.Combine("ui-font.txt");

    public static string Load()
    {
        try
        {
            return Normalize(File.Exists(SettingsPath) ? File.ReadAllText(SettingsPath) : BuiltInFamily);
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return BuiltInFamily;
        }
    }

    public static void Save(string? family)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, Normalize(family));
    }

    internal static string Normalize(string? family)
    {
        if (string.IsNullOrWhiteSpace(family)) return BuiltInFamily;
        var trimmed = family.Trim();
        return trimmed.Length > MaximumFamilyNameLength || trimmed.Any(char.IsControl)
            ? BuiltInFamily
            : trimmed;
    }
}
