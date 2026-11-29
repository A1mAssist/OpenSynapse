using OpenSynapse.Windows.Protocols;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;

namespace OpenSynapse.Windows.Devices;

/// <summary>Finds paired headsets that expose the AudioAWKittyBLE GATT service.</summary>
public static class RazerAwBleDiscovery
{
    // Exact bundle names also cover editions missing from the USB product dictionary.
    private static readonly (ushort ProductId, string Name)[] KittyNames =
    [
        (0x0309, "Kraken BT Sanrio Limited Edition"),
        (0x0530, "Kraken BT"),
        (0x0534, "Kraken BT - Hello Kitty and Friends Edition"),
        (0x0562, "Kraken Kitty V2 BT"),
        (0x057E, "Kraken V2 BT Hello Kitty and Friends Edition"),
        (0x057F, "Razer | Sanrio Characters Limited Edition Wireless Headset"),
    ];

    public static async Task<IReadOnlyList<RazerBleDevice>> FindAsync(
        CancellationToken cancellationToken = default)
    {
        var selector = GattDeviceService.GetDeviceSelectorFromUuid(RazerAwBleProtocol.ServiceUuid);
        var found = await DeviceInformation.FindAllAsync(selector).AsTask(cancellationToken).ConfigureAwait(false);
        return found
            .Select(item => new RazerBleDevice(item.Id, item.Name, ResolveProductId(item.Id, item.Name)))
            .ToArray();
    }

    internal static ushort ResolveProductId(string id, string name)
    {
        var productId = RazerBleDevice.ParseProductId(id);
        if (productId != 0) return productId;

        foreach (var candidate in KittyNames)
            if (MatchesProductName(name, candidate.Name)) return candidate.ProductId;

        var matches = RazerHeadsetAudioService.Products
            .Where(pair => RazerAwBleHeadsetService.IsSupported(pair.Key) &&
                MatchesProductName(name, pair.Value))
            .Select(pair => pair.Key).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : (ushort)0;
    }

    internal static bool IsKnownProductName(string name) =>
        KittyNames.Any(candidate => MatchesProductName(name, candidate.Name)) ||
        RazerHeadsetAudioService.Products.Any(pair =>
            RazerAwBleHeadsetService.IsSupported(pair.Key) && MatchesProductName(name, pair.Value));

    private static bool MatchesProductName(string name, string product) =>
        string.Equals(RemoveBrand(name), RemoveBrand(product), StringComparison.OrdinalIgnoreCase);

    private static string RemoveBrand(string value) => value.StartsWith("Razer ", StringComparison.OrdinalIgnoreCase)
        ? value[6..] : value;
}

/// <summary>
/// GATT client for the AudioAWKittyBLE service. The middleware writes without a
/// response and reads only from the notify characteristic; every battery reply is
/// one small frame, so no protocol-30 header or CRC is involved.
/// </summary>
public sealed class WindowsRazerAwBleTransport : IRazerBleTransport
{
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _write;
    private readonly GattCharacteristic _notify;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly ApBleNotificationInbox _incoming = new();
    private int _disposed;

    private WindowsRazerAwBleTransport(
        GattDeviceService service,
        GattCharacteristic write,
        GattCharacteristic notify)
    {
        _service = service;
        _write = write;
        _notify = notify;
        _notify.ValueChanged += OnValueChanged;
    }

    public static async Task<WindowsRazerAwBleTransport> ConnectAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        var service = await GattDeviceService.FromIdAsync(deviceId).AsTask(cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The Razer audio BLE service could not be opened.");

        try
        {
            var write = await FindCharacteristicAsync(
                service, RazerAwBleProtocol.WriteCharacteristicUuid, cancellationToken).ConfigureAwait(false);
            var notify = await FindCharacteristicAsync(
                service, RazerAwBleProtocol.NotifyCharacteristicUuid, cancellationToken).ConfigureAwait(false);
            if (!write.CharacteristicProperties.HasFlag(GattCharacteristicProperties.WriteWithoutResponse))
                throw new InvalidOperationException("The Razer audio BLE command characteristic does not support writes without response.");
            var notification = WindowsRazerApBleTransport.NotificationConfiguration(notify.CharacteristicProperties);
            if (notification == GattClientCharacteristicConfigurationDescriptorValue.None)
                throw new InvalidOperationException("The Razer audio BLE reply characteristic cannot notify or indicate.");

            var status = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                notification).AsTask(cancellationToken).ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
            {
                throw new InvalidOperationException(
                    $"Subscribing to the Razer audio BLE notify characteristic failed: {status}.");
            }

            return new WindowsRazerAwBleTransport(service, write, notify);
        }
        catch
        {
            service.Dispose();
            throw;
        }
    }

    public async Task<byte[]?> ExchangeAsync(
        ReadOnlyMemory<byte> frame,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        if (frame.Length < RazerAwBleProtocol.ResponseHeaderLength)
            throw new ArgumentException("An AW-BLE request must contain a complete header.", nameof(frame));
        await _exchange.WaitAsync(cancellationToken).ConfigureAwait(false);
        ApBleNotificationInbox.Response? incoming = null;
        try
        {
            incoming = _incoming.Begin();

            var result = await _write.WriteValueWithResultAsync(
                CryptographicBuffer.CreateFromByteArray(frame.ToArray()),
                GattWriteOption.WriteWithoutResponse).AsTask(cancellationToken).ConfigureAwait(false);
            if (result.Status != GattCommunicationStatus.Success)
            {
                return null;
            }

            var expectedCommand = frame.Span[0];
            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            var buffer = new List<byte>(16);
            try
            {
                while (true)
                {
                    var fragment = await incoming.ReadAsync(timeoutSource.Token).ConfigureAwait(false);
                    buffer.AddRange(fragment);
                    while (TryTakeFrame(buffer, out var reply))
                    {
                        if (reply.Length > 0 && reply[0] == expectedCommand)
                        {
                            _incoming.Complete(incoming);
                            return reply;
                        }
                    }

                    if (buffer.Count > 64)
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
    }

    internal static bool TryTakeFrame(List<byte> buffer, out byte[] reply)
    {
        reply = [];
        if (buffer.Count < RazerAwBleProtocol.ResponseHeaderLength)
        {
            return false;
        }

        // A garbage byte before a valid header would stall the loop; drop it.
        if (buffer[1] != 0 && !RazerAwBleProtocol.IsResponseTransferType(buffer[1]))
        {
            buffer.RemoveAt(0);
            return true;
        }

        var length = RazerAwBleProtocol.ResponseHeaderLength + buffer[2];
        if (buffer.Count < length)
        {
            return false;
        }

        // Skip a whole request echo; its payload length can look like a response type.
        if (RazerAwBleProtocol.IsResponseTransferType(buffer[1]))
        {
            reply = buffer.Take(length).ToArray();
        }
        buffer.RemoveRange(0, length);
        return true;
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        _incoming.Receive(() =>
        {
            CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var value);
            return value;
        });
    }

    private static async Task<GattCharacteristic> FindCharacteristicAsync(
        GattDeviceService service,
        Guid uuid,
        CancellationToken cancellationToken)
    {
        var result = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Uncached)
            .AsTask(cancellationToken).ConfigureAwait(false);
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
        {
            throw new InvalidOperationException(
                $"The Razer audio BLE characteristic {uuid} is missing: {result.Status}.");
        }

        return result.Characteristics[0];
    }
}
