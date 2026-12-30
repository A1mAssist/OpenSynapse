using System.Collections.Frozen;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    internal static IReadOnlySet<RazerHidLedZone> GetSupportedLedZones(RazerHidDeviceDefinition device)
    {
        return GetLightingZoneCapabilities(device).Keys.ToFrozenSet();
    }

    internal static IReadOnlyDictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities> GetLightingZoneCapabilities(
        RazerHidDeviceDefinition device)
    {
        var routes = RazerChromaWire.Lighting;
        var zones = new HashSet<RazerHidLedZone> { device.DefaultLedZone };
        foreach (var (builder, prefixes) in device.BuilderArgumentPrefixes)
        {
            if (!routes.HasZone(builder)) continue;
            foreach (var prefix in prefixes)
            {
                if (prefix.Length >= 2 && Enum.IsDefined((RazerHidLedZone)prefix.Span[1]))
                {
                    zones.Add((RazerHidLedZone)prefix.Span[1]);
                }
            }
        }

        foreach (var capability in device.SourceCapabilities)
        {
            if (routes.TryGetSource(capability, out var zone, out _))
            {
                zones.Add(zone);
            }
        }

        var output = new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>();
        var effectsByZone = GetLightingEffectsByZone(device);
        // Software dimming scales RGB values without issuing hardware brightness commands.
        var softwareBrightness = RazerHidLightingProtocol.UsesSoftwareBrightness(device.ProductId);
        foreach (var zone in zones.Order())
        {
            var effects = effectsByZone.GetValueOrDefault(zone) ?? FrozenSet<RazerHidLightingEffect>.Empty;
            var canReadBrightness = !softwareBrightness &&
                HasSourceBrightness(device, zone, write: false) &&
                CanBuild(() => RazerHidLightingProtocol.GetBrightness(
                device, device.DefaultStorage, zone));
            var canWriteBrightness = !softwareBrightness &&
                (HasSourceBrightness(device, zone, write: true) ||
                    zone == RazerHidLedZone.All &&
                    effects.Any(effect => effect != RazerHidLightingEffect.Custom) &&
                    routes.Brightness(true).Any(b => device.Transactions.ContainsKey(b.Name))) &&
                CanBuild(() => RazerHidLightingProtocol.SetBrightness(
                device, device.DefaultStorage, zone, 0));
            var canReadState = zone == routes.ReadState.Zone && device.HasSourceCapability(routes.ReadState.Name) &&
                CanUseClassicBuilder(device, routes.Led("get-led-state"), zone);
            var writeState = routes.Led("set-led-state");
            var canWriteState = device.Transactions.ContainsKey(writeState) &&
                routes.HasStateWriter(device.SourceCapabilities, zone) &&
                SupportsStorageAndZone(device, writeState, device.DefaultStorage, zone);
            var canReadEffect = zone == routes.ReadEffect.Zone && device.HasSourceCapability(routes.ReadEffect.Name) &&
                CanUseClassicBuilder(device, routes.Led("get-led-effect"), zone);
            var canWriteEffect = effects.Count > 0 && CanUseClassicBuilder(device, routes.Led("set-led-effect"), zone);
            var canReadColor = false;
            var canWriteColor = effects.Any(effect => routes.ClassicEffect(effect)?.Color == true) &&
                CanUseClassicBuilder(device, routes.Led("set-led-color"), zone);
            var canWriteBlinking = effects.Contains(RazerHidLightingEffect.Blinking) &&
                CanUseClassicBuilder(device, routes.Led("set-led-blinking"), zone);
            if (canReadBrightness || canWriteBrightness || canReadState || canWriteState ||
                canReadEffect || canWriteEffect || canReadColor || canWriteColor || canWriteBlinking ||
                effects.Count > 0)
            {
                output.Add(zone, new RazerHidLightingZoneCapabilities(
                    zone, canReadBrightness, canWriteBrightness, canReadState, canWriteState,
                    canReadEffect, canWriteEffect, canReadColor, canWriteColor, canWriteBlinking,
                    effects));
            }
        }
        return output.ToFrozenDictionary();
    }

    private static IReadOnlyDictionary<RazerHidLedZone, IReadOnlySet<RazerHidLightingEffect>> GetLightingEffectsByZone(
        RazerHidDeviceDefinition device)
    {
        var effects = new Dictionary<RazerHidLedZone, HashSet<RazerHidLightingEffect>>();
        foreach (var effect in Enum.GetValues<RazerHidLightingEffect>())
        {
            if (RazerHidLightingEffects.IsSoftware(effect))
            {
                continue;
            }
            try
            {
                var zone = RazerHidLightingProtocol.ResolveEffectZone(device, effect);
                Add(zone, effect);
            }
            catch (NotSupportedException)
            {
            }
        }

        foreach (var capability in device.SourceCapabilities)
        {
            if (!RazerChromaWire.Lighting.TryGetSource(capability, out var zone, out var parsed) ||
                parsed is not { } effect ||
                !CanBuild(() => RazerHidLightingProtocol.CreateEffectRequests(device,
                    new RazerHidLightingSettings(effect, Zone: zone))))
            {
                continue;
            }
            Add(zone, effect);
        }

        return effects.ToDictionary(
            item => item.Key,
            item => (IReadOnlySet<RazerHidLightingEffect>)item.Value.ToFrozenSet())
            .ToFrozenDictionary();

        void Add(RazerHidLedZone zone, RazerHidLightingEffect effect)
        {
            if (!effects.TryGetValue(zone, out var zoneEffects))
            {
                zoneEffects = [];
                effects.Add(zone, zoneEffects);
            }
            zoneEffects.Add(effect);
        }
    }

    // Keyboards can expose the default backlight implicitly. Other categories must declare it.
    private static bool HasSourceBrightness(RazerHidDeviceDefinition device, RazerHidLedZone zone, bool write) =>
        device.Category == DeviceCategory.Keyboard && zone == RazerHidLedZone.Backlight && zone == device.DefaultLedZone ||
        RazerChromaWire.Lighting.HasBrightness(device.SourceCapabilities, zone, write, zone == device.DefaultLedZone);

    private static bool SupportsStorageAndZone(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidStorage storage,
        RazerHidLedZone zone)
    {
        return device.BuilderArgumentPrefixes.TryGetValue(builder, out var prefixes) &&
            prefixes.Any(prefix =>
                prefix.Length >= 2 && prefix.Span[0] == (byte)storage && prefix.Span[1] == (byte)zone ||
                prefix.Length == 1 && prefix.Span[0] == (byte)storage);
    }

    private static bool CanUseClassicBuilder(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidLedZone zone) =>
        device.Transactions.ContainsKey(builder) &&
        device.BuilderArgumentPrefixes.TryGetValue(builder, out var prefixes) &&
        prefixes.Any(prefix => prefix.Length == 1 || prefix.Length >= 2 && prefix.Span[1] == (byte)zone);

    private static bool CanBuild(Func<object> create)
    {
        try
        {
            _ = create();
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }
}
