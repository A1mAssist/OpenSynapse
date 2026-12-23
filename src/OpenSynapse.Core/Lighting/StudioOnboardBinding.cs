namespace OpenSynapse.Core.Lighting;

public sealed record StudioOnboardBinding(string DeviceId, ushort ProductId, byte OnboardProfileId, string StudioProfileId)
{
    public string? PhysicalKey { get; init; }
}

/// <summary>Keep routing IDs local to Studio. Never change the keyboard's rule or HID identity.</summary>
public sealed record StudioKeyboardIdentity(string InstanceId, ushort ProductId, string? PhysicalKey)
{
    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private bool Matches(StudioOnboardBinding binding) => Same(binding.DeviceId, InstanceId) &&
        (binding.ProductId == 0 || binding.ProductId == ProductId) &&
        (binding.PhysicalKey is null || PhysicalKey is null || Same(binding.PhysicalKey, PhysicalKey));

    public bool NeedsConfirmation(StudioProject project) =>
        project.UnconfirmedBindings.Any(b => Same(b.DeviceId, InstanceId)) ||
        (!project.OnboardProfileBindings.Any(Matches) && project.OnboardProfileBindings.Any(b =>
            b.ProductId == ProductId || Same(b.DeviceId, InstanceId)));

    public bool HasBindings(StudioProject project) => project.OnboardProfileBindings.Any(Matches);

    public byte SlotFor(StudioProject project, StudioProfile profile) =>
        project.OnboardProfileBindings.FirstOrDefault(b => Matches(b) && Same(b.StudioProfileId, profile.Id))
            ?.OnboardProfileId ?? 0;

    public StudioProfile? Resolve(StudioProject project, byte slot) =>
        project.OnboardProfileBindings.Any(b => Matches(b) && b.OnboardProfileId == slot)
            ? project.ResolveOnboardProfile(InstanceId, slot) : null;

    public string? Reconcile(StudioProject project, IReadOnlyList<StudioKeyboardIdentity> connected)
    {
        if (string.IsNullOrWhiteSpace(PhysicalKey) ||
            !(PhysicalKey.StartsWith("container:", StringComparison.OrdinalIgnoreCase) ||
              PhysicalKey.StartsWith("usb-parent:", StringComparison.OrdinalIgnoreCase)) ||
            connected.Count(k => Same(k.PhysicalKey, PhysicalKey)) != 1) return null;
        var bindings = project.OnboardProfileBindings;
        var ids = bindings.Where(b => b.ProductId == ProductId &&
                (Same(b.DeviceId, InstanceId) || Same(b.PhysicalKey, PhysicalKey)))
            .Select(b => b.DeviceId).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Length != 1) return null;
        var old = ids[0];
        var moved = !Same(old, InstanceId);
        if (moved && (connected.Any(k => Same(k.InstanceId, old)) || bindings.Any(b => Same(b.DeviceId, InstanceId)))) return null;
        if (bindings.Any(b => Same(b.DeviceId, old) && (b.ProductId != ProductId ||
                (b.PhysicalKey is not null && !Same(b.PhysicalKey, PhysicalKey))))) return null;

        for (var i = 0; i < bindings.Count; i++)
            if (Same(bindings[i].DeviceId, old) && (moved || bindings[i].PhysicalKey is null))
                bindings[i] = bindings[i] with { DeviceId = InstanceId, PhysicalKey = PhysicalKey };
        if (!moved) return null;
        foreach (var profile in project.Profiles)
        {
            UpdateScope(profile.OutputScope, old);
            foreach (var placement in profile.Devices.Where(d => Same(d.InstanceId, old)))
                placement.InstanceId = InstanceId;
            foreach (var layer in profile.EnumerateLayers())
            foreach (var region in layer.Regions)
            foreach (var device in region.Devices.Where(d => Same(d.InstanceId, old)))
            {
                device.InstanceId = InstanceId;
                for (var i = 0; i < device.Leds.Count; i++)
                    if (Same(device.Leds[i].InstanceId, old)) device.Leds[i] = device.Leds[i] with { InstanceId = InstanceId };
            }
        }
        return old;
    }

    public void UpdateScope(StudioOutputScope scope, string previous)
    {
        var targets = scope.Targets;
        for (var i = 0; i < targets.Count; i++)
            if (Same(targets[i].InstanceId, previous)) targets[i] = targets[i] with { InstanceId = InstanceId };
    }
}
