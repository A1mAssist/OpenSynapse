namespace OpenSynapse.Core.Profiles;

public sealed record DeviceApplicationRuleMigrationResult(
    DeviceApplicationRuleDocument Document,
    int Added,
    bool Completed);

public static class DeviceApplicationRuleMigration
{
    public static async Task<DeviceApplicationRuleMigrationResult> MigrateAsync(
        DeviceApplicationRuleStore store,
        ProfileDocument profiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(profiles);
        var document = await store.LoadAsync(cancellationToken);
        var result = Migrate(document, profiles);
        if (!ReferenceEquals(result.Document, document))
        {
            await store.SaveAsync(result.Document, cancellationToken);
        }

        return result;
    }

    public static DeviceApplicationRuleMigrationResult Migrate(
        DeviceApplicationRuleDocument document,
        ProfileDocument profiles)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(profiles);
        DeviceApplicationRuleCatalog.Validate(document);
        if (document.ApplicationBindingMigrationVersion == 1)
            return new(document, 0, true);

        var pending = document.PendingBindings.ToList();
        foreach (var binding in profiles.ApplicationBindings)
        {
            if (string.IsNullOrWhiteSpace(binding.Key) || string.IsNullOrWhiteSpace(binding.Value) ||
                !profiles.Profiles.TryGetValue(binding.Value, out _))
            {
                continue;
            }

            var path = DeviceApplicationRuleCatalog.NormalizePath(binding.Key);
            var profile = profiles.Profiles.Keys.First(name =>
                StringComparer.OrdinalIgnoreCase.Equals(name, binding.Value));
            if (!pending.Any(item => DeviceApplicationRuleCatalog.PathsEqual(item.ExecutablePath, path) &&
                    StringComparer.OrdinalIgnoreCase.Equals(item.ProfileName, profile)))
            {
                pending.Add(new(path, profile));
            }
        }

        var result = document;
        var added = 0;
        foreach (var binding in pending)
        {
            if (!profiles.Profiles.ContainsKey(binding.ProfileName) ||
                result.Rules.Any(rule => DeviceApplicationRuleCatalog.PathsEqual(
                    rule.ExecutablePath, binding.ExecutablePath)))
            {
                continue;
            }

            result = DeviceApplicationRuleCatalog.AddOrUpdate(result,
                new DeviceApplicationRule(Guid.NewGuid().ToString("N"),
                    binding.ProfileName, binding.ExecutablePath, true));
            added++;
        }

        IReadOnlyList<PendingDeviceApplicationBinding> remaining = pending
            .Where(binding => !profiles.Profiles.ContainsKey(binding.ProfileName))
            .ToArray();
        if (added == 0 && remaining.SequenceEqual(document.PendingBindings))
        {
            return new(document, 0, remaining.Count == 0);
        }

        result = result with
        {
            PendingBindings = remaining,
            ApplicationBindingMigrationVersion = remaining.Count == 0 ? 1 : 0,
        };
        return new(result, added, result.PendingBindings.Count == 0);
    }
}
