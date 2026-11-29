using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;

namespace OpenSynapse.Windows.Devices;

/// <summary>Finds paired AP-BLE audio devices on the three known GATT layouts.</summary>
public static class RazerApBleDiscovery
{
    public static async Task<IReadOnlyList<RazerBleDevice>> FindAsync(
        CancellationToken cancellationToken = default)
    {
        var devices = new Dictionary<string, RazerBleDevice>(StringComparer.OrdinalIgnoreCase);
        var paired = await DeviceInformation.FindAllAsync(
            BluetoothLEDevice.GetDeviceSelectorFromPairingState(true)).AsTask(cancellationToken)
            .ConfigureAwait(false);
        foreach (var item in paired)
        {
            if (!LooksLikeRazerAudio(item.Name))
            {
                continue;
            }

            try
            {
                using var bluetooth = await BluetoothLEDevice.FromIdAsync(item.Id).AsTask(cancellationToken)
                    .ConfigureAwait(false);
                if (bluetooth is null)
                {
                    continue;
                }

                var services = await bluetooth.GetGattServicesAsync(BluetoothCacheMode.Uncached)
                    .AsTask(cancellationToken).ConfigureAwait(false);
                try
                {
                    if (services.Status != GattCommunicationStatus.Success)
                    {
                        continue;
                    }
                    foreach (var service in services.Services)
                    {
                        var productId = ResolveProductId(service.DeviceId, item.Name);
                        var candidate = new RazerBleDevice(bluetooth.DeviceId, item.Name, productId);
                        if (!await HasKnownLayoutAsync(candidate, service, cancellationToken).ConfigureAwait(false))
                        {
                            continue;
                        }

                        var name = RazerHeadsetAudioService.Products.TryGetValue(productId, out var known)
                            ? known
                            : item.Name;
                        devices.TryAdd(
                            bluetooth.DeviceId,
                            new RazerBleDevice(bluetooth.DeviceId, name, productId));
                        break;
                    }
                }
                finally
                {
                    foreach (var service in services.Services)
                    {
                        service.Dispose();
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A paired classic endpoint without GATT services is not an error here.
            }
        }

        return devices.Values.ToArray();
    }

    internal static bool LooksLikeRazerAudio(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (AudioKeywords.Any(keyword => name.Contains(keyword, StringComparison.OrdinalIgnoreCase)) ||
         RazerHeadsetAudioService.Products.Values.Any(
             product => name.Contains(WithoutVendor(product), StringComparison.OrdinalIgnoreCase)));

    private static readonly string[] AudioKeywords =
    [
        "BlackShark", "Kraken", "Barracuda", "Hammerhead", "Leviathan", "Nommo",
        "Nari", "Thresher", "Kaira", "Opus", "Anzu", "Electra", "Mako", "Seiren", "Headset",
        // CTKD names from the iOS BLEDeviceManifest (e.g. RZR HHV30A6200).
        "RZR", "HHV3", "BCV2P",
    ];

    private static ushort LookupProductId(string name) =>
        RazerHeadsetAudioService.Products
            .Where(pair => RazerApBleHeadsetService.IsSupported(pair.Key) &&
                (string.Equals(pair.Value, name, StringComparison.OrdinalIgnoreCase) ||
                 name.Contains(WithoutVendor(pair.Value), StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(pair => pair.Value.Length)
            .Select(pair => pair.Key)
            .DefaultIfEmpty((ushort)0)
            .First();

    internal static ushort ResolveProductId(string id, string name)
    {
        var productId = RazerAwBleDiscovery.ResolveProductId(id, name);
        return productId != 0 ? productId : LookupProductId(name);
    }

    private static string WithoutVendor(string product) =>
        product.StartsWith("Razer ", StringComparison.OrdinalIgnoreCase) ? product[6..] : product;

    private static async Task<bool> HasKnownLayoutAsync(
        RazerBleDevice device,
        GattDeviceService service,
        CancellationToken cancellationToken)
    {
        var result = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken).ConfigureAwait(false);
        if (result.Status != GattCommunicationStatus.Success)
        {
            return false;
        }

        return AcceptsLayout(device, result.Characteristics.Select(
            characteristic => (characteristic.Uuid, characteristic.CharacteristicProperties)));
    }

    internal static bool AcceptsLayout(
        RazerBleDevice device,
        IEnumerable<(Guid Uuid, GattCharacteristicProperties Properties)> characteristics) =>
        LooksLikeRazerAudio(device.Name) &&
        !WindowsBluetoothDiscovery.IsAwAudioDevice(device) &&
        device.ProductId != RazerLaylaProtocol.ProductId &&
        RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId,
            RazerProductAliases.Canonical(device.ProductId))?.Category != DeviceCategory.Mouse &&
        // A model's default USB/HID channel does not rule out its BLE audio endpoint.
        WindowsRazerApBleTransport.SelectLayout(characteristics) is not null;
}

internal interface IRazerApBleTransport : IDisposable
{
    Task<RazerApBleResponse?> ExchangeAsync(
        ReadOnlyMemory<byte> frame, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>One AP-BLE round trip over a Razer audio GATT service.</summary>
public sealed class WindowsRazerApBleTransport : IRazerApBleTransport
{
    private readonly BluetoothLEDevice _bluetooth;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _write;
    private readonly GattCharacteristic _notify;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly ApBleNotificationInbox _incoming = new();
    private int _disposed;

    private WindowsRazerApBleTransport(
        BluetoothLEDevice bluetooth,
        GattDeviceService service,
        GattCharacteristic write,
        GattCharacteristic notify)
    {
        _bluetooth = bluetooth;
        _service = service;
        _write = write;
        _notify = notify;
        _notify.ValueChanged += OnValueChanged;
    }

    public static async Task<WindowsRazerApBleTransport> ConnectAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        var bluetooth = await BluetoothLEDevice.FromIdAsync(deviceId).AsTask(cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException("The Bluetooth device could not be opened.");

        IReadOnlyList<GattDeviceService> servicesToDispose = [];
        WindowsRazerApBleTransport? transport = null;
        try
        {
            var services = await bluetooth.GetGattServicesAsync(BluetoothCacheMode.Uncached)
                .AsTask(cancellationToken).ConfigureAwait(false);
            servicesToDispose = services.Services;
            if (services.Status != GattCommunicationStatus.Success)
            {
                throw new InvalidOperationException(
                    $"Reading the GATT services failed: {services.Status}.");
            }

            foreach (var service in services.Services)
            {
                var layout = await FindLayoutAsync(service, cancellationToken).ConfigureAwait(false);
                if (layout is not { } found)
                {
                    continue;
                }

                transport = new WindowsRazerApBleTransport(bluetooth, service, found.Write, found.Notify);
                var status = await found.Notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                    NotificationConfiguration(found.Notify.CharacteristicProperties))
                    .AsTask(cancellationToken).ConfigureAwait(false);
                if (status != GattCommunicationStatus.Success)
                {
                    throw new InvalidOperationException(
                        $"Subscribing to the Razer AP-BLE notify characteristic failed: {status}.");
                }

                // External-change characteristics carry a separate stream, not command fragments.
                return transport;
            }

            throw new InvalidOperationException(
                "The device did not expose a known Razer AP-BLE characteristic pair.");
        }
        catch
        {
            if (transport is not null) transport.Dispose();
            else bluetooth.Dispose();
            throw;
        }
        finally
        {
            foreach (var service in servicesToDispose)
            {
                if (!ReferenceEquals(service, transport?._service)) service.Dispose();
            }
        }
    }

    public async Task<RazerApBleResponse?> ExchangeAsync(
        ReadOnlyMemory<byte> frame,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (frame.Length < RazerApBleProtocol.HeaderLength)
            throw new ArgumentException("An AP-BLE request must contain a complete header.", nameof(frame));
        await _exchange.WaitAsync(cancellationToken).ConfigureAwait(false);
        ApBleNotificationInbox.Response? incoming = null;
        try
        {
            incoming = _incoming.Begin();

            var option = _write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.Write)
                ? GattWriteOption.WriteWithResponse
                : GattWriteOption.WriteWithoutResponse;
            var result = await _write.WriteValueWithResultAsync(
                CryptographicBuffer.CreateFromByteArray(frame.ToArray()),
                option).AsTask(cancellationToken).ConfigureAwait(false);
            if (result.Status != GattCommunicationStatus.Success)
            {
                return null;
            }

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            var buffer = new List<byte>(64);
            try
            {
                while (true)
                {
                    var fragment = await incoming.ReadAsync(timeoutSource.Token)
                        .ConfigureAwait(false);
                    buffer.AddRange(fragment);
                    while (RazerApBleProtocol.TryTakeResponse(buffer, out var reply))
                    {
                        if (RazerApBleProtocol.IsReplyForRequest(reply, frame.Span))
                        {
                            _incoming.Complete(incoming);
                            return reply;
                        }
                    }

                    if (buffer.Count > 4096)
                    {
                        return null;
                    }
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return null;
            }
        }
        finally
        {
            if (incoming is not null) _incoming.End(incoming);
            _exchange.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _notify.ValueChanged -= OnValueChanged;
        _incoming.Dispose();
        _service.Dispose();
        _bluetooth.Dispose();
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        _incoming.Receive(() =>
        {
            CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var value);
            return value;
        });
    }

    private static async Task<Layout?> FindLayoutAsync(
        GattDeviceService service,
        CancellationToken cancellationToken)
    {
        var result = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken).ConfigureAwait(false);
        if (result.Status != GattCommunicationStatus.Success)
        {
            return null;
        }

        var byUuid = result.Characteristics
            .GroupBy(characteristic => characteristic.Uuid)
            .ToDictionary(group => group.Key, group => group.First());
        var selected = SelectLayout(result.Characteristics.Select(
            characteristic => (characteristic.Uuid, characteristic.CharacteristicProperties)));
        return selected is { } pair ? new Layout(byUuid[pair.Write], byUuid[pair.Notify]) : null;
    }

    internal static (Guid Write, Guid Notify)? SelectLayout(
        IEnumerable<(Guid Uuid, GattCharacteristicProperties Properties)> characteristics)
    {
        var properties = characteristics.GroupBy(item => item.Uuid)
            .ToDictionary(group => group.Key, group => group.First().Properties);
        foreach (var candidate in RazerApBleProtocol.GattLayouts)
        {
            if (!properties.TryGetValue(candidate.Write, out var write) ||
                (write & (GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse)) == 0 ||
                !properties.TryGetValue(candidate.Notify, out var notify) ||
                NotificationConfiguration(notify) == GattClientCharacteristicConfigurationDescriptorValue.None)
            {
                continue;
            }

            return (candidate.Write, candidate.Notify);
        }

        return null;
    }

    internal static GattClientCharacteristicConfigurationDescriptorValue NotificationConfiguration(
        GattCharacteristicProperties properties) =>
        properties.HasFlag(GattCharacteristicProperties.Notify)
            ? GattClientCharacteristicConfigurationDescriptorValue.Notify
            : properties.HasFlag(GattCharacteristicProperties.Indicate)
                ? GattClientCharacteristicConfigurationDescriptorValue.Indicate
                : GattClientCharacteristicConfigurationDescriptorValue.None;

    private readonly record struct Layout(
        GattCharacteristic Write,
        GattCharacteristic Notify);
}
