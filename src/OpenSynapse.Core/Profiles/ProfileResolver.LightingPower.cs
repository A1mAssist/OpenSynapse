using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Core.Profiles;

public static partial class ProfileResolver
{
    /// <summary>
    /// Lighting is often configured once on AC and then expected to survive a
    /// battery boot. Build a lighting-only power layer that keeps the exact
    /// bucket first and fills missing values from the other buckets. Non-lighting
    /// settings never use this fallback, so performance and fan overrides keep
    /// their existing per-power-state behavior.
    /// </summary>
    private static PowerProfileOverrides ResolveLightingFallback(
        ProfileDefinition active,
        PowerSourceKind powerSource)
    {
        var buckets = GetFallbackPowerBuckets(active, powerSource);
        return new PowerProfileOverrides
        {
            Lighting = ResolveLightingPowerLayer(buckets),
            LightingZones = ResolveLightingZonePowerLayer(buckets),
            RazerHidLighting = ResolveRazerHidLightingPowerLayer(buckets),
            RazerHidLightingZones = ResolveRazerHidZonePowerLayer(buckets),
            Chroma = ResolveChromaPowerLayer(buckets),
            CoolingPad = new CoolingPadProfileSettings
            {
                LightingEnabled = FirstPowerValue(
                    buckets, bucket => bucket.CoolingPad.LightingEnabled),
                LightingEffect = FirstPowerValue(
                    buckets, bucket => NonEmpty(bucket.CoolingPad.LightingEffect)),
                LightingParameters = FirstPowerValue(
                    buckets, bucket => NonEmpty(bucket.CoolingPad.LightingParameters)),
            },
            Gamepad = new GamepadProfileSettings
            {
                LightingEnabled = FirstPowerValue(
                    buckets, bucket => bucket.Gamepad.LightingEnabled),
                LightingEffect = FirstPowerValue(
                    buckets, bucket => NonEmpty(bucket.Gamepad.LightingEffect)),
                LightingParameters = FirstPowerValue(
                    buckets, bucket => NonEmpty(bucket.Gamepad.LightingParameters)),
            },
            Headset = new HeadsetProfileSettings
            {
                ChromaBrightness = FirstPowerValue(
                    buckets, bucket => bucket.Headset.ChromaBrightness),
                ChromaEffect = FirstPowerValue(
                    buckets, bucket => NonEmpty(bucket.Headset.ChromaEffect)),
                ChromaParameters = FirstPowerValue(
                    buckets, bucket => NonEmpty(bucket.Headset.ChromaParameters)),
            },
            Keyboard = new KeyboardProfileSettings
            {
                WristRestLightingEnabled = FirstPowerValue(
                    buckets, bucket => bucket.Keyboard.WristRestLightingEnabled),
            },
            Blade = new BladeProfileSettings
            {
                KeyboardBrightness = FirstPowerValue(
                    buckets, bucket => bucket.Blade.KeyboardBrightness),
                LogoMode = FirstPowerValue(
                    buckets, bucket => bucket.Blade.LogoMode),
                LightingEnabled = FirstPowerValue(
                    buckets, bucket => bucket.Blade.LightingEnabled),
                ChromaOverrideEnabled = FirstPowerValue(
                    buckets, bucket => bucket.Blade.ChromaOverrideEnabled),
            },
        };
    }

    private static IReadOnlyList<PowerProfileOverrides> GetFallbackPowerBuckets(
        ProfileDefinition active,
        PowerSourceKind powerSource)
    {
        var exact = powerSource switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter,
            PowerSourceKind.Battery => active.OnBattery,
            _ => null,
        };

        var order = powerSource switch
        {
            PowerSourceKind.FullPowerAdapter => new[] { active.LowPowerAdapter, active.OnBattery },
            PowerSourceKind.LowPowerAdapter => new[] { active.PluggedIn, active.OnBattery },
            PowerSourceKind.Battery => new[] { active.PluggedIn, active.LowPowerAdapter },
            _ => new[] { active.PluggedIn, active.OnBattery, active.LowPowerAdapter },
        };
        var result = new List<PowerProfileOverrides>(order.Length);
        foreach (var bucket in order)
        {
            if (bucket is not null &&
                !ReferenceEquals(bucket, exact) &&
                !result.Contains(bucket))
            {
                result.Add(bucket);
            }
        }

        return result;
    }

    private static LightingProfile ResolveLightingPowerLayer(
        IReadOnlyList<PowerProfileOverrides> buckets)
    {
        LightingProfile? result = null;
        for (var index = buckets.Count - 1; index >= 0; index--)
        {
            var layer = buckets[index].Lighting;
            if (!HasLightingSettings(layer))
            {
                continue;
            }

            result = result is null
                ? MergeLighting(null, layer, null)
                : MergeLighting(result, layer, null);
        }

        return result ?? new LightingProfile();
    }

    private static Dictionary<string, LightingProfile> ResolveLightingZonePowerLayer(
        IReadOnlyList<PowerProfileOverrides> buckets)
    {
        var result = new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase);
        for (var index = buckets.Count - 1; index >= 0; index--)
        {
            MergeLightingZones(result, buckets[index].LightingZones);
        }

        return result;
    }

    private static Dictionary<string, LightingProfile> ResolveRazerHidLightingPowerLayer(
        IReadOnlyList<PowerProfileOverrides> buckets)
    {
        var result = new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase);
        for (var index = buckets.Count - 1; index >= 0; index--)
        {
            foreach (var (key, profile) in buckets[index].RazerHidLighting)
            {
                if (string.IsNullOrWhiteSpace(key) || !HasLightingSettings(profile))
                {
                    continue;
                }

                result[key] = result.TryGetValue(key, out var current)
                    ? MergeProfilePreservingParameters(current, profile)
                    : MergeProfilePreservingParameters(null, profile);
            }
        }

        return result;
    }

    private static Dictionary<string, Dictionary<string, LightingProfile>> ResolveRazerHidZonePowerLayer(
        IReadOnlyList<PowerProfileOverrides> buckets)
    {
        var result = new Dictionary<string, Dictionary<string, LightingProfile>>(
            StringComparer.OrdinalIgnoreCase);
        for (var index = buckets.Count - 1; index >= 0; index--)
        {
            foreach (var (deviceKey, zones) in buckets[index].RazerHidLightingZones)
            {
                if (string.IsNullOrWhiteSpace(deviceKey) || zones is null)
                {
                    continue;
                }

                if (!result.TryGetValue(deviceKey, out var target))
                {
                    target = new Dictionary<string, LightingProfile>(StringComparer.OrdinalIgnoreCase);
                    result[deviceKey] = target;
                }

                foreach (var (zoneKey, profile) in zones)
                {
                    if (string.IsNullOrWhiteSpace(zoneKey) || !HasLightingSettings(profile))
                    {
                        continue;
                    }

                    target[zoneKey] = target.TryGetValue(zoneKey, out var current)
                        ? MergeProfilePreservingParameters(current, profile)
                        : MergeProfilePreservingParameters(null, profile);
                }
            }
        }

        return result;
    }

    private static ChromaProfileSettings ResolveChromaPowerLayer(
        IReadOnlyList<PowerProfileOverrides> buckets) => new()
    {
        BrightnessPercent = FirstPowerValue(
            buckets, bucket => bucket.Chroma.BrightnessPercent),
        Effect = FirstPowerValue(
            buckets, bucket => NonEmpty(bucket.Chroma.Effect)),
        PrimaryColor = FirstPowerValue(
            buckets, bucket => NonEmpty(bucket.Chroma.PrimaryColor)),
        SecondaryColor = FirstPowerValue(
            buckets, bucket => NonEmpty(bucket.Chroma.SecondaryColor)),
        ArgbFrames = FirstPowerValue(
            buckets, bucket => NonEmpty(bucket.Chroma.ArgbFrames)),
    };

    private static LightingProfile MergeProfilePreservingParameters(
        LightingProfile? current,
        LightingProfile source)
    {
        var result = new LightingProfile
        {
            Effect = current?.Effect ?? string.Empty,
            Parameters = current is null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(current.Parameters, StringComparer.OrdinalIgnoreCase),
        };
        if (!string.IsNullOrWhiteSpace(source.Effect))
        {
            result.Effect = source.Effect;
        }
        foreach (var (key, value) in source.Parameters)
        {
            result.Parameters[key] = value;
        }

        return result;
    }

    private static T? FirstPowerValue<T>(
        IReadOnlyList<PowerProfileOverrides> buckets,
        Func<PowerProfileOverrides, T?> selector)
        where T : class
    {
        foreach (var bucket in buckets)
        {
            if (selector(bucket) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static T? FirstPowerValue<T>(
        IReadOnlyList<PowerProfileOverrides> buckets,
        Func<PowerProfileOverrides, T?> selector)
        where T : struct
    {
        foreach (var bucket in buckets)
        {
            if (selector(bucket) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    private static T? NonEmpty<T>(T? value)
        where T : class =>
        value switch
        {
            null => null,
            string text => string.IsNullOrWhiteSpace(text) ? null : value,
            System.Collections.ICollection collection => collection.Count > 0 ? value : null,
            _ => value,
        };
}
