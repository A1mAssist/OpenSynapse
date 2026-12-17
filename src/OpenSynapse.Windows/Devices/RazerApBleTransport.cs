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
        var devices = new List<RazerBleDevice>();
        var unresolved = new HashSet<ulong>();
        var classic = await FindClassicApAudioAsync(cancellationToken).ConfigureAwait(false);
        var paired = await FindPairedBleSafeAsync(cancellationToken).ConfigureAwait(false);
        var found = await FindGattServicesAsync(cancellationToken).ConfigureAwait(false);

        foreach (var item in paired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var address = item.Address;
            ClassicApAudio? classicDevice = null;
            if (address is { } pairedAddress)
                classicDevice = classic.TryGetValue(pairedAddress, out var matched) ? matched : null;

            var name = RazerBluetoothDiscovery.PreferName(item.Name, classicDevice?.Name ?? string.Empty);
            var productId = item.ProductId != 0
                ? item.ProductId
                : classicDevice?.ProductId ?? ResolveProductId(string.Empty, name);
            if (productId == 0)
                productId = ResolveProductId(string.Empty, name);
            if (productId != 0 && !IsPotentialAp(productId, name))
                continue;

            var identified = productId != 0 || CouldBeApByName(name) ||
                (classicDevice is { ProductId: > 0 } classicKnown && IsApIdentity(classicKnown.ProductId));
            if (!identified)
            {
                if (address is { } pending) unresolved.Add(pending);
                continue;
            }

            var known = new RazerBleDevice(item.Id, ResolveDisplayName(productId, name), productId)
            {
                BluetoothAddress = address,
                ContainerId = item.ContainerId ?? classicDevice?.ContainerId,
            };
            if (await TryVerifyCandidateAsync(item.Id, address, known, cancellationToken).ConfigureAwait(false)
                is { } verified)
                AddOrMerge(devices, verified);
            else if (address is { } pending)
                unresolved.Add(pending);
        }

        foreach (var (address, classicDevice) in classic)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var productId = classicDevice.ProductId != 0
                ? classicDevice.ProductId
                : ResolveProductId(string.Empty, classicDevice.Name);
            if (productId != 0 && !IsPotentialAp(productId, classicDevice.Name))
                continue;
            if (productId == 0 && !CouldBeApByName(classicDevice.Name))
            {
                unresolved.Add(address);
                continue;
            }

            var known = new RazerBleDevice(
                classicDevice.Id,
                ResolveDisplayName(productId, classicDevice.Name),
                productId)
            {
                BluetoothAddress = address,
                ContainerId = classicDevice.ContainerId,
            };
            if (RazerBluetoothDiscovery.FindDeviceIndex(devices, known) >= 0)
            {
                AddOrMerge(devices, known);
                continue;
            }

            if (await TryVerifyCandidateAsync(string.Empty, address, known, cancellationToken).ConfigureAwait(false)
                is { } opened)
                AddOrMerge(devices, opened);
            else
                unresolved.Add(address);
        }

        foreach (var item in found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var rawName = item.Name ?? string.Empty;
            var explicitId = RazerBluetoothDiscovery.ParseProductId(item.Id);
            var address = PropertyAddress(item) ?? RazerBluetoothDiscovery.ParseAddress(item.Id);
            var containerId = PropertyContainer(item);
            if (explicitId != 0 && !IsPotentialAp(explicitId, rawName))
                continue;

            var productId = explicitId != 0 ? explicitId : ResolveProductId(item.Id, rawName);
            if (productId == 0 && !CouldBeApByName(rawName))
                continue;

            var known = new RazerBleDevice(item.Id, ResolveDisplayName(productId, rawName), productId)
            {
                BluetoothAddress = address,
                ContainerId = containerId,
            };
            if (await TryVerifyCandidateAsync(item.Id, address, known, cancellationToken).ConfigureAwait(false)
                is { } verified)
                AddOrMerge(devices, verified);
            else if (address is { } pending)
                unresolved.Add(pending);
        }

        if (unresolved.Count > 0)
        {
            foreach (var existing in devices)
                if (existing.BluetoothAddress is { } existingAddress)
                    unresolved.Remove(existingAddress);
            await AddAdvertisedAsync(devices, unresolved, classic, cancellationToken).ConfigureAwait(false);
        }

        return devices;
    }

    private static bool IsApIdentity(ushort productId) =>
        productId != RazerLaylaProtocol.ProductId &&
        RazerApBleHeadsetService.IsSupported(productId);

    private static bool IsPotentialAp(ushort productId, string? name) =>
        productId != RazerLaylaProtocol.ProductId &&
        (IsApIdentity(productId) || (productId != 0 && CouldBeApByName(name)));

    private static bool CouldBeApByName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !RazerBluetoothDiscovery.IsGenericName(name) &&
        !RazerBluetoothDiscovery.IsLaylaName(name) &&
        LooksLikeRazerAudio(name) &&
        !RazerAwBleDiscovery.IsKnownProductName(name);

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

    private static async Task<Dictionary<ulong, ClassicApAudio>> FindClassicApAudioAsync(
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<ulong, ClassicApAudio>();
        try
        {
            var paired = await RazerBluetoothDiscovery.FindPairedClassicAsync(
                (id, name, productId) =>
                {
                    if (productId != 0)
                        return IsPotentialAp(productId, name);
                    return CouldBeApByName(name) || RazerBluetoothDiscovery.IsRazerStereoName(name);
                },
                cancellationToken).ConfigureAwait(false);
            foreach (var item in paired)
            {
                var productId = item.ProductId != 0
                    ? item.ProductId
                    : ResolveProductId(string.Empty, item.Name);
                if (productId != 0 && !IsPotentialAp(productId, item.Name))
                    continue;
                if (productId == 0 &&
                    !CouldBeApByName(item.Name) &&
                    !RazerBluetoothDiscovery.IsRazerStereoName(item.Name))
                    continue;

                if (found.TryGetValue(item.BleAddress, out var existing))
                {
                    found[item.BleAddress] = new ClassicApAudio(
                        existing.ProductId != 0 ? existing.ProductId : productId,
                        RazerBluetoothDiscovery.PreferName(existing.Name, item.Name),
                        existing.ContainerId ?? item.ContainerId,
                        existing.Id);
                }
                else
                {
                    found[item.BleAddress] = new ClassicApAudio(
                        productId, item.Name, item.ContainerId, item.Id);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
        return found;
    }

    private static async Task<IReadOnlyList<DeviceInformation>> FindGattServicesAsync(
        CancellationToken cancellationToken)
    {
        var selectors = new[]
        {
            RazerAwBleProtocol.ServiceUuid,
            RazerApBleProtocol.AirohaServiceUuid,
            RazerBleProtocol30.ServiceUuid,
        };
        var results = new List<DeviceInformation>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var uuid in selectors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var selector = GattDeviceService.GetDeviceSelectorFromUuid(uuid);
            DeviceInformationCollection? items = null;
            try
            {
                items = await DeviceInformation.FindAllAsync(
                        selector,
                        ["System.Devices.Aep.DeviceAddress", "System.Devices.ContainerId"])
                    .AsTask(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsOptionalPropertyFailure(exception))
            {
                try
                {
                    items = await DeviceInformation.FindAllAsync(selector)
                        .AsTask(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception fallback) when (fallback is not OperationCanceledException)
                {
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
            }
            if (items is null) continue;
            foreach (var item in items)
                if (seen.Add(item.Id)) results.Add(item);
        }
        return results;
    }

    private static async Task AddAdvertisedAsync(
        List<RazerBleDevice> devices,
        HashSet<ulong> unresolved,
        IReadOnlyDictionary<ulong, ClassicApAudio> classic,
        CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<ulong, RazerBleAdvertisement> advertisements;
        try
        {
            advertisements = await RazerBluetoothDiscovery.ScanAdvertisementsAsync(
                advertisement =>
                    advertisement.ProductId != 0 ||
                    CouldBeApByName(advertisement.Name) ||
                    advertisement.ServiceUuids.Contains(RazerAwBleProtocol.ServiceUuid) ||
                    advertisement.ServiceUuids.Contains(RazerApBleProtocol.AirohaServiceUuid) ||
                    advertisement.ServiceUuids.Contains(RazerBleProtocol30.ServiceUuid),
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
            ClassicApAudio? classicDevice =
                classic.TryGetValue(address, out var matchedClassic) ? matchedClassic : null;
            var name = RazerBluetoothDiscovery.PreferName(
                classicDevice?.Name ?? string.Empty, advertisement.Name);
            var productId = advertisement.ProductId != 0
                ? advertisement.ProductId
                : classicDevice?.ProductId ?? 0;
            if (productId == 0)
                productId = ResolveProductId(string.Empty, name);
            if (productId != 0 && !IsPotentialAp(productId, name))
                continue;
            if (productId == 0 && !CouldBeApByName(name))
                continue;

            var known = new RazerBleDevice(string.Empty, ResolveDisplayName(productId, name), productId)
            {
                BluetoothAddress = address,
                ContainerId = classicDevice?.ContainerId,
            };
            if (RazerBluetoothDiscovery.FindDeviceIndex(devices, known) >= 0)
            {
                AddOrMerge(devices, known);
                continue;
            }

            if (await TryVerifyCandidateAsync(string.Empty, address, known, cancellationToken).ConfigureAwait(false)
                is { } opened)
                AddOrMerge(devices, opened);
        }
    }

    private static async Task<RazerBleDevice?> TryVerifyCandidateAsync(
        string id,
        ulong? address,
        RazerBleDevice known,
        CancellationToken cancellationToken)
    {
        BluetoothLEDevice? bluetooth = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(id))
            {
                try
                {
                    bluetooth = await BluetoothLEDevice.FromIdAsync(id)
                        .AsTask(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or InvalidOperationException or
                        System.Runtime.InteropServices.COMException)
                {
                    bluetooth = null;
                }
            }

            if (bluetooth is null && address is { } addressValue && addressValue != 0)
            {
                bluetooth = await BluetoothLEDevice.FromBluetoothAddressAsync(addressValue)
                    .AsTask(cancellationToken).ConfigureAwait(false);
            }

            if (bluetooth is not null)
            {
                var services = await RazerBluetoothDiscovery.GetGattServicesAsync(bluetooth, cancellationToken)
                    .ConfigureAwait(false);
                try
                {
                    if (services.Status == GattCommunicationStatus.Success)
                    {
                        foreach (var service in services.Services)
                        {
                            if (!await HasKnownLayoutAsync(known, service, cancellationToken).ConfigureAwait(false))
                                continue;
                            var openedId = string.IsNullOrWhiteSpace(bluetooth.DeviceId) ? known.Id : bluetooth.DeviceId;
                            return known with
                            {
                                Id = openedId,
                                Name = ResolveDisplayName(known.ProductId,
                                    RazerBluetoothDiscovery.PreferName(known.Name, bluetooth.Name ?? string.Empty)),
                                BluetoothAddress = bluetooth.BluetoothAddress != 0
                                    ? bluetooth.BluetoothAddress
                                    : known.BluetoothAddress,
                            };
                        }
                    }
                }
                finally
                {
                    foreach (var service in services.Services)
                        service.Dispose();
                }
            }

            if (!string.IsNullOrWhiteSpace(id))
            {
                GattDeviceService? service = null;
                try
                {
                    service = await GattDeviceService.FromIdAsync(id)
                        .AsTask(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or InvalidOperationException or
                        System.Runtime.InteropServices.COMException)
                {
                    service = null;
                }
                if (service is not null)
                {
                    try
                    {
                        if (await HasKnownLayoutAsync(known, service, cancellationToken).ConfigureAwait(false))
                            return known with { BluetoothAddress = address ?? known.BluetoothAddress };
                    }
                    finally
                    {
                        service.Dispose();
                    }
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
        finally
        {
            bluetooth?.Dispose();
        }

        return null;
    }

    private static string ResolveDisplayName(ushort productId, string? name)
    {
        if (!RazerBluetoothDiscovery.IsGenericName(name))
            return name!;
        if (productId != 0 && RazerHeadsetAudioService.Products.TryGetValue(productId, out var known))
            return known;
        return string.IsNullOrWhiteSpace(name) ? "Razer Audio BLE" : name;
    }

    private static void AddOrMerge(List<RazerBleDevice> devices, RazerBleDevice candidate)
    {
        var index = RazerBluetoothDiscovery.FindDeviceIndex(devices, candidate);
        if (index >= 0)
            devices[index] = RazerBluetoothDiscovery.MergeDevice(devices[index], candidate);
        else
            devices.Add(candidate);
    }

    private static ulong? PropertyAddress(DeviceInformation item) =>
        RazerBluetoothDiscovery.ParseAddress(
            item.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var value) ? value : null);

    private static string? PropertyContainer(DeviceInformation item) =>
        item.Properties.TryGetValue("System.Devices.ContainerId", out var value) ? value?.ToString() : null;

    private static bool IsOptionalPropertyFailure(Exception exception) =>
        exception is not OperationCanceledException &&
        exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException;

    private readonly record struct ClassicApAudio(
        ushort ProductId,
        string Name,
        string? ContainerId,
        string Id);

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
        var result = await RazerBluetoothDiscovery.GetCharacteristicsAsync(service, cancellationToken)
            .ConfigureAwait(false);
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
        (LooksLikeRazerAudio(device.Name) ||
         (device.ProductId != 0 && RazerApBleHeadsetService.IsSupported(device.ProductId))) &&
        !WindowsBluetoothDiscovery.IsAwAudioDevice(device) &&
        device.ProductId != RazerLaylaProtocol.ProductId &&
        RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId,
            RazerProductAliases.Canonical(device.ProductId))?.Category != DeviceCategory.Mouse &&
        RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId,
            device.ProductId)?.Category != DeviceCategory.Mouse &&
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
    private readonly BluetoothLEDevice? _bluetooth;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _write;
    private readonly GattCharacteristic _notify;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly ApBleNotificationInbox _incoming = new();
    private int _disposed;

    private WindowsRazerApBleTransport(
        BluetoothLEDevice? bluetooth,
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
        BluetoothLEDevice? bluetooth = null;
        GattDeviceService? service = null;
        IReadOnlyList<GattDeviceService> servicesToDispose = [];
        WindowsRazerApBleTransport? transport = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(deviceId) &&
                !deviceId.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    service = await GattDeviceService.FromIdAsync(deviceId)
                        .AsTask(cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or InvalidOperationException or
                        System.Runtime.InteropServices.COMException)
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
                    throw new InvalidOperationException("The Bluetooth device could not be opened.");

                var services = await RazerBluetoothDiscovery.GetGattServicesAsync(bluetooth, cancellationToken)
                    .ConfigureAwait(false);
                servicesToDispose = services.Services;
                if (services.Status != GattCommunicationStatus.Success)
                    throw new InvalidOperationException(
                        $"Reading the GATT services failed: {services.Status}.");

                foreach (var candidate in services.Services)
                {
                    if (await FindLayoutAsync(candidate, cancellationToken).ConfigureAwait(false) is not null)
                    {
                        service = candidate;
                        break;
                    }
                }
            }

            if (service is null)
                throw new InvalidOperationException(
                    "The device did not expose a known Razer AP-BLE characteristic pair.");
            var layout = await FindLayoutAsync(service, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException(
                    "The device did not expose a known Razer AP-BLE characteristic pair.");

            transport = new WindowsRazerApBleTransport(bluetooth, service, layout.Write, layout.Notify);
            var status = await layout.Notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                NotificationConfiguration(layout.Notify.CharacteristicProperties))
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
            {
                throw new InvalidOperationException(
                    $"Subscribing to the Razer AP-BLE notify characteristic failed: {status}.");
            }

            // External-change characteristics carry a separate stream, not command fragments.
            return transport;
        }
        catch
        {
            if (transport is not null) transport.Dispose();
            else
            {
                service?.Dispose();
                bluetooth?.Dispose();
            }
            throw;
        }
        finally
        {
            foreach (var item in servicesToDispose)
            {
                if (!ReferenceEquals(item, transport?._service) && !ReferenceEquals(item, service))
                    item.Dispose();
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
        _bluetooth?.Dispose();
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
        var result = await RazerBluetoothDiscovery.GetCharacteristicsAsync(service, cancellationToken)
            .ConfigureAwait(false);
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
