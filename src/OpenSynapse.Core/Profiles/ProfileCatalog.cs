using OpenSynapse.Core.Macros;

namespace OpenSynapse.Core.Profiles;

public static class ProfileCatalog
{
    public const string DefaultProfileName = "Default";

    public static IReadOnlyList<string> GetNames(ProfileDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.EnsureProfileCatalog();
        return document.Profiles.Keys.OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    /// <summary>
    /// The profile a navigation action moves to, following the profile list order.
    /// Next/Previous stop at the ends; CycleUp/CycleDown wrap around.
    /// </summary>
    public static string? Navigate(ProfileDocument document, ProfileSwitchKind kind)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (kind == ProfileSwitchKind.Specific) return null;
        var names = GetNames(document);
        if (names.Count < 2) return null;

        var currentIndex = -1;
        for (var index = 0; index < names.Count; index++)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(names[index], document.ActiveProfileName))
            {
                currentIndex = index;
                break;
            }
        }
        if (currentIndex < 0) currentIndex = 0;

        return kind switch
        {
            ProfileSwitchKind.Next when currentIndex + 1 < names.Count => names[currentIndex + 1],
            ProfileSwitchKind.Previous when currentIndex > 0 => names[currentIndex - 1],
            ProfileSwitchKind.CycleUp => names[(currentIndex + 1) % names.Count],
            ProfileSwitchKind.CycleDown => names[(currentIndex - 1 + names.Count) % names.Count],
            _ => null,
        };
    }

    public static void Select(ProfileDocument document, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        var normalized = NormalizeName(name);
        document.EnsureProfileCatalog();
        if (!document.Profiles.ContainsKey(normalized))
        {
            throw new KeyNotFoundException($"Profile '{normalized}' does not exist.");
        }

        document.ActiveProfileName = normalized;
        document.EnsureProfileCatalog();
    }

    public static void Create(ProfileDocument document, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        var normalized = NormalizeName(name);
        document.EnsureProfileCatalog();
        EnsureUnique(document, normalized);
        var profile = new ProfileDefinition();
        document.Profiles.Add(normalized, profile);
        // A new profile starts with every macro available, unbound, instead of
        // an empty list that would force the user to record it again.
        MacroLibrary.Seed(document, profile);
    }

    public static void Clone(ProfileDocument document, string sourceName, string destinationName)
    {
        ArgumentNullException.ThrowIfNull(document);
        var source = NormalizeName(sourceName);
        var destination = NormalizeName(destinationName);
        document.EnsureProfileCatalog();
        if (!document.Profiles.TryGetValue(source, out var sourceProfile))
        {
            throw new KeyNotFoundException($"Profile '{source}' does not exist.");
        }

        EnsureUnique(document, destination);
        document.Profiles.Add(destination, sourceProfile.Clone());
    }

    public static void Rename(ProfileDocument document, string currentName, string newName)
    {
        ArgumentNullException.ThrowIfNull(document);
        var current = NormalizeName(currentName);
        var replacement = NormalizeName(newName);
        document.EnsureProfileCatalog();
        if (!document.Profiles.TryGetValue(current, out var profile))
        {
            throw new KeyNotFoundException($"Profile '{current}' does not exist.");
        }
        if (!StringComparer.Ordinal.Equals(current, replacement))
        {
            if (!StringComparer.OrdinalIgnoreCase.Equals(current, replacement))
                EnsureUnique(document, replacement);
            document.Profiles.Remove(current);
            document.Profiles[replacement] = profile;
            foreach (var path in document.ApplicationBindings
                         .Where(binding => StringComparer.OrdinalIgnoreCase.Equals(binding.Value, current))
                         .Select(binding => binding.Key)
                         .ToArray())
            {
                document.ApplicationBindings[path] = replacement;
            }
        }

        foreach (var macro in document.Profiles.Values.SelectMany(item => item.SystemMacros))
        {
            if (ProfileSwitchActionCatalog.TargetOf(macro.Id) is { } target &&
                StringComparer.OrdinalIgnoreCase.Equals(target, current))
            {
                macro.Id = ProfileSwitchActionCatalog.MacroId(replacement);
                macro.Name = replacement;
            }
        }

        if (StringComparer.OrdinalIgnoreCase.Equals(document.ActiveProfileName, current))
        {
            document.ActiveProfileName = replacement;
            document.EnsureProfileCatalog();
        }
    }

    public static void Delete(ProfileDocument document, string name)
    {
        ArgumentNullException.ThrowIfNull(document);
        var normalized = NormalizeName(name);
        document.EnsureProfileCatalog();
        if (document.Profiles.Count == 1)
        {
            throw new InvalidOperationException("The last profile cannot be deleted.");
        }
        if (!document.Profiles.Remove(normalized))
        {
            throw new KeyNotFoundException($"Profile '{normalized}' does not exist.");
        }
        foreach (var path in document.ApplicationBindings
                     .Where(binding => StringComparer.OrdinalIgnoreCase.Equals(binding.Value, normalized))
                     .Select(binding => binding.Key)
                     .ToArray())
        {
            document.ApplicationBindings.Remove(path);
        }
        if (StringComparer.OrdinalIgnoreCase.Equals(document.ActiveProfileName, normalized))
        {
            document.ActiveProfileName = document.Profiles.Keys.First();
            document.EnsureProfileCatalog();
        }
    }

    private static void EnsureUnique(ProfileDocument document, string name)
    {
        if (document.Profiles.ContainsKey(name))
        {
            throw new InvalidOperationException($"Profile '{name}' already exists.");
        }
    }

    public static string ValidateName(string name) => NormalizeName(name);

    private static string NormalizeName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var normalized = name.Trim();
        if (normalized.Length > 64 || normalized.Any(char.IsControl) ||
            normalized.IndexOfAny(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
        {
            throw new ArgumentException("Profile name contains unsupported characters or is too long.", nameof(name));
        }

        return normalized;
    }
}
