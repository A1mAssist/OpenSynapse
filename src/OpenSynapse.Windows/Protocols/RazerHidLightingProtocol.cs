using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

internal static class RazerHidLightingProtocol
{
    private const string StandardPrefix = "razer_chroma_standard_matrix_effect_";
    private const string ExtendedPrefix = "razer_chroma_extended_matrix_effect_";
    private const string MousePrefix = "razer_chroma_mouse_extended_matrix_effect_";
    private const ushort BlackWidowV475 = 0x02A5;

    internal static bool IsKeyboardMatrix(RazerHidDeviceDefinition device) =>
        device.Category == OpenSynapse.Core.Devices.DeviceCategory.Keyboard &&
        device.MatrixDimensions is not null && device.Transactions.Keys.Any(key =>
            key is "razer_chroma_standard_matrix_set_custom_frame" or
                "razer_chroma_extended_matrix_set_custom_frame" or
                "razer_chroma_extended_matrix_set_custom_frame2");

    internal static bool RequiresRowPacing(ushort productId)
    {
        productId = OpenSynapse.Core.Devices.RazerProductAliases.Canonical(productId);
        var device = RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, productId);
        return device is not null ? IsKeyboardMatrix(device) :
            StudioKeyboardCatalog.TryGet(productId, out var studio) && IsKeyboardMatrix(studio);
    }

    // rzDevice25LedMatrix commits each frame with a trailing custom-effect selector.
    internal static bool RequiresCustomFrameLatch(RazerHidDeviceDefinition device) =>
        device.Transactions.ContainsKey("razer_chroma_standard_matrix_set_custom_frame");

    internal static bool IsBasiliskV3Pro(ushort productId) => productId is // rzDevice25/DualLinkMouse, not Glitter.
        0x00AA or 0x00AB or 0x00CC or 0x00CD or 0x00D6 or 0x00D7;
    internal static bool UsesSoftwareBrightness(ushort productId) => IsBasiliskV3Pro(productId);

    internal static bool UsesRzDevice25Matrix(ushort productId) =>
        productId == BlackWidowV475 || StudioKeyboardCatalog.TryGet(productId, out _);

    private static bool UsesSizedMatrixPackets(ushort productId) =>
        IsBasiliskV3Pro(productId) || UsesRzDevice25Matrix(productId);

    // The 02A5 bundle uses AllRegion for quick effects and brightness writes.
    // Keep the concrete Backlight zone for reads and existing saved profiles.
    private static byte WriteRegion(RazerHidDeviceDefinition device, RazerHidLedZone zone) =>
        device.ProductId == BlackWidowV475 && zone == RazerHidLedZone.Backlight
            ? (byte)RazerHidLedZone.All : (byte)zone;

    internal static RazerHidRequest CreateEffect(
        RazerHidDeviceDefinition device,
        RazerHidLightingSettings settings)
    {
        settings = settings with
        {
            Primary = Dim(settings.Primary, settings.Brightness),
            Secondary = Dim(settings.Secondary, settings.Brightness),
            Tertiary = Dim(settings.Tertiary, settings.Brightness),
        };
        var suffix = GetEffectSuffix(settings.Effect);
        var storage = settings.Storage ?? device.DefaultStorage;
        var candidates = GetEffectBuilders(suffix);
        (string Builder, RazerHidLedZone Zone) selection;
        if (settings.Effect == RazerHidLightingEffect.Custom && settings.Zone is { } customZone)
        {
            selection = SelectDefaultEffect(device, settings.Effect, candidates, storage);
            if (selection.Zone != customZone)
            {
                throw new NotSupportedException(
                    $"Device 1532:{device.ProductId:X4} does not expose the custom selector on zone {customZone}.");
            }
        }
        else if (settings.Zone is { } requestedZone)
        {
            selection = (SelectBuilder(device, candidates, storage, requestedZone), requestedZone);
        }
        else
        {
            selection = SelectDefaultEffect(device, settings.Effect, candidates, storage);
        }
        var (builder, zone) = selection;

        if (settings.Effect == RazerHidLightingEffect.Custom)
        {
            var fixedStorage = builder.StartsWith(StandardPrefix, StringComparison.Ordinal)
                ? (RazerHidStorage)device.GetRequiredFixedArgument(builder, 0)
                : RazerHidStorage.Temporary;
            if (settings.Storage is { } requestedStorage && requestedStorage != fixedStorage)
            {
                throw new NotSupportedException(
                    $"Device 1532:{device.ProductId:X4} requires {fixedStorage} storage for the custom effect selector.");
            }
            storage = fixedStorage;
        }

        return builder.StartsWith(StandardPrefix, StringComparison.Ordinal)
            ? CreateStandard(device, builder, settings, storage)
            : builder.StartsWith(ExtendedPrefix, StringComparison.Ordinal)
                ? CreateExtended(device, builder, settings, storage, zone)
                : CreateMouse(device, builder, settings, storage, zone);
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
        if (device.ProductId == LeviathanV2XProtocol.ProductId)
        {
            // 054A selects custom frames with the generic 0F/02 effect command, but
            // addresses the region the soundbar reports rather than the All placeholder.
            return new RazerHidRequest(
                "razer_chroma_extended_matrix_effect_leviathan",
                LeviathanV2XProtocol.CreateEffect(LeviathanV2XProtocol.LightingRegionId,
                    RazerHidLightingEffect.Custom, 0, default, default));
        }
        if (!device.HasSourceCapability("set_custom_effect")) return null;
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
        RazerHidDeviceDefinition device,
        RazerHidStorage? storage,
        RazerHidLedZone? ledId)
    {
        var actualStorage = storage ?? device.DefaultStorage;
        string[] candidates =
        [
            "razer_chroma_extended_matrix_get_brightness",
            "razer_chroma_standard_get_led_brightness",
            "razer_chroma_misc_get_blade_brightness",
            "razer_chroma_misc_get_dock_brightness",
        ];
        var actualZone = ResolveZone(device, candidates, actualStorage, ledId);
        var builder = SelectBuilder(device, candidates, actualStorage, actualZone);
        if (builder == "razer_chroma_extended_matrix_get_brightness")
        {
            return RazerMatrixWire.Control("get-brightness", new(Storage: (byte)actualStorage, Zone: (byte)actualZone))
                .Create(device, builder);
        }
        if (builder == "razer_chroma_misc_get_blade_brightness")
        {
            return RazerMatrixWire.Control("get-blade-brightness").Create(device, builder);
        }
        if (builder == "razer_chroma_misc_get_dock_brightness")
        {
            return RazerMatrixWire.Control("get-dock-brightness").Create(device, builder);
        }
        return RazerHidStandardProtocol.GetLedBrightness(device, (byte)actualStorage, (byte)actualZone);
    }

    internal static RazerHidRequest SetBrightness(
        RazerHidDeviceDefinition device,
        RazerHidStorage? storage,
        RazerHidLedZone? ledId,
        byte brightness)
    {
        var actualStorage = storage ?? device.DefaultStorage;
        string[] candidates =
        [
            "razer_chroma_extended_matrix_brightness",
            "razer_chroma_standard_set_led_brightness",
            "razer_chroma_misc_set_blade_brightness",
            "razer_chroma_misc_set_dock_brightness",
        ];
        var actualZone = ResolveZone(device, candidates, actualStorage, ledId);
        var builder = SelectBuilder(device, candidates, actualStorage, actualZone);
        if (builder == "razer_chroma_extended_matrix_brightness")
        {
            return RazerMatrixWire.Control("set-brightness", new(Storage: (byte)actualStorage,
                Zone: WriteRegion(device, actualZone), Brightness: brightness)).Create(device, builder);
        }
        if (builder == "razer_chroma_misc_set_blade_brightness")
        {
            return RazerMatrixWire.Control("set-blade-brightness", new(Brightness: brightness)).Create(device, builder);
        }
        if (builder == "razer_chroma_misc_set_dock_brightness")
        {
            return RazerMatrixWire.Control("set-dock-brightness", new(Brightness: brightness)).Create(device, builder);
        }
        return RazerHidStandardProtocol.SetLedBrightness(device, (byte)actualStorage, (byte)actualZone, brightness);
    }

    internal static RazerHidRequest SetCustomRow(
        RazerHidDeviceDefinition device,
        byte row,
        byte startColumn,
        IReadOnlyList<RazerHidColor> colors)
    {
        ArgumentNullException.ThrowIfNull(colors);
        if (colors.Count is < 1 or > 25 || startColumn + colors.Count - 1 > byte.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(colors));
        }
        if (device.MatrixDimensions is { } matrix &&
            (row >= matrix.Rows || startColumn + colors.Count > matrix.Columns))
        {
            throw new ArgumentOutOfRangeException(nameof(colors), "Custom row exceeds the declared device matrix.");
        }

        if (device.Transactions.ContainsKey("razer_chroma_standard_matrix_set_custom_frame"))
        {
            return RazerMatrixWire.StandardRow.Encode(false, row, startColumn, colors, ToRgb)
                .Create(device, "razer_chroma_standard_matrix_set_custom_frame");
        }

        var builder = device.Transactions.ContainsKey("razer_chroma_extended_matrix_set_custom_frame2")
            ? "razer_chroma_extended_matrix_set_custom_frame2"
            : "razer_chroma_extended_matrix_set_custom_frame";
        return RazerMatrixWire.ExtendedRow.Encode(builder.EndsWith('2') || UsesSizedMatrixPackets(device.ProductId),
            row, startColumn, colors, ToRgb).Create(device, builder);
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

    private static RazerHidRequest CreateStandard(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidLightingSettings value,
        RazerHidStorage storage) => RazerMatrixWire.Standard.Encode(value.Effect,
            new(Storage: (byte)storage, Direction: WaveWireDirection(device, value.Direction),
                Speed: Math.Clamp(value.Speed, (byte)1, (byte)3),
                Primary: ToRgb(value.Primary), Secondary: ToRgb(value.Secondary))).Create(device, builder);

    private static RazerHidRequest CreateExtended(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidLightingSettings value,
        RazerHidStorage storage,
        RazerHidLedZone zone)
    {
        // rzDevice25 sends only six bytes including profile/region when entering custom mode.
        if (value.Effect == RazerHidLightingEffect.Custom && UsesSizedMatrixPackets(device.ProductId))
            return RazerMatrixWire.Extended.Encode("custom-short").Create(device, builder);

        var direction = value.Effect == RazerHidLightingEffect.Wheel
            ? Math.Clamp(value.Direction, (byte)1, (byte)2) : WaveWireDirection(device, value.Direction);
        var maxSpeed = value.Effect == RazerHidLightingEffect.Reactive ? (byte)4 : (byte)3;
        return RazerMatrixWire.Extended.Encode(value.Effect,
            new(Storage: (byte)storage, Zone: WriteRegion(device, zone), Direction: direction,
                Speed: Math.Clamp(value.Speed, (byte)1, maxSpeed),
                Primary: ToRgb(value.Primary), Secondary: ToRgb(value.Secondary))).Create(device, builder);
    }

    private static RazerHidRequest CreateMouse(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidLightingSettings value,
        RazerHidStorage storage,
        RazerHidLedZone zone) => RazerMatrixWire.Mouse.Encode(value.Effect,
            new(Storage: (byte)storage, Zone: (byte)zone, Speed: Math.Clamp(value.Speed, (byte)1, (byte)4),
                Primary: ToRgb(value.Primary), Secondary: ToRgb(value.Secondary))).Create(device, builder);

    private static string SelectBuilder(
        RazerHidDeviceDefinition device,
        IReadOnlyList<string> candidates,
        RazerHidStorage storage,
        RazerHidLedZone zone)
    {
        var scored = candidates
            .Where(device.Transactions.ContainsKey)
            .Select(builder => (Builder: builder, Score: ScoreBuilder(device, builder, storage, zone)))
            .Where(candidate => candidate.Score > 0)
            .OrderByDescending(candidate => candidate.Score)
            .ToArray();
        if (scored.Length == 0 || (scored.Length > 1 && scored[0].Score == scored[1].Score))
        {
            throw new NotSupportedException(
                $"Device 1532:{device.ProductId:X4} does not resolve this lighting operation to one protocol family.");
        }
        return scored[0].Builder;
    }

    private static int ScoreBuilder(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidStorage storage,
        RazerHidLedZone zone)
    {
        if (device.BuilderArgumentPrefixes.TryGetValue(builder, out var prefixes))
        {
            if (prefixes.Any(prefix => prefix.Length >= 2 &&
                prefix.Span[0] == (byte)storage && prefix.Span[1] == (byte)zone))
            {
                return 4;
            }
            if (prefixes.Any(prefix => prefix.Length == 1 && prefix.Span[0] == (byte)storage))
            {
                return 3;
            }
            return 0;
        }
        if (builder.StartsWith(StandardPrefix, StringComparison.Ordinal))
        {
            return zone == device.DefaultLedZone ? 2 : 0;
        }
        var effectFamily = builder.StartsWith(ExtendedPrefix, StringComparison.Ordinal)
            ? ExtendedPrefix
            : builder.StartsWith(MousePrefix, StringComparison.Ordinal)
                ? MousePrefix
                : null;
        if (effectFamily is not null)
        {
            if (builder.EndsWith("custom_frame", StringComparison.Ordinal) &&
                zone == device.DefaultLedZone)
            {
                return 2;
            }
            var familyPrefixes = device.BuilderArgumentPrefixes
                .Where(item => item.Key.StartsWith(effectFamily, StringComparison.Ordinal))
                .SelectMany(item => item.Value)
                .ToArray();
            var familyZones = familyPrefixes
                .Where(prefix => prefix.Length >= 2 && prefix.Span[0] == (byte)storage &&
                    Enum.IsDefined((RazerHidLedZone)prefix.Span[1]))
                .Select(prefix => (RazerHidLedZone)prefix.Span[1])
                .Concat(familyPrefixes.Any(prefix => prefix.Length == 1 && prefix.Span[0] == (byte)storage)
                    ? [device.DefaultLedZone]
                    : [])
                .Distinct()
                .ToArray();
            return familyZones.Contains(zone) ? 2 : 0;
        }
        if (builder.Contains("_blade_brightness", StringComparison.Ordinal) &&
            device.Category == OpenSynapse.Core.Devices.DeviceCategory.Laptop)
        {
            return zone == device.DefaultLedZone ? 2 : 0;
        }
        if (builder.Contains("_dock_brightness", StringComparison.Ordinal))
        {
            return zone == device.DefaultLedZone ? 2 : 0;
        }
        return 1;
    }

    internal static RazerHidLedZone ResolveEffectZone(
        RazerHidDeviceDefinition device,
        RazerHidLightingEffect effect,
        RazerHidStorage? storage = null,
        RazerHidLedZone? zone = null)
    {
        try
        {
            return zone is { } requestedZone
                ? ResolveZone(device, GetEffectBuilders(GetEffectSuffix(effect)),
                    storage ?? device.DefaultStorage, requestedZone)
                : SelectDefaultEffect(device, effect, GetEffectBuilders(GetEffectSuffix(effect)),
                    storage ?? device.DefaultStorage).Zone;
        }
        catch (NotSupportedException)
        {
            var settings = new RazerHidLightingSettings(effect, Storage: storage, Zone: zone);
            if (!CanCreateClassicEffect(device, settings))
            {
                throw;
            }
            return zone ?? device.DefaultLedZone;
        }
    }

    internal static RazerHidLedZone ResolveBrightnessZone(
        RazerHidDeviceDefinition device,
        bool write,
        RazerHidStorage? storage = null,
        RazerHidLedZone? zone = null) =>
        ResolveZone(device,
            write
                ? ["razer_chroma_extended_matrix_brightness", "razer_chroma_standard_set_led_brightness",
                    "razer_chroma_misc_set_blade_brightness", "razer_chroma_misc_set_dock_brightness"]
                : ["razer_chroma_extended_matrix_get_brightness", "razer_chroma_standard_get_led_brightness",
                    "razer_chroma_misc_get_blade_brightness", "razer_chroma_misc_get_dock_brightness"],
            storage ?? device.DefaultStorage, zone);

    private static RazerHidLedZone ResolveZone(
        RazerHidDeviceDefinition device,
        IReadOnlyList<string> candidates,
        RazerHidStorage storage,
        RazerHidLedZone? requested)
    {
        if (requested is { } explicitZone)
        {
            _ = SelectBuilder(device, candidates, storage, explicitZone);
            return explicitZone;
        }

        var zones = new List<RazerHidLedZone> { device.DefaultLedZone };
        foreach (var builder in candidates)
        {
            if (!device.BuilderArgumentPrefixes.TryGetValue(builder, out var prefixes))
            {
                continue;
            }
            foreach (var prefix in prefixes)
            {
                if (prefix.Length >= 2 && prefix.Span[0] == (byte)storage &&
                    Enum.IsDefined((RazerHidLedZone)prefix.Span[1]))
                {
                    var zone = (RazerHidLedZone)prefix.Span[1];
                    if (!zones.Contains(zone))
                    {
                        zones.Add(zone);
                    }
                }
            }
        }

        foreach (var zone in zones)
        {
            try
            {
                _ = SelectBuilder(device, candidates, storage, zone);
                return zone;
            }
            catch (NotSupportedException)
            {
            }
        }
        throw new NotSupportedException(
            $"Device 1532:{device.ProductId:X4} has no supported zone for this lighting operation.");
    }

    private static string GetEffectSuffix(RazerHidLightingEffect effect) => effect switch
    {
        RazerHidLightingEffect.Off => "none",
        RazerHidLightingEffect.Static => "static",
        RazerHidLightingEffect.Spectrum => "spectrum",
        RazerHidLightingEffect.Wave => "wave",
        RazerHidLightingEffect.Reactive => "reactive",
        RazerHidLightingEffect.Blinking => "blinking",
        RazerHidLightingEffect.BreathingRandom => "breathing_random",
        RazerHidLightingEffect.BreathingSingle => "breathing_single",
        RazerHidLightingEffect.BreathingDual => "breathing_dual",
        RazerHidLightingEffect.StarlightRandom => "starlight_random",
        RazerHidLightingEffect.StarlightSingle => "starlight_single",
        RazerHidLightingEffect.StarlightDual => "starlight_dual",
        RazerHidLightingEffect.Wheel => "wheel",
        RazerHidLightingEffect.Custom => "custom_frame",
        _ => throw new NotSupportedException($"{effect} is not supported by the standard RazerHid lighting protocol."),
    };

    private static string[] GetEffectBuilders(string suffix) =>
        [StandardPrefix + suffix, ExtendedPrefix + suffix, MousePrefix + suffix];

    private static (string Builder, RazerHidLedZone Zone) SelectDefaultEffect(
        RazerHidDeviceDefinition device,
        RazerHidLightingEffect effect,
        IReadOnlyList<string> candidates,
        RazerHidStorage storage)
    {
        if (!device.HasSourceCapability(GetGenericEffectCapability(effect)))
        {
            throw new NotSupportedException(
                $"Device 1532:{device.ProductId:X4} does not expose {effect} as a device-wide effect.");
        }

        var priority = new[] { candidates[0], candidates[2], candidates[1] };
        foreach (var builder in priority.Where(device.Transactions.ContainsKey))
        {
            foreach (var zone in GetBuilderZones(device, builder, storage))
            {
                return (builder, zone);
            }
        }
        throw new NotSupportedException(
            $"Device 1532:{device.ProductId:X4} has no unambiguous default builder for {effect}.");
    }

    private static IReadOnlyList<RazerHidLedZone> GetBuilderZones(
        RazerHidDeviceDefinition device,
        string builder,
        RazerHidStorage storage)
    {
        if (builder.StartsWith(StandardPrefix, StringComparison.Ordinal))
        {
            return [device.DefaultLedZone];
        }
        if (device.BuilderArgumentPrefixes.TryGetValue(builder, out var prefixes))
        {
            var exact = prefixes
                .Where(prefix => prefix.Length >= 2 && prefix.Span[0] == (byte)storage &&
                    Enum.IsDefined((RazerHidLedZone)prefix.Span[1]))
                .Select(prefix => (RazerHidLedZone)prefix.Span[1])
                .Distinct()
                .ToArray();
            if (exact.Length > 0)
            {
                return exact;
            }
            if (prefixes.Any(prefix => prefix.Length == 1 && prefix.Span[0] == (byte)storage))
            {
                return [device.DefaultLedZone];
            }
        }

        var family = builder.StartsWith(MousePrefix, StringComparison.Ordinal)
            ? MousePrefix
            : builder.StartsWith(ExtendedPrefix, StringComparison.Ordinal)
                ? ExtendedPrefix
                : null;
        if (family is null)
        {
            return [];
        }
        if (builder.EndsWith("custom_frame", StringComparison.Ordinal))
        {
            // The extended custom-frame selector has fixed wire arguments 00 00;
            // the physical target remains the device's declared matrix zone.
            return [device.DefaultLedZone];
        }
        var siblingPrefixes = device.BuilderArgumentPrefixes
            .Where(item => item.Key.StartsWith(family, StringComparison.Ordinal))
            .SelectMany(item => item.Value)
            .ToArray();
        var siblingZones = siblingPrefixes
            .Where(prefix => prefix.Length >= 2 && prefix.Span[0] == (byte)storage &&
                Enum.IsDefined((RazerHidLedZone)prefix.Span[1]))
            .Select(prefix => (RazerHidLedZone)prefix.Span[1])
            .Distinct()
            .ToList();
        if (siblingPrefixes.Any(prefix => prefix.Length == 1 && prefix.Span[0] == (byte)storage) &&
            !siblingZones.Contains(device.DefaultLedZone))
        {
            siblingZones.Add(device.DefaultLedZone);
        }
        return siblingZones;
    }

    internal static string GetGenericEffectCapability(RazerHidLightingEffect effect) => effect switch
    {
        RazerHidLightingEffect.Off => "set_none_effect",
        RazerHidLightingEffect.Static => "set_static_effect",
        RazerHidLightingEffect.Spectrum => "set_spectrum_effect",
        RazerHidLightingEffect.Wave => "set_wave_effect",
        RazerHidLightingEffect.Reactive => "set_reactive_effect",
        RazerHidLightingEffect.Blinking => "set_blinking_effect",
        RazerHidLightingEffect.BreathingRandom => "set_breath_random_effect",
        RazerHidLightingEffect.BreathingSingle => "set_breath_single_effect",
        RazerHidLightingEffect.BreathingDual => "set_breath_dual_effect",
        RazerHidLightingEffect.StarlightRandom => "set_starlight_random_effect",
        RazerHidLightingEffect.StarlightSingle => "set_starlight_single_effect",
        RazerHidLightingEffect.StarlightDual => "set_starlight_dual_effect",
        RazerHidLightingEffect.Wheel => "set_wheel_effect",
        RazerHidLightingEffect.Custom => "set_custom_effect",
        _ => throw new ArgumentOutOfRangeException(nameof(effect)),
    };

    private static bool CanCreateClassicEffect(
        RazerHidDeviceDefinition device,
        RazerHidLightingSettings settings)
    {
        string capability;
        try { capability = GetGenericEffectCapability(settings.Effect); }
        catch (ArgumentOutOfRangeException) { return false; }
        if (!device.HasSourceCapability(capability)) return false;
        var storage = settings.Storage ?? device.DefaultStorage;
        var zone = settings.Zone ?? device.DefaultLedZone;
        var builders = settings.Effect switch
        {
            RazerHidLightingEffect.Off => new[] { "razer_chroma_standard_set_led_state" },
            RazerHidLightingEffect.Spectrum =>
                ["razer_chroma_standard_set_led_state", "razer_chroma_standard_set_led_effect"],
            RazerHidLightingEffect.Static or RazerHidLightingEffect.BreathingSingle or RazerHidLightingEffect.Blinking =>
                ["razer_chroma_standard_set_led_state", "razer_chroma_standard_set_led_rgb",
                    "razer_chroma_standard_set_led_effect"],
            _ => [],
        };
        return builders.Length > 0 && builders.All(builder =>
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
        if (settings.Effect == RazerHidLightingEffect.Off)
        {
            return [RazerHidStandardProtocol.SetLedState(device, storage, zone, false)];
        }

        var requests = new List<RazerHidRequest>
        {
            RazerHidStandardProtocol.SetLedState(device, storage, zone, true),
        };
        if (settings.Effect is RazerHidLightingEffect.Static or
            RazerHidLightingEffect.BreathingSingle or RazerHidLightingEffect.Blinking)
        {
            requests.Add(RazerHidStandardProtocol.SetLedColor(device, storage, zone, settings.Primary));
        }
        requests.Add(RazerHidStandardProtocol.SetLedEffect(device, storage, zone, settings.Effect switch
        {
            RazerHidLightingEffect.Static => RazerHidClassicLedEffect.Static,
            RazerHidLightingEffect.BreathingSingle => RazerHidClassicLedEffect.Breathing,
            RazerHidLightingEffect.Blinking => RazerHidClassicLedEffect.Blinking,
            RazerHidLightingEffect.Spectrum => RazerHidClassicLedEffect.Spectrum,
            _ => throw new NotSupportedException(),
        }));
        return requests;
    }
}
