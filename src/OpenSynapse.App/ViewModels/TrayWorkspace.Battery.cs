using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class TrayWorkspace
{
    /// <summary>
    /// Reads one tray entry by key. A missing battery is retried against that
    /// endpoint only; it must never fall back to a global HID rescan.
    /// </summary>
    internal async Task<PeripheralBattery?> ReadBatteryAsync(
        string key,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        if (key.StartsWith("razer-hid:", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("manifest:", StringComparison.OrdinalIgnoreCase))
        {
            var telemetryPaths = TelemetryBatteryDevicePaths();
            var row = _razerHid.Devices.FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals(HidKey(item, telemetryPaths), key));
            if (row is null) return null;
            var percent = await _razerHid.ReadBatteryPercentAsync(row, cancellationToken).ConfigureAwait(false);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, HidKey(row, telemetryPaths), row.IsCharging);
        }

        if (key.StartsWith("headset-audio:", StringComparison.OrdinalIgnoreCase))
        {
            var row = _accessories.HeadsetAudioDevices.FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals(HeadsetKey(item), key));
            if (row is null) return null;
            var percent = await ReadWithTimeoutAsync(
                token => RazerHeadsetAudioService.TryReadBatteryPercentAsync(row.Connection, null, token),
                cancellationToken,
                TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (percent is { } value) row.SetBatteryPercent(value);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, HeadsetKey(row));
        }

        if (key.StartsWith("blackshark:", StringComparison.OrdinalIgnoreCase))
        {
            var row = _blackSharkDevices().FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals(BlackSharkKey(item), key));
            if (row is null) return null;
            var percent = await ReadWithTimeoutAsync(
                token => ReadBlackSharkBatteryAsync(row.Connection, token),
                cancellationToken).ConfigureAwait(false);
            if (percent is { } value) row.SetCapabilityText(row.CapabilityText, value);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, BlackSharkKey(row));
        }

        if (key.StartsWith("keyboard:", StringComparison.OrdinalIgnoreCase))
        {
            var row = _accessories.KeyboardDevices.FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals(KeyboardKey(item), key));
            if (row is null) return null;
            var percent = await ReadWithTimeoutAsync(
                token => RazerKeyboardService.TryReadBatteryPercentAsync(
                    row.Connection, null, token),
                cancellationToken).ConfigureAwait(false);
            if (percent is { } value) row.SetBatteryPercent(value);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, KeyboardKey(row));
        }

        if (key.StartsWith("ble:", StringComparison.OrdinalIgnoreCase))
        {
            var row = _bleDevices().FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals($"ble:{item.Device.Id}", key));
            if (row is null) return null;
            var percent = await ReadWithTimeoutAsync(async token =>
            {
                using var service = await RazerBleDeviceService
                    .OpenAsync(row.Device, null, token).ConfigureAwait(false);
                return await service.TryReadBatteryPercentAsync(token).ConfigureAwait(false);
            }, cancellationToken, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, $"ble:{row.Device.Id}");
        }

        if (key.StartsWith("awble:", StringComparison.OrdinalIgnoreCase))
        {
            var row = _awBleDevices().FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals($"awble:{item.Device.Id}", key));
            if (row is null) return null;
            var percent = await ReadWithTimeoutAsync(async token =>
            {
                using var service = await RazerAwBleHeadsetService
                    .ConnectAsync(row.Device.Id, null, token).ConfigureAwait(false);
                return (await service.ReadBatteryAsync(token).ConfigureAwait(false)).HeadsetPercent;
            }, cancellationToken, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, $"awble:{row.Device.Id}");
        }

        if (key.StartsWith("apble:", StringComparison.OrdinalIgnoreCase))
        {
            var row = _apBleDevices().FirstOrDefault(item =>
                StringComparer.OrdinalIgnoreCase.Equals($"apble:{item.Device.Id}", key));
            if (row is null) return null;
            var percent = await ReadWithTimeoutAsync(async token =>
            {
                using var service = await RazerApBleHeadsetService
                    .ConnectAsync(row.Device.Id, null, token).ConfigureAwait(false);
                return (await service.ReadBatteryAsync(token).ConfigureAwait(false)).Percent;
            }, cancellationToken, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
            return new PeripheralBattery(
                row.Name, percent ?? row.BatteryPercent, row.IconGlyph, row, $"apble:{row.Device.Id}");
        }

        return null;
    }
}
