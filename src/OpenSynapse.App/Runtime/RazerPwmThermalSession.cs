using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.Runtime;

internal sealed record RazerPwmThermalSession(
    RazerChromaDeviceConnection Connection,
    RazerPwmThermalRuntime Runtime,
    string DeviceKey) : IAsyncDisposable
{
    internal async Task ApplyProfileAsync(ProfileDocument document, PowerSourceKind powerSource,
        CancellationToken cancellationToken, bool applyDefaultIfInactive)
    {
        var active = ActiveProfileDefinition(document);
        var powerLayer = powerSource switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter,
            PowerSourceKind.Battery => active.OnBattery,
            _ => null,
        };
        var deviceSettings = FindProfileDevice(active, DeviceKey);
        var explicitConfigured =
            RazerPwmThermalDefaults.IsExplicitlyConfigured(powerLayer?.Thermal) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(deviceSettings?.Thermal) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(active.Global?.Thermal);
        if (!explicitConfigured &&
            !(applyDefaultIfInactive && Runtime.HasAppliedSettings))
        {
            return;
        }

        var target = explicitConfigured
            ? ProfileResolver.ResolveWithDeviceKey(
                document,
                new DeviceDescriptor(
                    Connection.DevicePath,
                    Connection.Name,
                    0x1532,
                    Connection.ProductId,
                    DeviceAccessState.Available,
                    DeviceCapabilityState.PendingValidation,
                    65,
                    0,
                    0,
                    "thermal",
                    DeviceCategory.Accessory,
                    Connection.InstanceId),
                powerSource,
                DeviceKey).Thermal
            : RazerPwmThermalDefaults.Create();
        await Runtime.ApplySettingsAsync(target, cancellationToken).ConfigureAwait(true);
    }

    private static ProfileDefinition ActiveProfileDefinition(ProfileDocument document)
    {
        if (document.Profiles.TryGetValue(document.ActiveProfileName, out var active) &&
            active is not null)
        {
            return active;
        }
        return new ProfileDefinition
        {
            Global = document.Global,
            Devices = document.Devices,
            PluggedIn = document.PluggedIn,
            LowPowerAdapter = document.LowPowerAdapter,
            OnBattery = document.OnBattery,
        };
    }

    private static DeviceProfileSettings? FindProfileDevice(
        ProfileDefinition profile,
        string deviceKey)
    {
        if (profile.Devices.TryGetValue(deviceKey, out var exact))
        {
            return exact;
        }
        foreach (var pair in profile.Devices)
        {
            if (StringComparer.OrdinalIgnoreCase.Equals(pair.Key, deviceKey))
            {
                return pair.Value;
            }
        }
        return null;
    }

    public ValueTask DisposeAsync() => Runtime.DisposeAsync();
}
