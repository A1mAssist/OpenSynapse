using OpenSynapse.Windows.Protocols;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;

namespace OpenSynapse.Windows.Devices;

/// <summary>Finds paired headsets that expose the AudioAWKittyBLE GATT service.</summary>
public static class RazerAwBleDiscovery
{
    // Classic audio endpoint aliases and bundle names. The official middleware
    // maps these names to the BLE product id when Windows omits the PnP PID.
    private static readonly (ushort ProductId, string[] Names)[] ProductAliases =
    [
        (0x0309, ["Kraken BT Sanrio Limited Edition", "Razer|Sanrio 限定款无线耳机"]),
        (0x0530, ["Kraken BT", "Kraken BT Kitty Edition"]),
        (0x0534, ["Kraken BT - Hello Kitty and Friends Edition", "Kraken BT - Hello Kitty and Friends Ed"]),
        (0x0562, ["Kraken Kitty V2 BT", "Kraken Kitty V2 BT Quartz Edition"]),
        (0x057E, ["Kraken V2 BT Hello Kitty and Friends Edition", "Kraken Kitty V2 BT Hello Kitty"]),
        (0x057F, ["Razer | Sanrio Characters Limited Edition Wireless Headset", "Sanrio 限定款无线耳机 V2"]),
    ];

    public static async Task<IReadOnlyList<RazerBleDevice>> FindAsync(
        CancellationToken cancellationToken = default)
    {
        var devices = new List<RazerBleDevice>();
        var unresolved = new HashSet<ulong>();
        var classic = await FindClassicAwAudioAsync(cancellationToken).ConfigureAwait(false);
        var paired = await FindPairedBleSafeAsync(cancellationToken).ConfigureAwait(false);
        var found = await FindGattServicesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var item in paired)
        {
            var address = item.Address;
            ClassicAwAudio? classicDevice = null;
            if (address is { } pairedAddress)
            {
                classic.TryGetValue(pairedAddress, out var matched);
                classicDevice = matched;
            }

            var name = RazerBluetoothDiscovery.PreferName(item.Name, classicDevice?.Name ?? string.Empty);
            var productId = item.ProductId != 0
                ? item.ProductId
                : classicDevice?.ProductId ?? ResolveProductId(string.Empty, name);
            if (productId == 0)
            {
                productId = ResolveProductId(string.Empty, name);
            }

            if (productId != 0 && !RazerAwBleHeadsetService.IsSupported(productId))
            {
                continue;
            }

            var identified = productId != 0 || IsKnownProductName(name) ||
                classicDevice is { ProductId: > 0 } classicKnown &&
                RazerAwBleHeadsetService.IsSupported(classicKnown.ProductId);
            if (!identified)
            {
                if (address is { } pending)
                {
                    unresolved.Add(pending);
                }
                continue;
            }

            AddOrMerge(devices, new RazerBleDevice(item.Id, ResolveDisplayName(productId, name), productId)
            {
                BluetoothAddress = address,
                ContainerId = item.ContainerId ?? classicDevice?.ContainerId,
                IsAudioWiseBle = true,
            });
        }

        foreach (var (address, classicDevice) in classic)
        {
            if (classicDevice.ProductId == 0)
            {
                unresolved.Add(address);
                continue;
            }

            if (!RazerAwBleHeadsetService.IsSupported(classicDevice.ProductId))
            {
                continue;
            }

            var known = new RazerBleDevice(
                classicDevice.Id,
                ResolveDisplayName(classicDevice.ProductId, classicDevice.Name),
                classicDevice.ProductId)
            {
                BluetoothAddress = address,
                ContainerId = classicDevice.ContainerId,
                IsAudioWiseBle = true,
            };
            if (RazerBluetoothDiscovery.FindDeviceIndex(devices, known) >= 0)
            {
                AddOrMerge(devices, known);
                continue;
            }

            if (await OpenByAddressAsync(address, known, cancellationToken).ConfigureAwait(false) is { } opened)
            {
                AddOrMerge(devices, opened);
            }
            else
            {
                unresolved.Add(address);
            }
        }

        foreach (var item in found)
        {
            var rawName = item.Name ?? string.Empty;
            var explicitId = RazerBluetoothDiscovery.ParseProductId(item.Id);
            if (explicitId != 0 && !RazerAwBleHeadsetService.IsSupported(explicitId))
            {
                continue;
            }

            var name = rawName;
            var id = item.Id;
            var address = RazerBluetoothDiscovery.ParseAddress(
                item.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var raw) ? raw : null)
                ?? RazerBluetoothDiscovery.ParseAddress(item.Id);
            var containerId = item.Properties.TryGetValue("System.Devices.ContainerId", out var rawContainer)
                ? rawContainer?.ToString()
                : null;
            if (await TryCanonicalizeAsync(id, name, address, cancellationToken).ConfigureAwait(false) is { } canonical)
            {
                (id, name, address) = canonical;
            }

            var productId = explicitId != 0 ? explicitId : ResolveProductId(string.Empty, name);
            if (productId == 0)
            {
                productId = ResolveProductId(id, name);
            }
            if (productId != 0 && !RazerAwBleHeadsetService.IsSupported(productId))
            {
                continue;
            }

            if (productId != 0 || IsKnownProductName(name))
            {
                AddOrMerge(devices, new RazerBleDevice(id, ResolveDisplayName(productId, name), productId)
                {
                    BluetoothAddress = address,
                    ContainerId = containerId,
                    IsAudioWiseBle = true,
                });
            }
            else if (address is { } pending)
            {
                unresolved.Add(pending);
            }
        }

        if (unresolved.Count > 0)
        {
            foreach (var existing in devices)
            {
                if (existing.BluetoothAddress is { } existingAddress)
                {
                    unresolved.Remove(existingAddress);
                }
            }
            await AddAdvertisedAsync(devices, unresolved, classic, cancellationToken).ConfigureAwait(false);
        }

        return devices;
    }

    private static async Task<IReadOnlyList<RazerPairedBluetoothDevice>> FindPairedBleSafeAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return await RazerBluetoothDiscovery.FindPairedBleAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    private static async Task<DeviceInformationCollection> FindGattServicesAsync(
        CancellationToken cancellationToken)
    {
        var selector = GattDeviceService.GetDeviceSelectorFromUuid(RazerAwBleProtocol.ServiceUuid);
        try
        {
            return await DeviceInformation.FindAllAsync(
                    selector,
                    ["System.Devices.Aep.DeviceAddress", "System.Devices.ContainerId"])
                .AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return await DeviceInformation.FindAllAsync(selector)
                .AsTask(cancellationToken).ConfigureAwait(false);
        }
    }

    internal static ushort ResolveProductId(string id, string name)
    {
        var productId = RazerBleDevice.ParseProductId(id);
        if (productId != 0) return productId;
        if (string.IsNullOrWhiteSpace(name)) return 0;

        foreach (var (candidateId, names) in ProductAliases)
            if (names.Any(alias => MatchesProductName(name, alias))) return candidateId;

        var matches = RazerHeadsetAudioService.Products
            .Where(pair => RazerAwBleHeadsetService.IsSupported(pair.Key) &&
                MatchesProductName(name, pair.Value))
            .Select(pair => pair.Key).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : (ushort)0;
    }

    internal static bool IsKnownProductName(string name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (ProductAliases.Any(candidate => candidate.Names.Any(alias => MatchesProductName(name, alias))) ||
        RazerHeadsetAudioService.Products.Any(pair =>
            RazerAwBleHeadsetService.IsSupported(pair.Key) && MatchesProductName(name, pair.Value)));

    internal static string NormalizeAudioName(string value)
    {
        var text = value.Trim();
        var open = text.LastIndexOf('(');
        var close = text.LastIndexOf(')');
        if (open >= 0 && close > open)
            text = text[(open + 1)..close].Trim();
        if (text.StartsWith("Razer", StringComparison.OrdinalIgnoreCase))
            text = text[5..].TrimStart(' ', '|', '-');
        if (text.EndsWith(" Stereo", StringComparison.OrdinalIgnoreCase))
            text = text[..^7];
        return string.Join(' ', text.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Razer audio endpoints use the classic Bluetooth address with the fourth
    /// octet incremented by one for their BLE identity.
    /// </summary>
    internal static ulong ToBleAddressFromClassic(ulong classicAddress)
    {
        var fourth = (byte)((classicAddress >> 16) & 0xFF);
        fourth = fourth == 0xFF ? (byte)0 : (byte)(fourth + 1);
        return (classicAddress & ~(0xFFUL << 16)) | ((ulong)fourth << 16);
    }

    internal static ulong? ParseBluetoothAddress(object? raw) =>
        RazerBluetoothDiscovery.ParseAddress(raw);

    private static void AddOrMerge(List<RazerBleDevice> devices, RazerBleDevice candidate)
    {
        var index = RazerBluetoothDiscovery.FindDeviceIndex(devices, candidate);
        if (index >= 0)
        {
            devices[index] = RazerBluetoothDiscovery.MergeDevice(devices[index], candidate);
        }
        else
        {
            devices.Add(candidate);
        }
    }

    private static string ResolveDisplayName(ushort productId, string? name)
    {
        if (!RazerBluetoothDiscovery.IsGenericName(name))
        {
            return name!;
        }

        if (productId != 0 &&
            RazerHeadsetAudioService.Products.TryGetValue(productId, out var known))
        {
            return known;
        }

        if (productId != 0)
        {
            foreach (var (candidateId, names) in ProductAliases)
            {
                if (candidateId == productId && names.Length > 0)
                {
                    return "Razer " + names[0];
                }
            }
        }

        return string.IsNullOrWhiteSpace(name) ? "Razer Audio BLE" : name;
    }

    private static async Task<(string Id, string Name, ulong? Address)?> TryCanonicalizeAsync(
        string id,
        string name,
        ulong? address,
        CancellationToken cancellationToken)
    {
        BluetoothLEDevice? bluetooth = null;
        try
        {
            bluetooth = await BluetoothLEDevice.FromIdAsync(id)
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (bluetooth is null)
            {
                return null;
            }

            return (
                string.IsNullOrWhiteSpace(bluetooth.DeviceId) ? id : bluetooth.DeviceId,
                RazerBluetoothDiscovery.PreferName(name, bluetooth.Name ?? string.Empty),
                bluetooth.BluetoothAddress != 0
                    ? bluetooth.BluetoothAddress
                    : address);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            bluetooth?.Dispose();
        }
    }

    private static async Task<RazerBleDevice?> OpenByAddressAsync(
        ulong address,
        RazerBleDevice known,
        CancellationToken cancellationToken)
    {
        BluetoothLEDevice? bluetooth = null;
        try
        {
            bluetooth = await BluetoothLEDevice.FromBluetoothAddressAsync(address)
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (bluetooth is null || string.IsNullOrWhiteSpace(bluetooth.DeviceId))
            {
                return null;
            }

            return known with
            {
                Id = bluetooth.DeviceId,
                Name = ResolveDisplayName(known.ProductId,
                    RazerBluetoothDiscovery.PreferName(known.Name, bluetooth.Name ?? string.Empty)),
                BluetoothAddress = address,
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return null;
        }
        finally
        {
            bluetooth?.Dispose();
        }
    }

    private static async Task AddAdvertisedAsync(
        List<RazerBleDevice> devices,
        HashSet<ulong> unresolved,
        IReadOnlyDictionary<ulong, ClassicAwAudio> classic,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<ulong, RazerBleAdvertisement> advertisements;
        try
        {
            advertisements = await RazerBluetoothDiscovery.ScanAdvertisementsAsync(
                advertisement =>
                    advertisement.ProductId != 0 ||
                    IsKnownProductName(advertisement.Name) ||
                    RazerBluetoothDiscovery.IsRazerStereoName(advertisement.Name) ||
                    advertisement.ServiceUuids.Contains(RazerBluetoothDiscovery.AwServiceUuid) ||
                    advertisement.ServiceUuids.Contains(RazerBluetoothDiscovery.Fe2cServiceUuid) ||
                    advertisement.ServiceUuids.Contains(RazerLaylaProtocol.ServiceUuid),
                TimeSpan.FromMilliseconds(1600),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return;
        }
        if (advertisements.Count == 0) return;

        foreach (var (address, advertisement) in advertisements)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!unresolved.Contains(address)) continue;
            ClassicAwAudio? classicDevice =
                classic.TryGetValue(address, out var matchedClassic) ? matchedClassic : null;

            var name = RazerBluetoothDiscovery.PreferName(
                classicDevice?.Name ?? string.Empty, advertisement.Name);
            var productId = advertisement.ProductId != 0
                ? advertisement.ProductId
                : classicDevice?.ProductId ?? 0;
            if (productId == 0)
            {
                productId = ResolveProductId(string.Empty, name);
            }
            if (productId != 0 && !RazerAwBleHeadsetService.IsSupported(productId))
            {
                continue;
            }

            if (productId == 0 && !IsKnownProductName(name))
            {
                continue;
            }

            var known = new RazerBleDevice(string.Empty, ResolveDisplayName(productId, name), productId)
            {
                BluetoothAddress = address,
                ContainerId = classicDevice?.ContainerId,
                IsAudioWiseBle = true,
            };
            if (RazerBluetoothDiscovery.FindDeviceIndex(devices, known) >= 0)
            {
                AddOrMerge(devices, known);
                continue;
            }

            if (await OpenByAddressAsync(address, known, cancellationToken).ConfigureAwait(false) is { } opened)
            {
                AddOrMerge(devices, opened);
            }
        }
    }

    private static async Task<Dictionary<ulong, ClassicAwAudio>> FindClassicAwAudioAsync(
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<ulong, ClassicAwAudio>();
        try
        {
            var paired = await RazerBluetoothDiscovery.FindPairedClassicAsync(
                (id, name, productId) =>
                    productId != 0
                        ? RazerAwBleHeadsetService.IsSupported(productId)
                        : IsKnownProductName(name) || RazerBluetoothDiscovery.IsRazerStereoName(name) ||
                          string.IsNullOrWhiteSpace(name),
                cancellationToken).ConfigureAwait(false);
            foreach (var item in paired)
            {
                var productId = item.ProductId != 0
                    ? item.ProductId
                    : ResolveProductId(string.Empty, item.Name);
                if (productId != 0 && !RazerAwBleHeadsetService.IsSupported(productId))
                {
                    continue;
                }

                if (productId == 0 &&
                    !string.IsNullOrWhiteSpace(item.Name) &&
                    !IsKnownProductName(item.Name) &&
                    !RazerBluetoothDiscovery.IsRazerStereoName(item.Name))
                {
                    continue;
                }

                if (found.TryGetValue(item.BleAddress, out var existing))
                {
                    found[item.BleAddress] = new ClassicAwAudio(
                        existing.ProductId != 0 ? existing.ProductId : productId,
                        RazerBluetoothDiscovery.PreferName(existing.Name, item.Name),
                        existing.ContainerId ?? item.ContainerId,
                        existing.Id);
                }
                else
                {
                    found[item.BleAddress] = new ClassicAwAudio(
                        productId, item.Name, item.ContainerId, item.Id);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
        return found;
    }

    private static bool MatchesProductName(string name, string product) =>
        string.Equals(NormalizeAudioName(name), NormalizeAudioName(product), StringComparison.OrdinalIgnoreCase);

    private readonly record struct ClassicAwAudio(
        ushort ProductId,
        string Name,
        string? ContainerId,
        string Id);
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
    private readonly BluetoothLEDevice? _bluetooth;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly ApBleNotificationInbox _incoming = new();
    private int _disposed;

    private WindowsRazerAwBleTransport(
        GattDeviceService service,
        GattCharacteristic write,
        GattCharacteristic notify,
        BluetoothLEDevice? bluetooth = null)
    {
        _service = service;
        _write = write;
        _notify = notify;
        _bluetooth = bluetooth;
        _notify.ValueChanged += OnValueChanged;
    }

    public static async Task<WindowsRazerAwBleTransport> ConnectAsync(
        string deviceId,
        CancellationToken cancellationToken = default)
    {
        GattDeviceService? service = null;
        BluetoothLEDevice? bluetooth = null;

        try
        {
            if (!deviceId.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    service = await GattDeviceService.FromIdAsync(deviceId)
                        .AsTask(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
                {
                    service = null;
                }
            }

            if (service is null)
            {
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    try
                    {
                        bluetooth = await BluetoothLEDevice.FromIdAsync(deviceId)
                            .AsTask(cancellationToken).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (
                        exception is ArgumentException or InvalidOperationException or
                            System.Runtime.InteropServices.COMException)
                    {
                        bluetooth = null;
                    }
                }
                if (bluetooth is null &&
                    RazerBluetoothDiscovery.ParseAddress(deviceId) is { } address && address != 0)
                {
                    bluetooth = await BluetoothLEDevice.FromBluetoothAddressAsync(address)
                        .AsTask(cancellationToken).ConfigureAwait(false);
                }
                if (bluetooth is null)
                    throw new InvalidOperationException("The Razer audio BLE device could not be opened.");
                var services = await RazerBluetoothDiscovery.GetGattServicesAsync(
                    bluetooth, cancellationToken).ConfigureAwait(false);
                if (services.Status != GattCommunicationStatus.Success)
                {
                    throw new InvalidOperationException(
                        $"Reading the Razer audio BLE GATT services failed: {services.Status}.");
                }
                foreach (var candidate in services.Services)
                {
                    if (service is null && candidate.Uuid == RazerAwBleProtocol.ServiceUuid)
                        service = candidate;
                    else
                        candidate.Dispose();
                }
                if (service is null)
                {
                    throw new InvalidOperationException(
                        "The AudioAWKittyBLE GATT service was not found on the Bluetooth device.");
                }
            }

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

            return new WindowsRazerAwBleTransport(service, write, notify, bluetooth);
        }
        catch
        {
            service?.Dispose();
            bluetooth?.Dispose();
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

            var expectedCommand = frame.Span[RazerAwBleProtocol.CommandOffset];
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
                        if (reply.Length > 0 && reply[RazerAwBleProtocol.CommandOffset] == expectedCommand)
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
        _bluetooth?.Dispose();
    }

    internal static bool TryTakeFrame(List<byte> buffer, out byte[] reply)
    {
        reply = [];
        if (buffer.Count < RazerAwBleProtocol.ResponseHeaderLength)
        {
            return false;
        }

        // A garbage byte before a valid header would stall the loop; drop it.
        if (buffer[RazerAwBleProtocol.TransferOffset] != RazerAwBleProtocol.RequestType && !RazerAwBleProtocol.IsResponseTransferType(buffer[RazerAwBleProtocol.TransferOffset]))
        {
            buffer.RemoveAt(0);
            return true;
        }

        var length = RazerAwBleProtocol.ResponseHeaderLength + buffer[RazerAwBleProtocol.LengthOffset];
        if (buffer.Count < length)
        {
            return false;
        }

        // Skip a whole request echo; its payload length can look like a response type.
        if (RazerAwBleProtocol.IsResponseTransferType(buffer[RazerAwBleProtocol.TransferOffset]))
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
            result = await service.GetCharacteristicsForUuidAsync(uuid, BluetoothCacheMode.Cached)
                .AsTask(cancellationToken).ConfigureAwait(false);
        }
        if (result.Status != GattCommunicationStatus.Success || result.Characteristics.Count == 0)
        {
            throw new InvalidOperationException(
                $"The Razer audio BLE characteristic {uuid} is missing: {result.Status}.");
        }

        return result.Characteristics[0];
    }
}
