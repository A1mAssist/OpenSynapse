using OpenSynapse.Core.Macros;

namespace OpenSynapse.Core.Profiles;

/// <summary>Transfers selected profiles without replacing unrelated settings or macro payloads.</summary>
public static class ProfileTransfer
{
    public static ProfileDocument Export(ProfileDocument source, string name)
    {
        var result = source.Clone();
        if (!result.Profiles.ContainsKey(name)) throw new KeyNotFoundException(name);
        result.Profiles = new(StringComparer.OrdinalIgnoreCase) { [name] = result.Profiles[name] };
        result.ApplicationBindings.Clear();
        ProfileCatalog.Select(result, name);
        var macros = result.Profiles[name].Macros;
        var used = macros.Where(macro => macro.AllTriggers.Any() || macro.SoftwareBinding is not null)
            .Select(macro => macro.Id).ToHashSet(StringComparer.Ordinal);
        used.UnionWith(MonitorStandSettings(result.Profiles[name]).Select(stand => stand.MacroId).OfType<string>());
        var pending = new Queue<string>(used);
        while (pending.TryDequeue(out var id))
        {
            if (macros.FirstOrDefault(macro => macro.Id == id) is not { } macro) continue;
            foreach (var step in MacroStepTree.Enumerate(macro.Steps))
                if (step.MacroId is { } reference && used.Add(reference)) pending.Enqueue(reference);
        }
        macros.RemoveAll(macro => !used.Contains(macro.Id));
        result.MacroLibrary.RemoveAll(macro => !used.Contains(macro.Id));
        return result;
    }

    public static ProfileDocument Merge(ProfileDocument current, ProfileDocument imported,
        IReadOnlyDictionary<string, string> names, bool replace)
    {
        if (names.Count == 0) throw new ArgumentException("Select at least one profile.", nameof(names));
        var result = current.Clone();
        var incoming = imported.Clone();
        var destinations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var profileNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (source, destination) in names)
        {
            if (!incoming.Profiles.ContainsKey(source)) throw new KeyNotFoundException(source);
            var name = ProfileCatalog.ValidateName(destination);
            if (!destinations.Add(name) || (!replace && result.Profiles.ContainsKey(name)))
                throw new InvalidOperationException($"Profile '{name}' already exists.");
            profileNames.Add(source, name);
        }

        // Imported macro ids belong to another library; rewrite their references together.
        var macros = names.Keys.SelectMany(name => incoming.Profiles[name].Macros)
            .GroupBy(macro => macro.Id, StringComparer.Ordinal).Select(group => group.First()).ToArray();
        if (result.MacroLibrary.Count + macros.Length > MacroLibrary.MaxMacros)
            throw new InvalidOperationException($"The combined macro library exceeds {MacroLibrary.MaxMacros} macros.");
        var ids = macros.ToDictionary(macro => macro.Id, _ => Guid.NewGuid().ToString("N"), StringComparer.Ordinal);
        foreach (var source in names.Keys)
        {
            var profile = incoming.Profiles[source];
            foreach (var macro in profile.Macros)
            {
                macro.Id = ids[macro.Id];
            }
            RewriteMacroReferences(profile, ids);
            foreach (var macro in profile.SystemMacros)
            {
                if (ProfileSwitchActionCatalog.TargetOf(macro.Id) is { } target &&
                    profileNames.TryGetValue(target, out var replacement))
                {
                    macro.Id = ProfileSwitchActionCatalog.MacroId(replacement);
                    macro.Name = replacement;
                }
            }
            result.Profiles[profileNames[source]] = profile;
        }
        // Preserve the user's current selection; importing does not activate a profile.
        result.EnsureProfileCatalog();
        MacroLibrary.NormalizeOnSave(result);
        return result;
    }

    internal static void RewriteMacroReferences(ProfileDefinition profile, IReadOnlyDictionary<string, string> ids)
    {
        foreach (var step in profile.Macros.Concat(profile.SystemMacros).SelectMany(macro => MacroStepTree.Enumerate(macro.Steps)))
            if (step.MacroId is { } reference && ids.TryGetValue(reference, out var replacement))
                step.MacroId = replacement;
        foreach (var stand in MonitorStandSettings(profile))
            if (stand.MacroId is { } reference && ids.TryGetValue(reference, out var replacement))
                stand.MacroId = replacement;
    }

    internal static IEnumerable<MonitorStandProfileSettings> MonitorStandSettings(ProfileDefinition profile) =>
        new[] { profile.Global.MonitorStand, profile.PluggedIn.MonitorStand,
            profile.OnBattery.MonitorStand, profile.LowPowerAdapter.MonitorStand }
        .Concat(profile.Devices.Values.Select(device => device.MonitorStand));
}
