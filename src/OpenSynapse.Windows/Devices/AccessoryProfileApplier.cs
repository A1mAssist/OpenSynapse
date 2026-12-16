using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Applies the mixer and camera sections. Both devices are Accessory rows, so
/// one applier dispatches by product ID and keeps each setting independent.
/// </summary>
public sealed class AccessoryProfileApplier : IDeviceProfileApplier
{
    private static readonly DeviceCategory[] SupportedCategories = [DeviceCategory.Accessory];
    private readonly Func<DeviceDescriptor, CancellationToken, Task<RazerMixer053EService?>> _connectMixer;
    private readonly Func<DeviceDescriptor, CancellationToken, Task<IKiyoProfileDevice?>> _connectKiyo;

    public AccessoryProfileApplier(Action<string>? diagnostic = null)
        : this(
            (device, cancellationToken) => ConnectMixerAsync(device, diagnostic, cancellationToken),
            (device, cancellationToken) => ConnectKiyoAsync(device, diagnostic, cancellationToken))
    {
    }

    internal AccessoryProfileApplier(
        Func<DeviceDescriptor, CancellationToken, Task<RazerMixer053EService?>> connectMixer,
        Func<DeviceDescriptor, CancellationToken, Task<IKiyoProfileDevice?>> connectKiyo)
    {
        _connectMixer = connectMixer ?? throw new ArgumentNullException(nameof(connectMixer));
        _connectKiyo = connectKiyo ?? throw new ArgumentNullException(nameof(connectKiyo));
    }

    public IReadOnlyCollection<DeviceCategory> Categories => SupportedCategories;

    public bool Accepts(DeviceDescriptor device) =>
        device.ProductId == RazerMixer053EProtocol.ProductId ||
        RazerKiyoDevices.SupportedProductIds.Contains(device.ProductId);

    public async Task<ProfileDeviceApplyResult> ApplyAsync(
        DeviceProfileApplyContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Device.Category != DeviceCategory.Accessory)
        {
            return new ProfileDeviceApplyResult(context.Device.Id, ProfileDeviceApplyStatus.Skipped, []);
        }

        if (context.Device.ProductId == RazerMixer053EProtocol.ProductId)
        {
            await using var service = await _connectMixer(context.Device, cancellationToken);
            return service is null
                ? Failed(context.Device.Id, "The audio mixer is not available.")
                : await ApplyMixerAsync(context, service, cancellationToken);
        }

        if (RazerKiyoDevices.SupportedProductIds.Contains(context.Device.ProductId))
        {
            using var service = await _connectKiyo(context.Device, cancellationToken);
            return service is null
                ? Failed(context.Device.Id, "The camera is not available.")
                : await ApplyKiyoAsync(context, service, cancellationToken);
        }

        return new ProfileDeviceApplyResult(context.Device.Id, ProfileDeviceApplyStatus.Skipped, []);
    }

    private static async Task<ProfileDeviceApplyResult> ApplyMixerAsync(
        DeviceProfileApplyContext context,
        RazerMixer053EService service,
        CancellationToken cancellationToken)
    {
        RazerMixer053EState state;
        try
        {
            state = await service.ReadStateAsync(cancellationToken);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return Failed(context.Device.Id, exception.Message);
        }

        if (!state.Available || state.Hardware is not { } hardware)
        {
            return Failed(context.Device.Id, "The audio mixer did not answer.");
        }

        var key = string.IsNullOrWhiteSpace(state.SerialNumber)
            ? ProfileResolver.GetDeviceKey(context.Device)
            : state.SerialNumber;
        var settings = ProfileResolver.ResolveWithDeviceKey(
            context.Document,
            context.Device,
            context.PowerSource,
            key).Mixer;
        var results = new List<ProfileSettingApplyResult>();

        if (settings.ChannelMutes is { Count: 4 } mutes)
        {
            for (var channel = 1; channel <= 4; channel++)
            {
                var desired = mutes[channel - 1];
                var itemKey = $"mixer.channel-{channel}-mute";
                if (hardware.IsMuted(channel) == desired)
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
                    continue;
                }

                try
                {
                    await service.SetChannelMuteAsync(channel, desired, cancellationToken);
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                }
            }
        }

        if (settings.MicMute is { } micMute)
        {
            const string itemKey = "mixer.mic-mute";
            if (hardware.MicMute == micMute)
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
            }
            else
            {
                try
                {
                    await service.SetMicMuteAsync(micMute, cancellationToken);
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                }
            }
        }

        if (settings.BrightnessPercent is { } brightness)
        {
            const string itemKey = "mixer.brightness";
            if (state.Brightness == brightness)
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
            }
            else
            {
                try
                {
                    await service.SetBrightnessAsync((byte)brightness, cancellationToken: cancellationToken);
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                }
            }
        }

        if (settings.Routing is { Count: MixerProfileSettings.RoutingCellCount } routing)
        {
            const string itemKey = "mixer.routing";
            try
            {
                var current = await service.ReadRoutingAsync(cancellationToken);
                if (!current.Available || current.Values is not { Count: MixerProfileSettings.RoutingCellCount } values)
                {
                    results.Add(new(
                        itemKey,
                        ProfileSettingApplyStatus.Failed,
                        current.Error ?? "The native mixer routing control is unavailable."));
                }
                else if (values.SequenceEqual(routing))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
                }
                else
                {
                    await service.SetRoutingAsync(routing, cancellationToken);
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
            }
        }

        if (settings.MicEqEnabled is not null || settings.MicEqBands is not null)
        {
            const string itemKey = "mixer.mic-eq";
            try
            {
                var current = await service.ReadMicEqAsync(cancellationToken);
                if (!current.Available ||
                    current.Enabled is not { } enabled ||
                    current.Bands is not { Count: MixerProfileSettings.MicEqBandCount } bands)
                {
                    results.Add(new(
                        itemKey,
                        ProfileSettingApplyStatus.Failed,
                        current.Error ?? "The native mixer microphone EQ control is unavailable."));
                }
                else
                {
                    var desiredEnabled = settings.MicEqEnabled ?? enabled;
                    var desiredBands = settings.MicEqBands ?? bands;
                    if (desiredEnabled == enabled && desiredBands.SequenceEqual(bands))
                    {
                        results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
                    }
                    else
                    {
                        await service.SetMicEqAsync(
                            settings.MicEqEnabled,
                            settings.MicEqBands,
                            cancellationToken);
                        results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                    }
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
            }
        }

        return new ProfileDeviceApplyResult(context.Device.Id, Status(results), results);
    }

    private static Task<ProfileDeviceApplyResult> ApplyKiyoAsync(
        DeviceProfileApplyContext context,
        IKiyoProfileDevice service,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RazerKiyoSnapshot snapshot;
        try
        {
            snapshot = service.ReadSnapshot();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return Task.FromResult(Failed(context.Device.Id, exception.Message));
        }

        var key = string.IsNullOrWhiteSpace(snapshot.SerialNumber)
            ? ProfileResolver.GetDeviceKey(context.Device)
            : snapshot.SerialNumber;
        var settings = ProfileResolver.ResolveWithDeviceKey(
            context.Document,
            context.Device,
            context.PowerSource,
            key).Kiyo;
        var results = new List<ProfileSettingApplyResult>();
        var current = snapshot;

        var hasWhiteBalanceAuto = settings.WhiteBalanceAuto is not null;
        var hasWhiteBalanceTemperature = settings.WhiteBalanceTemperature is not null;
        if (hasWhiteBalanceAuto || hasWhiteBalanceTemperature)
        {
            const string autoKey = "kiyo.white-balance-auto";
            const string temperatureKey = "kiyo.white-balance-temperature";
            if (current.WhiteBalance is not { } whiteBalance)
            {
                if (hasWhiteBalanceAuto)
                {
                    results.Add(new(autoKey, ProfileSettingApplyStatus.Failed,
                        "White balance is not available."));
                }
                if (hasWhiteBalanceTemperature)
                {
                    results.Add(new(temperatureKey, ProfileSettingApplyStatus.Failed,
                        "White balance is not available."));
                }
            }
            else
            {
                var auto = settings.WhiteBalanceAuto ?? whiteBalance.IsAuto;
                var temperature = settings.WhiteBalanceTemperature ?? whiteBalance.Value;
                var target = new RazerKiyoValue(temperature, auto);
                if (whiteBalance == target)
                {
                    if (hasWhiteBalanceAuto)
                    {
                        results.Add(new(autoKey, ProfileSettingApplyStatus.Skipped));
                    }
                    if (hasWhiteBalanceTemperature)
                    {
                        results.Add(new(temperatureKey, ProfileSettingApplyStatus.Skipped));
                    }
                }
                else if (!service.Api.HasFlag(RazerKiyoApi.WriteWhiteBalance))
                {
                    if (hasWhiteBalanceAuto)
                    {
                        results.Add(new(autoKey, ProfileSettingApplyStatus.Failed,
                            "White balance is read-only."));
                    }
                    if (hasWhiteBalanceTemperature)
                    {
                        results.Add(new(temperatureKey, ProfileSettingApplyStatus.Failed,
                            "White balance is read-only."));
                    }
                }
                else
                {
                    try
                    {
                        var updated = service.SetWhiteBalance(temperature, auto);
                        current = current with { WhiteBalance = updated };
                        if (hasWhiteBalanceAuto)
                        {
                            results.Add(new(autoKey, ProfileSettingApplyStatus.Applied));
                        }
                        if (hasWhiteBalanceTemperature)
                        {
                            results.Add(new(temperatureKey, ProfileSettingApplyStatus.Applied));
                        }
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        if (hasWhiteBalanceAuto)
                        {
                            results.Add(new(autoKey, ProfileSettingApplyStatus.Failed,
                                exception.Message));
                        }
                        if (hasWhiteBalanceTemperature)
                        {
                            results.Add(new(temperatureKey, ProfileSettingApplyStatus.Failed,
                                exception.Message));
                        }
                    }
                }
            }
        }

        if (settings.Brightness is { } brightness)
        {
            const string itemKey = "kiyo.brightness";
            if (current.Brightness?.Value == brightness)
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
            }
            else if (!service.Api.HasFlag(RazerKiyoApi.WriteBrightness))
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Failed,
                    "Brightness is read-only."));
            }
            else
            {
                try
                {
                    current = current with { Brightness = service.SetBrightness(brightness) };
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                }
            }
        }

        if (settings.Contrast is { } contrast)
        {
            const string itemKey = "kiyo.contrast";
            if (current.Contrast?.Value == contrast)
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
            }
            else if (!service.Api.HasFlag(RazerKiyoApi.WriteContrast))
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Failed,
                    "Contrast is read-only."));
            }
            else
            {
                try
                {
                    current = current with { Contrast = service.SetContrast(contrast) };
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                }
            }
        }

        if (settings.Saturation is { } saturation)
        {
            const string itemKey = "kiyo.saturation";
            if (current.Saturation?.Value == saturation)
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
            }
            else if (!service.Api.HasFlag(RazerKiyoApi.WriteSaturation))
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Failed,
                    "Saturation is read-only."));
            }
            else
            {
                try
                {
                    current = current with { Saturation = service.SetSaturation(saturation) };
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                }
            }
        }

        if (settings.FocusAuto is not null || settings.FocusValue is not null)
        {
            const string itemKey = "kiyo.focus";
            if (current.Focus is not { } focus)
            {
                results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, "Focus is not available."));
            }
            else
            {
                var auto = settings.FocusAuto ?? focus.IsAuto;
                var value = settings.FocusValue ?? focus.Value;
                var target = new RazerKiyoValue(value, auto);
                if (focus == target)
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Skipped));
                }
                else if (!service.Api.HasFlag(RazerKiyoApi.WriteCameraFocus))
                {
                    results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, "Focus is read-only."));
                }
                else
                {
                    try
                    {
                        current = current with { Focus = service.SetCameraFocus(value, auto) };
                        results.Add(new(itemKey, ProfileSettingApplyStatus.Applied));
                    }
                    catch (Exception exception) when (IsExpected(exception))
                    {
                        results.Add(new(itemKey, ProfileSettingApplyStatus.Failed, exception.Message));
                    }
                }
            }
        }

        return Task.FromResult(new ProfileDeviceApplyResult(context.Device.Id, Status(results), results));
    }

    private static async Task<RazerMixer053EService?> ConnectMixerAsync(
        DeviceDescriptor device,
        Action<string>? diagnostic,
        CancellationToken cancellationToken)
    {
        var connections = await RazerHeadsetAudioService.FindAllAsync(diagnostic, cancellationToken);
        var connection = SelectMixerConnection(connections, device.ProductId, device.Id);
        return connection is null || !connection.HasControlInterface ||
            connection.ProductId != device.ProductId ||
            connection.ProductId != RazerMixer053EProtocol.ProductId
            ? null
            : new RazerMixer053EService(connection.DevicePath, diagnostic);
    }

    internal static RazerHeadsetAudioConnection? SelectMixerConnection(
        IReadOnlyList<RazerHeadsetAudioConnection> connections, ushort productId, string deviceId)
    {
        var candidates = connections.Where(item => item.ProductId == productId).ToArray();
        return candidates.FirstOrDefault(item =>
                   StringComparer.OrdinalIgnoreCase.Equals(item.DevicePath, deviceId))
               // Legacy profile descriptors identify the model, so only an unambiguous device is safe.
               ?? (productId == RazerMixer053EProtocol.ProductId &&
                   StringComparer.OrdinalIgnoreCase.Equals(deviceId, "1532:053E") && candidates.Length == 1
                       ? candidates[0] : null);
    }

    private static async Task<IKiyoProfileDevice?> ConnectKiyoAsync(
        DeviceDescriptor device,
        Action<string>? diagnostic,
        CancellationToken cancellationToken)
    {
        var service = await RazerKiyoService.ConnectAsync(diagnostic, cancellationToken);
        if (service is null || service.ProductId != device.ProductId)
        {
            service?.Dispose();
            return null;
        }

        return new KiyoProfileDevice(service);
    }

    private static ProfileDeviceApplyStatus Status(List<ProfileSettingApplyResult> results) =>
        results.Any(item => item.Status == ProfileSettingApplyStatus.Failed)
            ? ProfileDeviceApplyStatus.Failed
            : results.Any(item => item.Status is ProfileSettingApplyStatus.Applied or
                ProfileSettingApplyStatus.AppliedUnverified)
                ? ProfileDeviceApplyStatus.Applied
                : ProfileDeviceApplyStatus.Skipped;

    private static ProfileDeviceApplyResult Failed(string deviceId, string error) =>
        new(deviceId, ProfileDeviceApplyStatus.Failed,
            [new("device", ProfileSettingApplyStatus.Failed, error)]);

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or
            System.ComponentModel.Win32Exception or TimeoutException;
}

internal interface IKiyoProfileDevice : IDisposable
{
    int ProductId { get; }
    RazerKiyoApi Api { get; }
    RazerKiyoSnapshot ReadSnapshot();
    RazerKiyoValue SetBrightness(int value);
    RazerKiyoValue SetContrast(int value);
    RazerKiyoValue SetSaturation(int value);
    RazerKiyoValue SetWhiteBalance(int temperature, bool auto);
    RazerKiyoValue SetCameraFocus(int value, bool auto);
}

internal sealed class KiyoProfileDevice(RazerKiyoService service) : IKiyoProfileDevice
{
    public int ProductId => service.ProductId;
    public RazerKiyoApi Api => service.Api;
    public RazerKiyoSnapshot ReadSnapshot() => service.ReadSnapshot();
    public RazerKiyoValue SetBrightness(int value) => service.SetBrightness(value);
    public RazerKiyoValue SetContrast(int value) => service.SetContrast(value);
    public RazerKiyoValue SetSaturation(int value) => service.SetSaturation(value);
    public RazerKiyoValue SetWhiteBalance(int temperature, bool auto) =>
        service.SetWhiteBalance(temperature, auto);
    public RazerKiyoValue SetCameraFocus(int value, bool auto) =>
        service.SetCameraFocus(value, auto);
    public void Dispose() => service.Dispose();
}
