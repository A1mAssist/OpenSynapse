using System.Collections.Concurrent;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OpenSynapse.App.Runtime;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private const int DeviceCardDecodeWidth = 256;
    private readonly Dictionary<string, string> _deviceSerials = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(ushort, int), ImageSource> _deviceImageCache = new();
    private readonly ConcurrentDictionary<(ushort, int), bool> _deviceImageRequests = new();
    private IReadOnlyList<ConnectedDeviceRowViewModel>? _connectedDevicesCache;
    private StudioDeviceVisualLoader? _deviceImages;

    public IReadOnlyList<ConnectedDeviceRowViewModel> ConnectedDevices =>
        _connectedDevicesCache ??= BuildConnectedDevices();

    private IReadOnlyList<ConnectedDeviceRowViewModel> BuildConnectedDevices() =>
        // The Viper is listed once, through the shared RazerHid row. Keep the registry
        // card when that endpoint did not resolve, so the device never disappears.
        Devices
            .Where(device => device.ProtocolFamily != DeviceProtocolFamilies.Viper ||
                !RazerHid.Devices.Any(hid => hid.Connection.Definition.ProductId == device.ProductId))
            .Select(device => new ConnectedDeviceRowViewModel(device))
            .Concat(RazerHid.Devices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(PackMice.Rows.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(RazerHid.KrakenDevices
                .Where(kraken => !IsKrakenCoveredByAudioPage(kraken))
                .Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(BlackSharkDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(Accessories.HeadsetAudioDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(Accessories.KeyboardDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(Accessories.GamepadDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(CoolingPad.IsConnected
                ? [new ConnectedDeviceRowViewModel(CoolingPad)]
                : [])
            .Concat(Kiyo.IsConnected
                ? [new ConnectedDeviceRowViewModel(Kiyo)]
                : [])
            // A device that already has a native row answers Chroma discovery too; its
            // lighting page opens from there, so list the device once.
            .Concat(Accessories.ChromaDevices
                // The Viper and the Basilisk V4 family own a RazerHid card; the shared
                // lighting card is embedded in that page, not listed beside it.
                .Where(chroma =>
                    !Devices.Any(native => native.ProductId == chroma.Connection.ProductId) &&
                    !RazerHid.Devices.Any(hid =>
                        hid.Connection.ShowsDeviceCard &&
                        chroma.Connection.IsForDevice(hid.Connection)))
                .Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(BleDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(Accessories.RazerIot.HasDevices
                ? [new ConnectedDeviceRowViewModel(Accessories.RazerIot)]
                : [])
            .Concat(AwBleHeadsetDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat(ApBleHeadsetDevices.Select(device => new ConnectedDeviceRowViewModel(device)))
            .Concat([new ConnectedDeviceRowViewModel(Hue)])
            .Where(device => device.IsVisible)
            // The laptop owns the Blade page and must stay in the first cards even
            // when its 91-byte control channel is temporarily unavailable.
            .OrderBy(device => device.Category == DeviceCategory.Laptop ? 0 : device.IsReady ? 1 : 2)
            .ThenBy(device => device.SortOrder)
            .ThenBy(device => device.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// A headset whose lighting connection matches an audio page shows that lighting on
    /// the audio page, so a lighting-only row would be the same device twice.
    /// </summary>
    private bool IsKrakenCoveredByAudioPage(RazerHidKrakenDeviceRowViewModel kraken) =>
        Accessories.HeadsetAudioDevices.Any(audio =>
            StringComparer.OrdinalIgnoreCase.Equals(
                RazerHid.FindKrakenConnection(audio.Connection)?.InstanceId,
                kraken.Connection.InstanceId));

    public IReadOnlyList<HomeDeviceOption> HomeDevices => DeviceSelectorItems
        .Select(item => new HomeDeviceOption(item.Name, HomeDeviceIdentity(item), HomeDeviceSource(item), item.IconGlyph))
        .OrderBy(item => item.Source switch
        {
            DeviceRowViewModel row => row.HardwareCategory,
            RazerHidDeviceRowViewModel row => row.HardwareCategory,
            PackMouseViewModel => DeviceCategory.Mouse,
            RazerHidKrakenDeviceRowViewModel row => row.HardwareCategory,
            _ => DeviceCategory.Accessory,
        })
        .ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(item => item.Identity, StringComparer.OrdinalIgnoreCase)
        .ToArray();

    private object? HomeDeviceSource(DeviceSelectorItemViewModel item) => item.Source ?? item.Kind switch
    {
        DeviceSelectorItemKind.Blade => Devices.FirstOrDefault(row => DeviceProtocolFamilies.IsBlade(row.ProtocolFamily)),
        DeviceSelectorItemKind.CoolingPad => CoolingPad,
        DeviceSelectorItemKind.Kiyo => Kiyo,
        _ => null,
    };

    private static string HomeDeviceIdentity(DeviceSelectorItemViewModel item) =>
        item.Source is { } source ? DeviceSourceIdentity(source, item.Name) : item.Name;

    internal static string DeviceSourceIdentity(object source, string fallback) => source switch
    {
        DeviceRowViewModel row => row.Id,
        RazerHidDeviceRowViewModel row => row.Connection.InstanceId,
        PackMouseViewModel row => row.Editor.Device.InstanceId ?? row.Editor.Device.Id,
        RazerHidKrakenDeviceRowViewModel row => row.Connection.InstanceId,
        BlackSharkDeviceRowViewModel row => row.Connection.DevicePath,
        RazerHeadsetAudioDeviceRowViewModel row => row.Connection.DevicePath,
        RazerKeyboardDeviceRowViewModel row => row.Connection.DevicePath,
        RazerGamepadDeviceRowViewModel row => row.Connection.DevicePath,
        RazerChromaDeviceRowViewModel row => row.Connection.DevicePath,
        RazerBleDeviceRowViewModel row => row.Device.Id,
        RazerAwBleHeadsetRowViewModel row => row.Device.Id,
        RazerApBleHeadsetRowViewModel row => row.Device.Id,
        _ => fallback,
    };

    private bool _pairingSourceSelected;

    public bool CanPairNewDevice =>
        !IsLiteMode && _pairingSourceSelected &&
        RazerHid.Devices.Any(device => device.CanPairNewDevice);

    internal void SetPairingSource(object? source)
    {
        var selected = source is RazerHidDeviceRowViewModel { CanPairNewDevice: true };
        if (_pairingSourceSelected == selected) return;
        _pairingSourceSelected = selected;
        OnPropertyChanged(nameof(CanPairNewDevice));
    }

    private bool _batteryPrimeRunning;
    private bool _batteryPrimeRequested;

    /// <summary>
    /// Fills missing battery values at startup, on discovery changes, and on taskbar
    /// retries. Concurrent requests are merged and active detail sessions are skipped.
    /// </summary>
    internal async Task PrimeDeviceBatteriesAsync(CancellationToken cancellationToken, IReadOnlySet<string>? refreshKeys = null)
    {
        if (_batteryPrimeRunning)
        {
            _batteryPrimeRequested = true;
            return;
        }

        _batteryPrimeRunning = true;
        try
        {
            do
            {
                _batteryPrimeRequested = false;
                await PrimeRazerHidBatteriesAsync(cancellationToken);
                await PrimeBleBatteriesAsync(cancellationToken, refreshKeys);
                await PrimeAwBleBatteriesAsync(cancellationToken, refreshKeys);
                await PrimeApBleBatteriesAsync(cancellationToken, refreshKeys);
                await PrimeAccessoryBatteriesAsync(cancellationToken);
            }
            while (_batteryPrimeRequested && !cancellationToken.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            _batteryPrimeRunning = false;
        }
    }

    private async Task PrimeRazerHidBatteriesAsync(CancellationToken cancellationToken)
    {
        foreach (var row in RazerHid.Devices.Where(row =>
                     row.BatteryPercent is null &&
                     row.Connection.Capabilities.Contains(RazerHidBackendCapability.BatteryRead)).ToArray())
        {
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(1));
                await RazerHid.ReadBatteryPercentAsync(row, timeout.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // A silent device keeps the card without a battery number.
            }
        }
    }

    private void RefreshDeviceOverviewVisibility()
    {
        _connectedDevicesCache = null;
        OnPropertyChanged(nameof(ConnectedDevices));
        OnPropertyChanged(nameof(EmptyStateText));
        OnPropertyChanged(nameof(EmptyStateVisibility));
        Blade.RefreshDeviceOverview();
        OnPropertyChanged(nameof(CanPairNewDevice));
        // Card art comes from the same product-image cache the lighting studio fills.
        ApplyDeviceImages();
        MemoryTrace.Snapshot("devices-refresh");
    }

    private void ApplyDeviceImages()
    {
        foreach (var row in ConnectedDevices)
        {
            var key = row.ImageKey;
            if (key.ProductId == 0)
            {
                continue;
            }

            if (_deviceImageCache.TryGetValue(key, out var cached))
            {
                row.SetProductImage(cached);
            }
            else if (_deviceImageRequests.TryAdd(key, true))
            {
                _ = LoadDeviceImageAsync(key);
            }
        }
    }

    private async Task LoadDeviceImageAsync((ushort ProductId, int EditionId) key)
    {
        _deviceImages ??= new StudioDeviceVisualLoader();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var image = await _deviceImages
                .LoadProductImageAsync(key.ProductId, name: null, timeout.Token, key.EditionId)
                .ConfigureAwait(false);
            if (image.State != StudioProductImageState.Loaded || image.Path is not { } sourcePath)
            {
                return;
            }

            var path = await DeviceCardImage
                .EnsureCroppedAsync(sourcePath, timeout.Token)
                .ConfigureAwait(false);

            // Match both fields again on the UI thread: a receiver may have been re-paired.
            _dispatcher?.TryEnqueue(() =>
            {
                var bitmap = CreateDeviceCardImage(path);
                // A temporary fallback must not suppress the next attempt to fetch the edition.
                _deviceImageCache[image.UsesBaseArtwork ? (key.ProductId, 0) : key] = bitmap;
                MemoryTrace.DeviceImageCacheCount = _deviceImageCache.Count;
                foreach (var row in ConnectedDevices.Where(row => row.ImageKey == key))
                {
                    row.SetProductImage(bitmap);
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception) when (
            exception is IOException or HttpRequestException or
                InvalidOperationException or UriFormatException)
        {
        }
        finally
        {
            _deviceImageRequests.TryRemove(key, out _);
        }
    }

    // DecodePixelWidth must be set before UriSource or the decoder ignores it.
    private static ImageSource CreateDeviceCardImage(string path)
    {
        var image = new BitmapImage { DecodePixelWidth = DeviceCardDecodeWidth };
        image.UriSource = new Uri(path);
        return image;
    }

    private void RefreshDeviceLists()
    {
        RefreshDeviceSelectorItems();
        RefreshDeviceOverviewVisibility();
        Profiles.RefreshDeviceDetails();
    }

    private async Task<string?> GetDeviceSerialAsync(DeviceDescriptor? device, CancellationToken cancellationToken)
    {
        if (device is not { Access: DeviceAccessState.Available }) return null;
        if (_deviceSerials.TryGetValue(device.Id, out var serial)) return serial;
        serial = await WindowsHidDiscovery.TryReadSerialNumberAsync(device.Id, cancellationToken);
        if (!string.IsNullOrWhiteSpace(serial)) _deviceSerials[device.Id] = serial;
        return serial;
    }

    private async Task RefreshAttachedDevicesAsync(CancellationToken cancellationToken)
    {
        PackMice.Refresh();
        Diagnostics.CaptureAccessorySnapshot();
        // One unplugged or unresponsive accessory must not abort the whole refresh:
        // that used to surface as a generic probe failure and tear down unrelated device pages.
        await RefreshAccessoryAsync("blackshark", RefreshBlackSharkAsync, cancellationToken);
        await RefreshAccessoryAsync("headset-audio", Accessories.RefreshHeadsetAudioAsync, cancellationToken);
        await RefreshAccessoryAsync("keyboard", Accessories.RefreshKeyboardsAsync, cancellationToken);
        await RefreshAccessoryAsync("gamepad", Accessories.RefreshGamepadsAsync, cancellationToken);
        await RefreshAccessoryAsync("cooling-pad", CoolingPad.RefreshAsync, cancellationToken);
        await RefreshAccessoryAsync("kiyo", Kiyo.RefreshAsync, cancellationToken);
        await RefreshAccessoryAsync("chroma", Accessories.RefreshChromaAsync, cancellationToken);
        await RefreshAccessoryAsync("ble", RefreshBleAsync, cancellationToken);
        await RefreshAccessoryAsync("aw-ble", RefreshAwBleAsync, cancellationToken);
        await RefreshAccessoryAsync("ap-ble", RefreshApBleAsync, cancellationToken);
    }

    private async Task RefreshAccessoryAsync(
        string label,
        Func<CancellationToken, Task> refresh,
        CancellationToken cancellationToken)
    {
        try
        {
            await refresh(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("devices", $"{label} refresh failed: {exception}");
        }
    }

    private IEnumerable<AccessoryDiagnostic> ReadAccessoryDiagnostics()
    {
        static string? Error(string path, string? selectedPath, string? error) =>
            StringComparer.OrdinalIgnoreCase.Equals(path, selectedPath) ? error : null;
        foreach (var row in BlackSharkDevices)
            yield return new("blackshark:" + row.Connection.DevicePath, row.Name,
                AppStrings.Text("BlackSharkHeadsetCategory"),
                row.Identity + " | " + row.Connection.DevicePath, row.Status,
                Error(row.Connection.DevicePath, SelectedBlackShark?.DevicePath, SelectedBlackShark?.ErrorText));
        foreach (var row in Accessories.HeadsetAudioDevices)
            yield return new("headset-audio:" + row.Connection.DevicePath, row.Name,
                AppStrings.Text("RazerHidHeadsetCategory"),
                row.Identity + " | " + row.Connection.DevicePath, row.Status,
                Error(row.Connection.DevicePath, Accessories.SelectedHeadsetAudio?.DevicePath,
                    string.Join(Environment.NewLine, new[] { Accessories.SelectedHeadsetAudio?.ErrorText,
                        Accessories.SelectedHeadsetAudio?.Mixer053E?.ErrorText }.Where(error => !string.IsNullOrWhiteSpace(error)))));
        foreach (var row in Accessories.KeyboardDevices)
            yield return new("keyboard:" + row.Connection.DevicePath, row.Name,
                AppStrings.Text("RazerKeyboardCategory"),
                row.Identity + " | " + row.Connection.DevicePath, row.Status,
                Error(row.Connection.DevicePath, Accessories.SelectedKeyboard?.DevicePath, Accessories.SelectedKeyboard?.ErrorText));
        foreach (var row in Accessories.GamepadDevices)
            yield return new("gamepad:" + row.Connection.DevicePath, row.Name,
                AppStrings.Text("RazerGamepadCategory"),
                row.Identity + " | " + row.Connection.DevicePath, row.Status,
                Error(row.Connection.DevicePath, Accessories.SelectedGamepad?.DevicePath, Accessories.SelectedGamepad?.ErrorText));
        foreach (var row in Accessories.ChromaDevices)
            yield return new("chroma:" + row.Connection.DevicePath, row.Name, "Chroma",
                row.Identity + " | " + row.Connection.DevicePath, row.Status,
                Error(row.Connection.DevicePath, Accessories.SelectedChroma?.DevicePath, Accessories.SelectedChroma?.ErrorText));
        foreach (var row in BleDevices)
            yield return new("ble:" + row.Device.Id, row.Name,
                AppStrings.Text("LeviathanBluetooth"), row.Identity + " | " + row.Device.Id, row.Status,
                Error(row.Device.Id, SelectedBle?.DeviceId, SelectedBle?.ErrorText));
        foreach (var row in AwBleHeadsetDevices)
            yield return new("aw-ble:" + row.Device.Id, row.Name,
                AppStrings.Text("RazerHidHeadsetCategory"), row.Identity + " | " + row.Device.Id, row.Status,
                Error(row.Device.Id, SelectedAwBleHeadset?.Device.Id, SelectedAwBleHeadset?.ErrorText));
        foreach (var row in ApBleHeadsetDevices)
            yield return new("ap-ble:" + row.Device.Id, row.Name,
                AppStrings.Text("RazerHidHeadsetCategory"), row.Identity + " | " + row.Device.Id, row.Status,
                Error(row.Device.Id, SelectedApBleHeadset?.Device.Id, SelectedApBleHeadset?.ErrorText));
        if (CoolingPad.IsConnected || CoolingPad.HasError)
            yield return new("cooling-pad", CoolingPad.Name,
                AppStrings.Text("CoolingPadCategory"), CoolingPad.Identity, CoolingPad.StatusText, CoolingPad.ErrorText);
        if (Kiyo.IsConnected || Kiyo.HasError)
            yield return new("kiyo", Kiyo.Name,
                AppStrings.Text("KiyoCategory"), Kiyo.Identity, Kiyo.StatusText, Kiyo.ErrorText);
        // Unpaired bridges are onboarding candidates, not devices yet.
        if (Hue.IsConfigured)
            yield return new("hue:" + Hue.BridgeHost, AppStrings.Text("HueTitle"),
                AppStrings.Text("HueTitle"), Hue.DeviceIdentity, Hue.DeviceStatusText, Hue.ErrorText);
    }
}
