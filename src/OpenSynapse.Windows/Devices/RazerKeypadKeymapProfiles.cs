using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Converts between persisted host keymaps and the live keypad runtime. The fixed
/// product check keeps the multi-keymap feature on Tartarus Pro (0244), the only
/// host keypad whose original bundle defines this command surface.
/// </summary>
public static class RazerKeypadKeymapProfiles
{
    public static bool SupportsKeymaps(ushort productId) =>
        productId == RazerKeypadInputCatalog.ProductId;

    public static RazerKeypadKeymapSet? FromSettings(
        KeyboardProfileSettings? settings,
        ushort productId)
        => FromSettings(settings, null, productId);

    public static RazerKeypadKeymapSet? FromSettings(
        KeyboardProfileSettings? settings,
        IReadOnlyDictionary<string, DeviceSettingValue>? extras,
        ushort productId)
    {
        if (!SupportsKeymaps(productId))
        {
            return null;
        }

        var gamepadProfile = RazerKeypadGamepadProfiles.Decode(extras);
        var bindingsByKeymap = gamepadProfile.Bindings
            .GroupBy(binding => binding.KeymapId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);

        RazerKeypadKeymapDefinition[] definitions;
        if (settings?.Keymaps is { Count: > 0 } keymaps)
        {
            definitions = keymaps.Select(keymap =>
            {
                var assignments = RazerHidDeviceService.ToKeypadAssignments(
                    keymap.ButtonMappings ?? [], productId).ToList();
                var map = assignments.ToDictionary(item => (item.ButtonId, item.Mode));
                var bindings = bindingsByKeymap.GetValueOrDefault(keymap.Id) ?? [];
                foreach (var binding in bindings)
                {
                    map[(binding.ButtonId, binding.Mode)] = binding.ToAssignment();
                }

                return new RazerKeypadKeymapDefinition(
                    keymap.Id,
                    keymap.Name ?? keymap.Id,
                    map.Values.ToArray(),
                    bindings.Select(binding => binding.Copy() with { KeymapId = keymap.Id }).ToArray());
            }).ToArray();
        }
        else if (bindingsByKeymap.Count > 0)
        {
            definitions = bindingsByKeymap
                .Select(pair => new RazerKeypadKeymapDefinition(
                    pair.Key,
                    pair.Key,
                    pair.Value.Select(binding => binding.ToAssignment()).ToArray(),
                    pair.Value.Select(binding => binding.Copy() with { KeymapId = pair.Key }).ToArray()))
                .ToArray();
        }
        else
        {
            return null;
        }

        var active = settings?.ActiveKeymapId;
        if (!string.IsNullOrWhiteSpace(active) &&
            definitions.All(item => !string.Equals(item.Id, active, StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                $"The active keymap '{active}' is not present in the saved keymap list.");
        }
        return new RazerKeypadKeymapSet(definitions, active ?? definitions[0].Id);
    }

    public static void WriteToSettings(
        KeyboardProfileSettings settings,
        RazerKeypadKeymapSet keymaps)
    {
        WriteKeymapsToSettings(settings, keymaps);
    }

    public static void WriteToSettings(
        DeviceProfileSettings settings,
        RazerKeypadKeymapSet keymaps)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var gamepadProfile = RazerKeypadGamepadProfiles.Decode(settings.Extras);
        var existing = gamepadProfile.Bindings
            .GroupBy(binding => binding.KeymapId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key,
                group => group.ToDictionary(binding => (binding.ButtonId, binding.Mode)),
                StringComparer.Ordinal);
        var normalized = keymaps.Keymaps.Select(definition =>
        {
            var previous = existing.GetValueOrDefault(definition.Id);
            var bindings = new Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>();
            foreach (var assignment in definition.Assignments)
            {
                if (!RazerKeypadInputCatalog.IsHostGamepadFunction(assignment.FunctionId)) continue;
                var key = (assignment.ButtonId, assignment.Mode);
                if (previous is not null &&
                    previous.TryGetValue(key, out var saved) &&
                    RazerKeypadGamepadActions.MatchesAssignment(saved, assignment))
                {
                    bindings[key] = saved.Copy() with { KeymapId = definition.Id };
                }
                else
                {
                    bindings[key] = RazerKeypadGamepadActions.FromAssignment(assignment, definition.Id);
                }
            }

            return definition with { GamepadBindings = bindings.Values.ToArray() };
        }).ToArray();
        var prepared = new RazerKeypadKeymapSet(normalized, keymaps.ActiveKeymapId);
        WriteKeymapsToSettings(settings.Keyboard, prepared);
        RazerKeypadGamepadProfiles.WriteToSettings(
            settings, RazerKeypadGamepadProfiles.FromKeymaps(prepared.Keymaps));
    }

    private static void WriteKeymapsToSettings(
        KeyboardProfileSettings settings,
        RazerKeypadKeymapSet keymaps)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(keymaps);
        if (keymaps.Keymaps.Count == 0)
        {
            throw new ArgumentException("A keypad keymap set cannot be empty.", nameof(keymaps));
        }

        var active = keymaps.ActiveKeymapId;
        var activeDefinition = string.IsNullOrWhiteSpace(active)
            ? keymaps.Keymaps[0]
            : keymaps.Keymaps.FirstOrDefault(item => string.Equals(item.Id, active, StringComparison.Ordinal))
                ?? throw new ArgumentException(
                    $"The active keymap '{active}' is not in the keymap set.", nameof(keymaps));
        settings.Keymaps = keymaps.Keymaps
            .Select(definition => new KeyboardKeymapProfile
            {
                Id = definition.Id,
                Name = definition.Name,
                ButtonMappings = definition.Assignments.Select(ToProfileMapping).ToList(),
            })
            .ToList();
        settings.ActiveKeymapId = activeDefinition.Id;
        settings.ButtonMappings = activeDefinition.Assignments.Select(ToProfileMapping).ToList();
    }

    private static ButtonMappingProfile ToProfileMapping(RazerHidButtonAssignment assignment) => new()
    {
        ButtonId = assignment.ButtonId,
        Mode = assignment.Mode,
        FunctionId = assignment.FunctionId,
        FunctionData = assignment.Data.ToList(),
        AnalogActuationThreshold = assignment.Actuation?.Press,
        AnalogReleaseThreshold = assignment.Actuation?.Release,
    };
}
