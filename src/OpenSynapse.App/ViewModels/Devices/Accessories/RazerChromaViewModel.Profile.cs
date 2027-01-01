using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerChromaViewModel
{
    private string ProfileDeviceKey => string.IsNullOrWhiteSpace(_serial)
        ? $"1532:{_connection.ProductId:X4}"
        : _serial;

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (_connection.Channel == RazerChromaChannel.None || _getProfile?.Invoke() is not { } document)
        {
            return;
        }

        var descriptor = new DeviceDescriptor(
            _connection.DevicePath,
            _connection.Name,
            0x1532,
            _connection.ProductId,
            DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation,
            91,
            1,
            2,
            "chroma",
            DeviceCategory.Lighting);
        var applier = new ChromaProfileApplier(
            (_, _) => Task.FromResult<RazerChromaStandardService?>(OpenService()),
            diagnostic: _diagnostic);
        await applier.ApplyAsync(
            new DeviceProfileApplyContext(
                document,
                descriptor,
                powerSource,
                ProfileResolver.Resolve(document, descriptor, powerSource)),
            cancellationToken);

        if (Body?.Thermal is { IsPwm: true } thermal && HasExplicitThermal(document, powerSource))
        {
            var resolved = ProfileResolver.ResolveWithDeviceKey(
                document, descriptor, powerSource, ProfileDeviceKey).Thermal;
            await thermal.ApplyPersistedThermalAsync(resolved, cancellationToken);
        }
        if (Body?.MonitorStand is { } monitorStand)
        {
            await monitorStand.ApplyPersistedProfileAsync(powerSource, cancellationToken);
        }
        if (Body?.Haptics is { } haptics)
        {
            try
            {
                await haptics.ApplyPersistedProfileAsync(
                    document,
                    descriptor,
                    powerSource,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                IsExpectedException(exception) || exception is InvalidDataException or
                    NotSupportedException or TimeoutException)
            {
                _diagnostic?.Invoke($"haptics profile replay failed: {exception.Message}");
                if (string.IsNullOrEmpty(ErrorText)) ErrorText = exception.Message;
            }
        }
        if (RazerChromaStandardService.IsWirelessArgbProduct(_connection.ProductId))
        {
            try
            {
                await RestoreWirelessProfileAsync(
                    document,
                    descriptor,
                    powerSource,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                IsExpectedException(exception) || exception is InvalidDataException or
                    NotSupportedException or TimeoutException)
            {
                _diagnostic?.Invoke($"wireless-argb profile replay failed: {exception.Message}");
                if (string.IsNullOrEmpty(ErrorText)) ErrorText = exception.Message;
            }
        }
        if (Body?.Raptor is { } raptor)
        {
            try
            {
                await raptor.ApplyPersistedProfileAsync(powerSource, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (
                IsExpectedException(exception) || exception is InvalidDataException or
                    NotSupportedException or TimeoutException)
            {
                _diagnostic?.Invoke($"raptor panel profile replay failed: {exception.Message}");
                if (string.IsNullOrEmpty(ErrorText)) ErrorText = exception.Message;
            }
        }
    }

    private bool HasExplicitThermal(ProfileDocument document, PowerSourceKind powerSource)
    {
        var active = ActiveProfileDefinition(document);
        var power = powerSource switch
        {
            PowerSourceKind.FullPowerAdapter => active.PluggedIn?.Thermal,
            PowerSourceKind.LowPowerAdapter => active.LowPowerAdapter?.Thermal,
            PowerSourceKind.Battery => active.OnBattery?.Thermal,
            _ => null,
        };
        DeviceProfileSettings? device = null;
        if (active.Devices.TryGetValue(ProfileDeviceKey, out var exact))
        {
            device = exact;
        }
        else
        {
            foreach (var pair in active.Devices)
            {
                if (StringComparer.OrdinalIgnoreCase.Equals(pair.Key, ProfileDeviceKey))
                {
                    device = pair.Value;
                    break;
                }
            }
        }
        return RazerPwmThermalDefaults.IsExplicitlyConfigured(power) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(device?.Thermal) ||
            RazerPwmThermalDefaults.IsExplicitlyConfigured(active.Global?.Thermal);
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

    private static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string EncodeArgbFrame(IReadOnlyList<RazerHidColor> colors) =>
        Convert.ToBase64String(
            colors.SelectMany(color => new[] { color.Red, color.Green, color.Blue }).ToArray());

    private async Task RestoreArgbFrameAsync(
        RazerHidSpecialLightingConnection connection,
        byte port,
        string? previousFrame)
    {
        if (string.IsNullOrWhiteSpace(previousFrame) || _specialLighting is null)
        {
            return;
        }

        try
        {
            var bytes = Convert.FromBase64String(previousFrame);
            var colors = Enumerable.Range(0, bytes.Length / 3)
                .Select(index => new RazerHidColor(
                    bytes[index * 3],
                    bytes[index * 3 + 1],
                    bytes[index * 3 + 2]))
                .ToArray();
            await _specialLighting.SetArgbFrameAsync(
                connection, port, colors, CancellationToken.None);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            // The save failure is the actionable error; restore is best effort.
        }
    }
}
