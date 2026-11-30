using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// One peripheral shown in the tray battery list. Source is the row the device page
/// uses, so clicking the entry can open that exact device.
/// </summary>
public sealed record PeripheralBattery(
    string Name,
    int? Percent,
    string Glyph,
    object Source,
    string Key,
    bool? IsCharging = null);

public sealed partial class TrayWorkspace
{
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(1);

    private readonly Func<IReadOnlyList<DeviceRowViewModel>> _devices;
    private readonly RazerHidWorkspace _razerHid;
    private readonly UsbAccessoriesWorkspace _accessories;
    private readonly Func<IReadOnlyList<BlackSharkDeviceRowViewModel>> _blackSharkDevices;
    private readonly Func<IReadOnlyList<RazerBleDeviceRowViewModel>> _bleDevices;
    private readonly Func<IReadOnlyList<RazerAwBleHeadsetRowViewModel>> _awBleDevices;
    private readonly Func<IReadOnlyList<RazerApBleHeadsetRowViewModel>> _apBleDevices;

    internal TrayWorkspace(
        Func<IReadOnlyList<DeviceRowViewModel>> devices,
        RazerHidWorkspace razerHid,
        UsbAccessoriesWorkspace accessories,
        Func<IReadOnlyList<BlackSharkDeviceRowViewModel>> blackSharkDevices,
        Func<IReadOnlyList<RazerBleDeviceRowViewModel>> bleDevices,
        Func<IReadOnlyList<RazerAwBleHeadsetRowViewModel>> awBleDevices,
        Func<IReadOnlyList<RazerApBleHeadsetRowViewModel>> apBleDevices)
    {
        _devices = devices;
        _razerHid = razerHid;
        _accessories = accessories;
        _blackSharkDevices = blackSharkDevices;
        _bleDevices = bleDevices;
        _awBleDevices = awBleDevices;
        _apBleDevices = apBleDevices;
    }

    /// <summary>
    /// Every peripheral the app can report a percentage for. Telemetry and the cached
    /// BLE values already carry a number; the HID sources are filled by
    /// <see cref="ReadBatteriesAsync"/>, so the tray can size itself before a read.
    /// </summary>
    public IReadOnlyList<PeripheralBattery> ConnectedBatteries
    {
        get
        {
            var claimed = ClaimedDevicePaths();
            var telemetryPaths = TelemetryBatteryDevicePaths();
            var batteries = TelemetryBatteries()
                .Concat(BatteryDevices().Select(row =>
                    new PeripheralBattery(
                        row.Name, row.BatteryPercent, row.IconGlyph, row, HidKey(row, telemetryPaths), row.IsCharging)))
                .Concat(HeadsetRows(claimed).Select(row =>
                    new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, HeadsetKey(row))))
                .Concat(BlackSharkRows(claimed).Select(row =>
                    new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, BlackSharkKey(row))))
                .Concat(KeyboardRows(claimed).Select(row =>
                    new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, KeyboardKey(row))))
                .Concat(_bleDevices().Select(row =>
                    new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"ble:{row.Device.Id}")))
                .Concat(_awBleDevices().Select(row =>
                    new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"awble:{row.Device.Id}")))
                .Concat(_apBleDevices()
                    .Where(row => RazerApBleHeadsetService.SupportsBattery(row.Device))
                    .Select(row =>
                    new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"apble:{row.Device.Id}")))
                .ToArray();
            return CollapseDuplicates(batteries);
        }
    }

    /// <summary>
    /// Reads one command per HID source. BLE never opens a session here: its page caches
    /// the percentage, and reconnecting every ten seconds would fight that session.
    /// </summary>
    public async Task<IReadOnlyList<PeripheralBattery>> ReadBatteriesAsync(
        CancellationToken cancellationToken = default)
    {
        // Snapshot every source before the first await: these are UI-thread
        // ObservableCollections and the continuation can resume on a pool thread.
        var claimed = ClaimedDevicePaths();
        var telemetryPaths = TelemetryBatteryDevicePaths();
        var telemetry = TelemetryBatteries();
        var hidRows = BatteryDevices().ToArray();
        var headsetRows = HeadsetRows(claimed).ToArray();
        var blackSharkRows = BlackSharkRows(claimed).ToArray();
        var keyboardRows = KeyboardRows(claimed).ToArray();
        var bleRows = _bleDevices().ToArray();
        var awBleRows = _awBleDevices().ToArray();
        var apBleRows = _apBleDevices()
            .Where(row => RazerApBleHeadsetService.SupportsBattery(row.Device)).ToArray();
        var headsetBusy = _accessories.SelectedHeadsetAudio?.IsBusy == true;

        var results = new List<PeripheralBattery>(telemetry);
        foreach (var row in hidRows)
        {
            results.Add(new PeripheralBattery(
                row.Name,
                await _razerHid.ReadBatteryPercentAsync(row, cancellationToken).ConfigureAwait(false),
                row.IconGlyph,
                row, HidKey(row, telemetryPaths), row.IsCharging));
        }
        foreach (var row in headsetRows)
        {
            var percent = headsetBusy
                ? null
                : await ReadWithTimeoutAsync(
                    token => RazerHeadsetAudioService.TryReadBatteryPercentAsync(
                        row.Connection, null, token),
                    cancellationToken,
                    TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            if (percent is { } value)
            {
                row.SetBatteryPercent(value);
            }
            results.Add(new PeripheralBattery(
                row.Name,
                percent ?? row.BatteryPercent,
                row.IconGlyph, row, HeadsetKey(row)));
        }
        foreach (var row in blackSharkRows)
        {
            var percent = await ReadWithTimeoutAsync(
                token => ReadBlackSharkBatteryAsync(row.Connection, token),
                cancellationToken).ConfigureAwait(false);
            if (percent is { } value)
            {
                row.SetCapabilityText(row.CapabilityText, value);
            }
            results.Add(new PeripheralBattery(
                row.Name,
                percent ?? row.BatteryPercent,
                row.IconGlyph, row, BlackSharkKey(row)));
        }
        foreach (var row in keyboardRows)
        {
            var percent = await ReadWithTimeoutAsync(
                token => RazerKeyboardService.TryReadBatteryPercentAsync(
                    row.Connection, null, token),
                cancellationToken).ConfigureAwait(false);
            if (percent is { } value)
            {
                row.SetBatteryPercent(value);
            }
            results.Add(new PeripheralBattery(
                row.Name,
                percent ?? row.BatteryPercent,
                row.IconGlyph, row, KeyboardKey(row)));
        }

        results.AddRange(bleRows.Select(row =>
            new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"ble:{row.Device.Id}")));
        results.AddRange(awBleRows.Select(row =>
            new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"awble:{row.Device.Id}")));
        results.AddRange(apBleRows.Select(row =>
            new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"apble:{row.Device.Id}")));
        return CollapseDuplicates(results);
    }

    private static async Task<int?> ReadBlackSharkBatteryAsync(
        BlackSharkHeadsetConnection connection,
        CancellationToken cancellationToken)
    {
        await using var service = await BlackSharkHeadsetService
            .OpenAsync(connection, null, cancellationToken).ConfigureAwait(false);
        return await service.TryReadBatteryPercentAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// A sleeping device must not hold the strip hostage, so each source gets one second
    /// and then reports nothing. A cancelled tray read still propagates.
    /// </summary>
    private static async Task<int?> ReadWithTimeoutAsync(
        Func<CancellationToken, Task<int?>> read,
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout ?? ReadTimeout);
        try
        {
            return await read(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
            System.ComponentModel.Win32Exception or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private IReadOnlyList<PeripheralBattery> TelemetryBatteries() =>
        _devices()
            .Where(row => row.BatteryPercent is not null && row.HardwareCategory != DeviceCategory.Laptop)
            .Select(row => new PeripheralBattery(row.Name, row.BatteryPercent, row.IconGlyph, row, $"manifest:{row.Id}"))
            .ToArray();

    private HashSet<string> TelemetryBatteryDevicePaths() =>
        _devices()
            .Where(row => row.ProtocolFamily == DeviceProtocolFamilies.Viper)
            .Select(row => row.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static IReadOnlyList<PeripheralBattery> CollapseDuplicates(
        IEnumerable<PeripheralBattery> batteries) =>
        batteries
            .GroupBy(battery => battery.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.First())
            .ToArray();

    private IEnumerable<RazerHidDeviceRowViewModel> BatteryDevices() =>
        _razerHid.Devices.Where(row => row.CanReadBattery &&
            row.HardwareCategory != DeviceCategory.Laptop);

    /// <summary>Paths the RazerHid rows already cover, so nothing is listed twice.</summary>
    private HashSet<string> ClaimedDevicePaths() =>
        _razerHid.Devices
            .Select(row => row.BatteryReadConnection.DevicePath)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private IEnumerable<RazerHeadsetAudioDeviceRowViewModel> HeadsetRows(HashSet<string> claimed) =>
        _accessories.HeadsetAudioDevices.Where(row =>
            !claimed.Contains(row.Connection.DevicePath) &&
            RazerHeadsetAudioService.SupportsBattery(row.Connection));

    private IEnumerable<BlackSharkDeviceRowViewModel> BlackSharkRows(HashSet<string> claimed) =>
        _blackSharkDevices().Where(row =>
            row.Connection.Wireless && !claimed.Contains(row.Connection.DevicePath));

    private IEnumerable<RazerKeyboardDeviceRowViewModel> KeyboardRows(HashSet<string> claimed) =>
        _accessories.KeyboardDevices.Where(row =>
            !claimed.Contains(row.Connection.DevicePath) &&
            RazerKeyboardService.SupportsBattery(row.Connection));

    private static string HidKey(RazerHidDeviceRowViewModel row, HashSet<string> telemetryPaths)
    {
        var path = row.BatteryReadConnection.DevicePath;
        return path is not null && telemetryPaths.Contains(path)
            ? $"manifest:{path}"
            : $"razer-hid:{row.Connection.InstanceId}";
    }

    private static string HeadsetKey(RazerHeadsetAudioDeviceRowViewModel row) =>
        $"headset-audio:{row.Connection.DevicePath}";

    private static string BlackSharkKey(BlackSharkDeviceRowViewModel row) =>
        $"blackshark:{row.Connection.DevicePath}";

    private static string KeyboardKey(RazerKeyboardDeviceRowViewModel row) =>
        $"keyboard:{row.Connection.DevicePath}";
}
