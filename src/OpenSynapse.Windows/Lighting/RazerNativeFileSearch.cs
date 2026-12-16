namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Finds only exact or _v{version} named copies of an installed Razer native
/// component. Kept private to the independent lighting transport adapters so
/// they do not depend on unrelated device services.
/// </summary>
internal static class RazerNativeFileSearch
{
    public static string? FindDll(string dllName, IEnumerable<string> roots)
    {
        if (string.IsNullOrWhiteSpace(dllName))
        {
            return null;
        }

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
        };
        foreach (var root in roots
                     .Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var exact = Path.Combine(root, dllName);
                if (File.Exists(exact))
                {
                    return exact;
                }

                var installed = Directory.EnumerateFiles(root, dllName, options).FirstOrDefault();
                if (installed is not null)
                {
                    return installed;
                }

                var prefix = Path.GetFileNameWithoutExtension(dllName) + "_v";
                var versioned = Directory.EnumerateFiles(root, prefix + "*.dll", options)
                    .Select(path => (
                        Path: path,
                        Version: Version.TryParse(
                            Path.GetFileNameWithoutExtension(path)[prefix.Length..],
                            out var version)
                            ? version
                            : null))
                    .Where(item => item.Version is not null)
                    .OrderByDescending(item => item.Version)
                    .FirstOrDefault();
                if (versioned.Path is not null)
                {
                    return versioned.Path;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return null;
    }
}
