using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerHidLightingProtocol
{
    private static HidLightingRoutes<RazerHidLightingEffect, RazerHidLedZone, RazerHidClassicLedEffect> Routes =>
        RazerChromaWire.Lighting;

    private static HidLightingInventory Inventory(RazerHidDeviceDefinition device, RazerHidStorage storage) =>
        new(device.Category, (byte)storage, (byte)device.DefaultLedZone, static zone => Enum.IsDefined((RazerHidLedZone)zone),
            device.Transactions, device.BuilderArgumentPrefixes);

    private static HidLightingRow? Row(RazerHidDeviceDefinition device)
    {
        foreach (var route in Routes.Rows)
            if (device.Transactions.ContainsKey(route.Name)) return route;
        return null;
    }

    internal static bool IsKeyboardMatrix(RazerHidDeviceDefinition device) =>
        device.Category == DeviceCategory.Keyboard && device.MatrixDimensions is not null && Row(device) is not null;

    internal static bool RequiresRowPacing(ushort productId)
    {
        productId = RazerProductAliases.Canonical(productId);
        var device = RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, productId);
        return device is not null ? IsKeyboardMatrix(device) :
            StudioKeyboardCatalog.TryGet(productId, out var studio) && IsKeyboardMatrix(studio);
    }

    internal static bool RequiresCustomFrameLatch(RazerHidDeviceDefinition device) => Row(device)?.Latch == true;
    internal static bool UsesSoftwareBrightness(ushort productId) => Routes.For(productId).SoftwareBrightness;

    private static bool UsesSizedMatrixPackets(ushort productId) =>
        Routes.For(productId).Sized || Routes.StudioSized && StudioKeyboardCatalog.TryGet(productId, out _);

    // A write alias never changes the zone exposed to reads or persisted settings.
    private static byte WriteRegion(RazerHidDeviceDefinition device, byte zone)
    {
        var policy = Routes.For(device.ProductId);
        return (byte?)policy.From == zone ? (byte)policy.To : zone;
    }

    internal static RazerHidRequest CreateEffect(
        RazerHidDeviceDefinition device,
        RazerHidLightingSettings settings)
    {
        var storage = settings.Storage ?? device.DefaultStorage;
        var (builder, zone) = SelectEffect(device, settings.Effect, storage, settings.Zone);
        var family = builder.Family!;
        if (builder.Selector)
        {
            var fixedStorage = family.FixedStorage is { } index
                ? (RazerHidStorage)device.GetRequiredFixedArgument(builder.Name, index)
                : RazerHidStorage.Temporary;
            if (settings.Storage is { } requestedStorage && requestedStorage != fixedStorage)
                throw new NotSupportedException($"Device {device.ProductId:X4} requires {fixedStorage} storage for the custom effect selector.");
            storage = fixedStorage;
        }

        var format = RazerMatrixWire.Effect(family.Format);
        if (builder.Selector && family.SizedSelector is { } selector && UsesSizedMatrixPackets(device.ProductId))
            return format.Encode(selector).Create(device, builder.Name);
        var direction = settings.Effect == RazerHidLightingEffect.Wheel
            ? Math.Clamp(settings.Direction, (byte)1, (byte)2) : WaveWireDirection(device, settings.Direction);
        var maximum = settings.Effect == RazerHidLightingEffect.Reactive ? family.ReactiveSpeed : family.Speed;
        return format.Encode(settings.Effect, new(Storage: (byte)storage, Zone: family.Redirect ? WriteRegion(device, zone) : zone,
            Direction: direction, Speed: Math.Clamp(settings.Speed, (byte)1, maximum),
            Primary: ToRgb(Dim(settings.Primary, settings.Brightness)), Secondary: ToRgb(Dim(settings.Secondary, settings.Brightness))))
            .Create(device, builder.Name);
    }

    private static (HidLightingBuilder Builder, byte Zone) SelectEffect(
        RazerHidDeviceDefinition device, RazerHidLightingEffect effect, RazerHidStorage storage, RazerHidLedZone? requested)
    {
        var route = Routes.Get(effect);
        var inventory = Inventory(device, storage);
        if (requested.HasValue && effect != RazerHidLightingEffect.Custom)
            return inventory.Resolve(route.Builders, (byte?)requested);
        if (!device.HasSourceCapability(route.Capability))
            throw new NotSupportedException($"Device {device.ProductId:X4} does not expose {effect} as a device-wide effect.");
        var selected = inventory.DefaultEffect(route.Priority);
        if (requested is { } zone && selected.Zone != (byte)zone)
            throw new NotSupportedException($"Device {device.ProductId:X4} does not expose the custom selector on zone {zone}.");
        return selected;
    }

    internal static RazerHidColor Dim(RazerHidColor color, byte brightness) =>
        brightness == 255
            ? color
            : new RazerHidColor(
                (byte)(color.Red * brightness / 255),
                (byte)(color.Green * brightness / 255),
                (byte)(color.Blue * brightness / 255));

    internal static IReadOnlyList<RazerHidRequest> CreateEffectRequests(
        RazerHidDeviceDefinition device,
        RazerHidLightingSettings settings)
    {
        try
        {
            return [CreateEffect(device, settings)];
        }
        catch (NotSupportedException) when (CanCreateClassicEffect(device, settings))
        {
            return CreateClassicEffect(device, settings);
        }
    }

    // Accessory keyboards without a probed zone table rely on the manifest selector.
    internal static RazerHidRequest? TryCreateCustomEffectRequest(RazerHidDeviceConnection connection)
    {
        var device = connection.Definition;
        if (Routes.UsesReportedRegion(device.ProductId))
        {
            return new RazerHidRequest(
                Routes.WriteRegionEffect,
                LeviathanV2XProtocol.CreateEffect(LeviathanV2XProtocol.LightingRegionId,
                    RazerHidLightingEffect.Custom, 0, default, default));
        }
        if (!device.HasSourceCapability(Routes.Get(RazerHidLightingEffect.Custom).Capability)) return null;
        if (connection.LightingZones.Count > 0 &&
            !connection.LightingZones.Values.Any(zone =>
                zone.LightingEffects.Contains(RazerHidLightingEffect.Custom)))
        {
            return null;
        }

        try
        {
            return CreateEffectRequests(device, new RazerHidLightingSettings(RazerHidLightingEffect.Custom))
                .LastOrDefault();
        }
        catch (NotSupportedException)
        {
            // A device without a custom-effect selector can still accept rows.
            return null;
        }
    }

    internal static RazerHidRequest GetBrightness(
        RazerHidDeviceDefinition device, RazerHidStorage? storage, RazerHidLedZone? ledId) =>
        Brightness(device, storage ?? device.DefaultStorage, ledId, null);

    internal static RazerHidRequest SetBrightness(
        RazerHidDeviceDefinition device, RazerHidStorage? storage, RazerHidLedZone? ledId, byte brightness) =>
        Brightness(device, storage ?? device.DefaultStorage, ledId, brightness);

    private static RazerHidRequest Brightness(
        RazerHidDeviceDefinition device, RazerHidStorage storage, RazerHidLedZone? ledId, byte? value)
    {
        var (route, zone) = Inventory(device, storage).Resolve(Routes.Brightness(value.HasValue), (byte?)ledId);
        if (route.Control is null)
            return value is { } brightness
                ? RazerHidStandardProtocol.SetLedBrightness(device, (byte)storage, zone, brightness)
                : RazerHidStandardProtocol.GetLedBrightness(device, (byte)storage, zone);
        return BrightnessControl(device, route, storage, route == Routes.RegionWrite ? WriteRegion(device, zone) : zone, value);
    }

    internal static RazerHidRequest RegionBrightness(
        RazerHidDeviceDefinition device, RazerHidStorage storage, byte region, byte? brightness = null) =>
        BrightnessControl(device, brightness.HasValue ? Routes.RegionWrite : Routes.RegionRead, storage, region, brightness);

    private static RazerHidRequest BrightnessControl(
        RazerHidDeviceDefinition device, HidLightingBuilder route, RazerHidStorage storage, byte zone, byte? value) =>
        RazerMatrixWire.Control(route.Control!, new(Storage: (byte)storage, Zone: zone, Brightness: value.GetValueOrDefault()))
            .Create(device, route.Name);

    internal static RazerHidRequest SetCustomRow(
        RazerHidDeviceDefinition device,
        byte row,
        byte startColumn,
        IReadOnlyList<RazerHidColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count < 1 || colors.Count > RazerChromaWire.RowLimit || startColumn + colors.Count - 1 > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(colors));
        }
        if (device.MatrixDimensions is { } matrix &&
            (row >= matrix.Rows || startColumn + colors.Count > matrix.Columns))
        {
            throw new ArgumentOutOfRangeException(nameof(colors), "Custom row exceeds the declared device matrix.");
        }

        var route = Row(device) ?? throw new NotSupportedException($"Device {device.ProductId:X4} has no custom row transaction.");
        var actual = route.ActualSize || route.SizeByProfile && UsesSizedMatrixPackets(device.ProductId);
        return RazerMatrixWire.Row(route.Format).Encode(actual, row, startColumn, colors, ToRgb).Create(device, route.Name);
    }

    private static RazerRgb ToRgb(RazerHidColor color) => new(color.Red, color.Green, color.Blue);

    /// <summary>
    /// The first UI option is the forward one. The wire ids follow the device's bundled
    /// wave axis: right/left are 2/1, up/down are 3/4 and clockwise/counter-clockwise are 1/2.
    /// </summary>
    private static byte WaveWireDirection(RazerHidDeviceDefinition device, byte direction) =>
        device.WaveAxis switch
        {
            RazerWaveDirectionAxis.LeftRight => direction == 1 ? (byte)2 : (byte)1,
            RazerWaveDirectionAxis.UpDown => direction == 1 ? (byte)3 : (byte)4,
            _ => Math.Clamp(direction, (byte)1, (byte)2),
        };

    internal static RazerHidLedZone ResolveEffectZone(
        RazerHidDeviceDefinition device,
        RazerHidLightingEffect effect,
        RazerHidStorage? storage = null,
        RazerHidLedZone? zone = null)
    {
        try
        {
            var actual = storage ?? device.DefaultStorage;
            var selected = zone.HasValue
                ? Inventory(device, actual).Resolve(Routes.Get(effect).Builders, (byte?)zone)
                : SelectEffect(device, effect, actual, null);
            return (RazerHidLedZone)selected.Zone;
        }
        catch (NotSupportedException) when (CanCreateClassicEffect(device, new(effect, Storage: storage, Zone: zone)))
        {
            return zone ?? device.DefaultLedZone;
        }
    }

    internal static RazerHidLedZone ResolveBrightnessZone(
        RazerHidDeviceDefinition device,
        bool write,
        RazerHidStorage? storage = null,
        RazerHidLedZone? zone = null) =>
        (RazerHidLedZone)Inventory(device, storage ?? device.DefaultStorage).Resolve(Routes.Brightness(write), (byte?)zone).Zone;

    private static bool CanCreateClassicEffect(
        RazerHidDeviceDefinition device,
        RazerHidLightingSettings settings)
    {
        if (Routes.ClassicEffect(settings.Effect) is not { } fallback ||
            !device.HasSourceCapability(Routes.Get(settings.Effect).Capability)) return false;
        var storage = settings.Storage ?? device.DefaultStorage;
        var zone = settings.Zone ?? device.DefaultLedZone;
        return fallback.Builders.All(builder =>
            device.Transactions.ContainsKey(builder) &&
            device.BuilderArgumentPrefixes.TryGetValue(builder, out var prefixes) &&
            prefixes.Any(prefix => prefix.Length >= 1 && prefix.Span[0] == (byte)storage &&
                (prefix.Length == 1 || prefix.Span[1] == (byte)zone)));
    }

    private static IReadOnlyList<RazerHidRequest> CreateClassicEffect(
        RazerHidDeviceDefinition device,
        RazerHidLightingSettings settings)
    {
        var storage = (byte)(settings.Storage ?? device.DefaultStorage);
        var zone = (byte)(settings.Zone ?? device.DefaultLedZone);
        var fallback = Routes.Get(settings.Effect).Fallback!;
        var requests = new List<RazerHidRequest>
        {
            RazerHidStandardProtocol.SetLedState(device, storage, zone, fallback.Mode.HasValue),
        };
        if (fallback.Color) requests.Add(RazerHidStandardProtocol.SetLedColor(device, storage, zone, settings.Primary));
        if (fallback.Mode is { } mode) requests.Add(RazerHidStandardProtocol.SetLedEffect(device, storage, zone, mode));
        return requests;
    }
}
