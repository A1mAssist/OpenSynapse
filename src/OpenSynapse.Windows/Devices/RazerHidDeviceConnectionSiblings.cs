using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// One physical keyboard or mouse publishes a wired and a 2.4 GHz product id. When the
/// cable is connected both enumerate, so the device list collapses a genuine pair.
/// </summary>
internal static class RazerHidDeviceConnectionSiblings
{
    internal static bool ConnectionMatches(RazerHidDeviceConnection previous, RazerHidDeviceConnection current) =>
        !previous.IsDisconnected && !current.IsDisconnected && previous.IsSameEndpoint(current) &&
        StringComparer.OrdinalIgnoreCase.Equals(previous.MouseSerial, current.MouseSerial) &&
        previous.Definition.ProductId == current.Definition.ProductId &&
        previous.EditionId == current.EditionId &&
        previous.UsesHostKeyboard == current.UsesHostKeyboard &&
        StringComparer.Ordinal.Equals(previous.DisplayName, current.DisplayName) &&
        previous.EndpointState == current.EndpointState &&
        previous.Capabilities.SetEquals(current.Capabilities) &&
        StringComparer.Ordinal.Equals(previous.Error, current.Error);

    internal static RazerHidDeviceConnection? ResolveMouseConnection(
        IReadOnlyList<RazerHidDeviceConnection> connections, DeviceDescriptor descriptor)
    {
        var matches = connections.Where(c => !c.IsDisconnected && c.Definition.Category == DeviceCategory.Mouse &&
            c.Definition.ProductId == descriptor.ProductId && StringComparer.OrdinalIgnoreCase.Equals(c.ToDescriptor().Id, descriptor.Id) &&
            (string.IsNullOrWhiteSpace(descriptor.InstanceId) || StringComparer.OrdinalIgnoreCase.Equals(c.InstanceId, descriptor.InstanceId)))
            .Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    // Only the device's feature report can identify a paired mouse. Windows can return the receiver's serial.
    internal static async Task ReadMouseSerialsAsync(RazerHidDeviceService service, RazerHidDeviceConnection[] discovered,
        CancellationToken token)
    {
        foreach (var mouse in discovered)
        {
            var definition = mouse.Definition;
            if (definition.Category != DeviceCategory.Mouse || !mouse.IsReady || service.IsCalibrationLinkDown(mouse) ||
                RazerPeripheralFirmwareMaintenance.IsMaintained(definition.ProductId, mouse.InstanceId) ||
                !(definition.HasReceiverIndicator || mouse.InstanceId.Contains("#linked-", StringComparison.OrdinalIgnoreCase) ||
                  RazerHidDeviceCatalog.BuiltIn.Devices.Any(other => IsSibling(definition.ProductId, other.ProductId)))) continue;
            mouse.MouseSerial = await service.ReadOptionalSerialAsync(mouse, token).ConfigureAwait(false);
        }
    }

    private static bool IsSibling(ushort pid, ushort other) => pid != other &&
        RazerProductAliases.Canonical(pid) == RazerProductAliases.Canonical(other);

    internal static RazerHidDeviceConnection[] Reconcile(RazerHidDeviceConnection[] previous,
        RazerHidDeviceConnection[] discovered, MachineSettings machine, out bool changed)
    {
        changed = false;
        var serials = machine.MouseSerialsByDeviceKey;
        foreach (var mouse in discovered.Where(c => WindowsHidDiscovery.IsUsableSerial(c.MouseSerial)))
        {
            // Re-pairing does not change the receiver's path. Keep the old mouse's profile intact.
            var endpoint = ProfileResolver.GetDeviceKey(mouse.ToDescriptor());
            var key = endpoint;
            for (var i = 2; serials.TryGetValue(key, out var serial) &&
                !StringComparer.OrdinalIgnoreCase.Equals(serial, mouse.MouseSerial); i++)
                key = $"{endpoint}:paired-{i}";
            mouse.PairedDpiKey = key == endpoint ? null : key;
            if (StringComparer.OrdinalIgnoreCase.Equals(serials.GetValueOrDefault(key), mouse.MouseSerial)) continue;
            serials[key] = mouse.MouseSerial!;
            changed = true;
        }

        static bool TracksSession(RazerHidDeviceConnection device) => device.Definition.Category == DeviceCategory.Mouse ||
            RazerHidDeviceService.UsesOnboardProfilePointer(device.Definition.ProductId);
        var current = Collapse(discovered);
        for (var i = 0; i < current.Length; i++)
        {
            if (!TracksSession(current[i])) continue;
            var mouse = current[i] = previous.FirstOrDefault(old => ConnectionMatches(old, current[i])) ?? current[i];
            if (mouse.Definition.Category != DeviceCategory.Mouse) continue;
            mouse.DpiSiblingKey = null;
            if (!WindowsHidDiscovery.IsUsableSerial(mouse.MouseSerial)) continue;
            var own = mouse.PairedDpiKey ?? ProfileResolver.GetDeviceKey(mouse.ToDescriptor());
            var matches = serials.Where(entry => !StringComparer.OrdinalIgnoreCase.Equals(entry.Key, own) &&
                StringComparer.OrdinalIgnoreCase.Equals(entry.Value, mouse.MouseSerial)).Take(2).ToArray();
            if (matches.Length == 1 && matches[0].Key.Split(':', 3) is ["1532", var product, { Length: > 0 }] &&
                ushort.TryParse(product, System.Globalization.NumberStyles.HexNumber, null, out var other) &&
                IsSibling(mouse.Definition.ProductId, other)) mouse.DpiSiblingKey = matches[0].Key;
        }
        foreach (var old in previous.Where(c => TracksSession(c) && !current.Contains(c)))
        {
            old.IsDisconnected = true;
            old.ForgetDpi();
        }
        return current;
    }

    internal static string? DpiFallbackKey(this RazerHidDeviceConnection connection, ProfileDefinition active)
    {
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        if (connection.DpiSiblingKey is { } other && !ProfileDeviceBindings.IsExcluded(active, key) &&
            !ProfileDeviceBindings.IsExcluded(active, other) &&
            !ProfileResolver.HasDpi(active.Devices.GetValueOrDefault(connection.PairedDpiKey ?? key)?.Viper) &&
            ProfileResolver.HasDpi(active.Devices.GetValueOrDefault(other)?.Viper)) return other;
        return connection.PairedDpiKey;
    }

    internal static MouseProfileSettings ResolveDpiProfile(this RazerHidDeviceConnection connection, DeviceProfileApplyContext context)
    {
        var document = context.Document;
        if (connection.DpiFallbackKey(document.Profiles[document.ActiveProfileName]) is not { } other)
            return context.Profile.Viper;
        var sibling = ProfileResolver.ResolveWithDeviceKey(document, context.Device, context.PowerSource, other).Viper;
        return new MouseProfileSettings
        {
            DpiStages = sibling.DpiStages, DpiX = sibling.DpiX, DpiY = sibling.DpiY,
            ActiveOnboardProfileId = context.Profile.Viper.ActiveOnboardProfileId,
        };
    }

    public static RazerHidDeviceConnection[] Collapse(RazerHidDeviceConnection[] connections)
    {
        var hidden = new HashSet<RazerHidDeviceConnection>();
        foreach (var group in connections.Where(c => c.Definition.Category == DeviceCategory.Mouse &&
            WindowsHidDiscovery.IsUsableSerial(c.MouseSerial))
            .GroupBy(c => (Family: RazerProductAliases.Canonical(c.Definition.ProductId), Serial: c.MouseSerial!.ToUpperInvariant())))
        {
            var pair = group.ToArray();
            if (pair.Length != 2) continue;
            var cable = pair.FirstOrDefault(c => c.Definition.ProductId == group.Key.Family);
            var receiver = pair.FirstOrDefault(c => c.Definition.ProductId != group.Key.Family);
            if (cable is not null && receiver is not null)
                hidden.Add(!cable.IsReady && receiver.IsReady ? cable : receiver);
        }
        return connections.Where(c => !hidden.Contains(c))
            .GroupBy(
                connection => BaseDeviceName(connection.Definition.DisplayName),
                StringComparer.OrdinalIgnoreCase)
            .SelectMany(CollapsePairs)
            .ToArray();
    }

    private static IEnumerable<RazerHidDeviceConnection> CollapsePairs(IGrouping<string, RazerHidDeviceConnection> group)
    {
        if (group.Count() == 1 || group.Any(c => c.Definition.Category == DeviceCategory.Mouse)) return group;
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
