using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public static class LeviathanV2XAudioProfileApplier
{
    public const string PresetKey = "leviathan.eq-preset";
    public const string BandsKey = "leviathan.eq-bands";
    public const string BassKey = "leviathan.bass";
    public const string AutoSleepKey = "leviathan.auto-sleep";

    public static string ProfileKey => $"1532:{LeviathanV2XProtocol.ProductId:X4}";

    public static DeviceDescriptor CreateDescriptor() => new(
        ProfileKey,
        "Razer Leviathan V2 X",
        0x1532,
        LeviathanV2XProtocol.ProductId,
        DeviceAccessState.Available,
        DeviceCapabilityState.PendingValidation,
        0,
        1,
        2,
        "leviathan-v2x",
        DeviceCategory.Speaker);

    public static async Task<ProfileDeviceApplyResult> ApplyAsync(
        LeviathanV2XAudioService service,
        ProfileDocument document,
        DeviceDescriptor device,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(device);

        var key = ProfileResolver.GetDeviceKey(device);
        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var active) &&
            ProfileDeviceBindings.IsExcluded(active, key))
        {
            return new(device.Id, ProfileDeviceApplyStatus.Skipped, []);
        }

        return await ApplySettingsAsync(service, device.Id, Resolve(document, powerSource, key),
            defaultSleepOff: true, cancellationToken).ConfigureAwait(false);
    }

    internal static LeviathanV2XPreferences Resolve(ProfileDocument document, PowerSourceKind powerSource, string key)
    {
        var settings = ProfileResolver.ResolveHeadset(document, powerSource, key);
        var active = document.Profiles[document.ActiveProfileName];
        // Older releases wrote to the bare PID even when discovery had already moved it to an instance.
        if (key != ProfileKey && active.Devices.TryGetValue(ProfileKey, out var legacy))
        {
            settings.EqPreset ??= legacy.Headset.EqPreset;
            settings.EqBands ??= legacy.Headset.EqBands;
            settings.Bass ??= legacy.Headset.Bass;
            settings.AutoSleepEnabled ??= legacy.Headset.AutoSleepEnabled;
        }
        return new(settings.EqPreset, settings.EqBands, settings.Bass, settings.AutoSleepEnabled);
    }

    internal static async Task<ProfileDeviceApplyResult> ApplySettingsAsync(
        LeviathanV2XAudioService service, string deviceId, LeviathanV2XPreferences settings,
        bool defaultSleepOff, CancellationToken cancellationToken)
    {
        var results = new List<ProfileSettingApplyResult>();
        var preset = ResolvePreset(settings.EqPreset, results);
        var bands = results.Count == 0 && (preset is null or LeviathanV2XEqPreset.Custom)
            ? ResolveBands(settings.EqBands, results) : null;

        if (bands is not null)
        {
            await TryApplyAsync(
                results,
                BandsKey,
                () => service.SetEqBandsAsync(bands, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        else if (results.Count == 0 && preset is { } configuredPreset)
        {
            await TryApplyAsync(
                results,
                PresetKey,
                () => service.SetEqPresetAsync(configuredPreset, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        if (settings.Bass is int bass)
        {
            var level = Math.Clamp(bass, 1, 7);
            await TryApplyAsync(
                results,
                BassKey,
                () => service.SetBassAsync(level, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }

        // Standalone (excluded) devices only restore controls the user explicitly saved.
        if (defaultSleepOff || settings.AutoSleepEnabled.HasValue)
        {
            await TryApplyAsync(
                results,
                AutoSleepKey,
                () => service.SetAutoSleepAsync(settings.AutoSleepEnabled ?? false, cancellationToken),
                cancellationToken,
                ignoreUnsupported: settings.AutoSleepEnabled is null).ConfigureAwait(false);
        }

        foreach (var failure in results.Where(item => item.Status == ProfileSettingApplyStatus.Failed))
            service.Log($"{failure.Key} failed: {failure.Error}");
        var status = results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed
            : results.Any(item => item.Status is ProfileSettingApplyStatus.Applied or
                ProfileSettingApplyStatus.AppliedUnverified)
                ? ProfileDeviceApplyStatus.Applied
                : ProfileDeviceApplyStatus.Skipped;
        return new(deviceId, status, results);
    }

    private static LeviathanV2XEqPreset? ResolvePreset(
        string? saved,
        List<ProfileSettingApplyResult> results)
    {
        if (string.IsNullOrWhiteSpace(saved))
        {
            return null;
        }

        if (Enum.TryParse<LeviathanV2XEqPreset>(saved, ignoreCase: true, out var preset) &&
            Enum.IsDefined(preset))
        {
            return preset;
        }

        results.Add(new(
            PresetKey,
            ProfileSettingApplyStatus.Failed,
            $"Unknown Leviathan EQ preset '{saved}'."));
        return null;
    }

    private static byte[]? ResolveBands(
        IReadOnlyDictionary<string, int>? saved,
        List<ProfileSettingApplyResult> results)
    {
        if (saved is null)
        {
            return null;
        }
        var levels = Enumerable.Range(0, LeviathanV2XProtocol.EqBandCount)
            .Select(index => saved.GetValueOrDefault(index.ToString(), -1)).ToArray();
        if (saved.Count != levels.Length || levels.Any(level => level is < 0 or > 100))
        {
            results.Add(new(
                BandsKey,
                ProfileSettingApplyStatus.Failed,
                $"The Leviathan EQ curve must contain {levels.Length} valid indexed bands."));
            return null;
        }

        // Profiles written before the 0..10 firmware scale stored 0..100 percentages.
        return levels.Any(level => level > LeviathanV2XProtocol.EqLevelMax)
            ? levels.Select(level => (byte)((level + 5) / 10)).ToArray()
            : levels.Select(level => (byte)level).ToArray();
    }

    private static async Task TryApplyAsync(
        List<ProfileSettingApplyResult> results,
        string key,
        Func<Task> apply,
        CancellationToken cancellationToken,
        bool ignoreUnsupported = false)
    {
        try
        {
            await apply().ConfigureAwait(false);
            results.Add(new(key, ProfileSettingApplyStatus.Applied));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NotSupportedException exception) when (ignoreUnsupported)
        {
            results.Add(new(key, ProfileSettingApplyStatus.Skipped, exception.Message));
        }
        catch (Exception exception) when (LeviathanV2XAudioService.IsExpectedException(exception))
        {
            results.Add(new(key, ProfileSettingApplyStatus.Failed, exception.Message));
        }
    }
}
