namespace OpenSynapse.Windows.Devices;

/// <summary>
/// One physical keyboard or mouse publishes a wired and a 2.4 GHz product id. When the
/// cable is connected both enumerate, so the device list collapses a genuine pair.
/// </summary>
internal static class RazerHidDeviceConnectionSiblings
{
    public static RazerHidDeviceConnection[] Collapse(RazerHidDeviceConnection[] connections) =>
        connections
            .GroupBy(
                connection => BaseDeviceName(connection.Definition.DisplayName),
                StringComparer.OrdinalIgnoreCase)
            .SelectMany(CollapsePairs)
            .ToArray();

    private static IEnumerable<RazerHidDeviceConnection> CollapsePairs(IGrouping<string, RazerHidDeviceConnection> group)
    {
        if (group.Count() == 1) return group;
        var wired = group.Where(c => c.Definition.DisplayName.EndsWith(" (Wired)", StringComparison.OrdinalIgnoreCase)).ToList();
        var wireless = group.Where(c => c.Definition.DisplayName.EndsWith(" (Wireless)", StringComparison.OrdinalIgnoreCase)).ToList();
        if (wired.Count == 0 || wireless.Count == 0) return group;

        // Consume each endpoint at most once. Prefer exact matches before falling back
        // to an unambiguous single pair with a sleeping receiver or an unread edition.
        var hidden = new HashSet<RazerHidDeviceConnection>();
        foreach (var cable in wired.ToArray())
        {
            if (cable.EditionId is not { } edition ||
                wireless.FirstOrDefault(c => c.EditionId == edition) is not { } receiver) continue;
            hidden.Add(!cable.IsReady && receiver.IsReady ? cable : receiver);
            wired.Remove(cable);
            wireless.Remove(receiver);
        }
        if (wired.Count == 1 && wireless.Count == 1 && (wired[0].EditionId is null || wireless[0].EditionId is null))
        {
            var cable = wired[0];
            var receiver = wireless[0];
            var preferReceiver = receiver.IsReady && (!cable.IsReady ||
                (cable.EditionId is null && receiver.EditionId is not null));
            hidden.Add(preferReceiver ? cable : receiver);
        }
        return group.Where(c => !hidden.Contains(c));
    }

    private static string BaseDeviceName(string displayName) =>
        displayName.EndsWith(" (Wired)", StringComparison.OrdinalIgnoreCase)
            ? displayName[..^" (Wired)".Length]
            : displayName.EndsWith(" (Wireless)", StringComparison.OrdinalIgnoreCase)
                ? displayName[..^" (Wireless)".Length]
                : displayName;
}
