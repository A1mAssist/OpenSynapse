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

        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var active) &&
            active is not null &&
            ProfileDeviceBindings.IsExcluded(active, ProfileResolver.GetDeviceKey(device)))
        {
            return new(device.Id, ProfileDeviceApplyStatus.Skipped, []);
        }

        // The soundbar keeps its audio controls in the same bare 1532:054A entry
        // written before instance-scoped RazerHid bindings existed.
        var settings = ProfileResolver.ResolveWithDeviceKey(
            document, device, powerSource, ProfileKey).Headset;
        var results = new List<ProfileSettingApplyResult>();
        var preset = ResolvePreset(settings.EqPreset, results);
        var bands = ResolveBands(settings.EqBands, results);
        var invalidPreset = results.Any(item =>
            item.Key == PresetKey && item.Status == ProfileSettingApplyStatus.Failed);
        var applyBands = bands is not null && !invalidPreset &&
            (preset is null || preset == LeviathanV2XEqPreset.Custom);

        if (applyBands)
        {
            await TryApplyAsync(
                results,
                BandsKey,
                () => service.SetEqBandsAsync(bands!, cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        else if (preset is { } configuredPreset)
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

        // Auto sleep is off by default: leaving it at the firmware default powers the
        // soundbar down as soon as playback stops. An explicit saved choice still wins.
        var explicitAutoSleep = settings.AutoSleepEnabled is not null;
        var autoSleep = settings.AutoSleepEnabled ?? false;
        await TryApplyAsync(
            results,
            AutoSleepKey,
            () => service.SetAutoSleepAsync(autoSleep, cancellationToken),
            cancellationToken,
            ignoreUnsupported: !explicitAutoSleep).ConfigureAwait(false);

        var status = results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed
            : results.Any(item => item.Status is ProfileSettingApplyStatus.Applied or
                ProfileSettingApplyStatus.AppliedUnverified)
                ? ProfileDeviceApplyStatus.Applied
                : ProfileDeviceApplyStatus.Skipped;
        return new(device.Id, status, results);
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
        if (saved.Count != LeviathanV2XProtocol.EqBandCount)
        {
            results.Add(new(
                BandsKey,
                ProfileSettingApplyStatus.Failed,
                $"The Leviathan EQ curve must contain {LeviathanV2XProtocol.EqBandCount} bands."));
            return null;
        }

        var levels = Enumerable.Range(0, LeviathanV2XProtocol.EqBandCount)
            .Select(index => Math.Clamp(
                saved.TryGetValue(index.ToString(), out var value) ? value : 0, 0, 100))
            .ToArray();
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
        catch (Exception exception) when (IsExpectedException(exception))
        {
            results.Add(new(key, ProfileSettingApplyStatus.Failed, exception.Message));
        }
    }

    private static bool IsExpectedException(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or System.ComponentModel.Win32Exception or
            UnauthorizedAccessException or ArgumentException or TimeoutException;
}
