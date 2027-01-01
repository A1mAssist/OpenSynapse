using System.Globalization;
using System.Threading.Channels;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerBleDevice(string Id, string Name, ushort ProductId = 0)
{
    public string? ContainerId { get; init; }
    public ulong? BluetoothAddress { get; init; }
    /// <summary>The device came from the AudioAWKittyBLE GATT service or its BLE advertisement.</summary>
    public bool IsAudioWiseBle { get; init; }
    /// <summary>The device path carries the wired/BLE product id as <c>_PID&amp;00B5_REV&amp;</c>.</summary>
    public static ushort ParseProductId(string id)
    {
        var marker = id.IndexOf("_PID&", StringComparison.OrdinalIgnoreCase);
        return marker >= 0 &&
            id.Length >= marker + 9 &&
            ushort.TryParse(
                id.AsSpan(marker + 5, 4),
                NumberStyles.HexNumber,
                CultureInfo.InvariantCulture,
                out var productId)
            ? productId
            : (ushort)0;
    }
}

/// <summary>One GATT round trip: write a protocol 30 frame and return the next notification.</summary>
public interface IRazerBleTransport : IDisposable
{
    // A maintained GATT session may reconnect without the selected device being replaced.
    long? ConnectionVersion => 0;

    Task<byte[]?> ExchangeAsync(
        ReadOnlyMemory<byte> frame,
        TimeSpan timeout,
        CancellationToken cancellationToken);

    Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> frame, TimeSpan timeout,
        CancellationToken cancellationToken, long connectionVersion)
    {
        if (ConnectionVersion != connectionVersion) throw new OperationCanceledException("The BLE connection changed.");
        return ExchangeAsync(frame, timeout, cancellationToken);
    }
}

public static class RazerBleDiscovery
{
    /// <summary>
    /// Devices that expose Razer's BLE service. The proprietary service UUID is the filter;
    /// the middleware additionally checks the vendor id in the advertisement, which Windows
    /// does not surface through this selector.
    /// </summary>
    public static async Task<IReadOnlyList<RazerBleDevice>> FindAsync(CancellationToken cancellationToken = default)
    {
        var devices = new List<RazerBleDevice>();
        var hid = await FindHidDevicesAsync(cancellationToken).ConfigureAwait(false);
        var found = await FindGattServicesAsync(RazerBleProtocol30.ServiceUuid, cancellationToken)
            .ConfigureAwait(false);
        foreach (var item in found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var address = PropertyAddress(item) ?? RazerBluetoothDiscovery.ParseAddress(item.Id);
            var rawName = item.Name ?? string.Empty;
            if (address is { } knownAddress && hid.TryGetValue(knownAddress, out var hidInfo))
                rawName = RazerBluetoothDiscovery.PreferName(rawName, hidInfo.Name);
            var productId = RazerBluetoothDiscovery.ParseProductId(item.Id);
            if (productId == 0 && address is { } lookup && hid.TryGetValue(lookup, out var hidIdentity))
                productId = hidIdentity.ProductId;
            if (productId == RazerLaylaProtocol.ProductId) continue;
            // AP-BLE audio shares the 52401523 service but speaks a different frame;
            // leaving it here would open a protocol-30 session against a headset.
            if (RazerHeadsetChannelCatalog.Resolve(productId) is
                RazerHeadsetChannel.ApBle or RazerHeadsetChannel.AudiowiseBle) continue;
            if (productId != 0 && RazerBluetoothDiscovery.IsKnownAudioProductId(productId)) continue;
            var candidate = new RazerBleDevice(item.Id, rawName, productId)
            {
                ContainerId = PropertyContainer(item) ?? (address is { } c && hid.TryGetValue(c, out var identity) ? identity.ContainerId : null),
                BluetoothAddress = address,
            };
            if (WindowsBluetoothDiscovery.IsAwAudioDevice(candidate)) continue;
            if (productId == 0 &&
                (RazerBluetoothDiscovery.IsRazerStereoName(candidate.Name) ||
                 RazerBluetoothDiscovery.IsLaylaName(candidate.Name))) continue;
            if (RazerApBleDiscovery.LooksLikeRazerAudio(candidate.Name)) continue;
            AddOrMerge(devices, candidate);
        }

        var pods = await FindGattServicesAsync(RazerLaylaProtocol.ServiceUuid, cancellationToken)
            .ConfigureAwait(false);
        foreach (var item in pods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = item.Name ?? string.Empty;
            var explicitId = RazerBluetoothDiscovery.ParseProductId(item.Id);
            if (explicitId != 0 && explicitId != RazerLaylaProtocol.ProductId) continue;
            if (explicitId == 0 && !RazerBluetoothDiscovery.IsLaylaName(name)) continue;
            var address = PropertyAddress(item) ?? RazerBluetoothDiscovery.ParseAddress(item.Id);
            var containerId = PropertyContainer(item);
            if (string.IsNullOrWhiteSpace(containerId) && address is { } podAddress &&
                hid.TryGetValue(podAddress, out var hidInfo))
                containerId = hidInfo.ContainerId;
            AddOrMerge(devices, new RazerBleDevice(item.Id, ResolveLaylaName(name), RazerLaylaProtocol.ProductId)
            {
                ContainerId = containerId,
                BluetoothAddress = address,
            });
        }

        foreach (var (address, identity) in hid)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var existingIndex = devices.FindIndex(device => device.BluetoothAddress == address);
            if (existingIndex >= 0)
            {
                var existing = devices[existingIndex];
                if ((string.IsNullOrWhiteSpace(existing.ContainerId) &&
                        !string.IsNullOrWhiteSpace(identity.ContainerId)) ||
                    (existing.ProductId == 0 && identity.ProductId != 0))
                {
                    devices[existingIndex] = existing with
                    {
                        ContainerId = string.IsNullOrWhiteSpace(existing.ContainerId)
                            ? identity.ContainerId
                            : existing.ContainerId,
                        ProductId = existing.ProductId != 0 ? existing.ProductId : identity.ProductId,
                    };
                }
                continue;
            }
            var isLayla = identity.ProductId == RazerLaylaProtocol.ProductId ||
                RazerBluetoothDiscovery.IsLaylaName(identity.Name);
            if (isLayla)
            {
                if (await ConfirmProtocolServiceAsync(address, layla: true, cancellationToken).ConfigureAwait(false)
                    is { } openedPod)
                {
                    AddOrMerge(devices, new RazerBleDevice(openedPod.Id, ResolveLaylaName(identity.Name),
                        RazerLaylaProtocol.ProductId)
                    {
                        ContainerId = identity.ContainerId ?? openedPod.ContainerId,
                        BluetoothAddress = address,
                    });
                }
                continue;
            }

            if (identity.ProductId == 0) continue;
            if (RazerBluetoothDiscovery.IsKnownAudioProductId(identity.ProductId) ||
                RazerHeadsetChannelCatalog.Resolve(identity.ProductId) is
                    RazerHeadsetChannel.ApBle or RazerHeadsetChannel.AudiowiseBle) continue;
            var canonical = RazerProductAliases.Canonical(identity.ProductId);
            if (!RazerBluetoothDiscovery.IsProtocol30ProductId(identity.ProductId) &&
                RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, identity.ProductId) is null &&
                RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, canonical) is null)
                continue;
            if (await ConfirmProtocolServiceAsync(address, layla: false, cancellationToken).ConfigureAwait(false)
                is { } openedMouse)
            {
                AddOrMerge(devices, new RazerBleDevice(openedMouse.Id, openedMouse.Name, identity.ProductId)
                {
                    ContainerId = openedMouse.ContainerId ?? identity.ContainerId,
                    BluetoothAddress = address,
                });
            }
        }

        foreach (var device in devices)
            if (Guid.TryParse(device.ContainerId, out var container) && container != Guid.Empty)
                RazerPeripheralFirmwareMaintenance.RegisterEndpoint(device.ProductId, device.Id, $"container:{container:D}");
        return devices.ToArray();
    }

    private static async Task<DeviceInformation[]> FindGattServicesAsync(
        Guid serviceUuid,
        CancellationToken cancellationToken)
    {
        var selector = GattDeviceService.GetDeviceSelectorFromUuid(serviceUuid);
        try
        {
            try
            {
                var found = await DeviceInformation.FindAllAsync(
                        selector,
                        ["System.Devices.ContainerId", "System.Devices.Aep.DeviceAddress"])
                    .AsTask(cancellationToken).ConfigureAwait(false);
                return found.ToArray();
            }
            catch (Exception exception) when (
                exception is ArgumentException or InvalidOperationException or
                    System.Runtime.InteropServices.COMException)
            {
                var found = await DeviceInformation.FindAllAsync(selector)
                    .AsTask(cancellationToken).ConfigureAwait(false);
                return found.ToArray();
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }

    private static async Task<Dictionary<ulong, HidIdentity>> FindHidDevicesAsync(
        CancellationToken cancellationToken)
    {
        var found = new Dictionary<ulong, HidIdentity>();
        try
        {
            var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
                RazerHidDeviceDefinition.VendorId, cancellationToken).ConfigureAwait(false);
            foreach (var item in interfaces)
            {
                if (!WindowsHidDiscovery.IsBluetoothHidPath(item.DevicePath)) continue;
                if (RazerBluetoothDiscovery.ParseAddress(item.DevicePath) is not { } address || address == 0) continue;
                var name = item.ProductName ?? string.Empty;
                if (found.TryGetValue(address, out var existing))
                {
                    found[address] = new HidIdentity(
                        existing.ProductId != 0 ? existing.ProductId : item.ProductId,
                        RazerBluetoothDiscovery.PreferName(existing.Name, name),
                        existing.ContainerId ?? item.ContainerId);
                }
                else
                {
                    found[address] = new HidIdentity(item.ProductId, name, item.ContainerId);
                }
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
        }
        return found;
    }

    private static async Task<(string Id, string Name, string? ContainerId)?> ConfirmProtocolServiceAsync(
        ulong address,
        bool layla,
        CancellationToken cancellationToken)
    {
        BluetoothLEDevice? bluetooth = null;
        try
        {
            bluetooth = await BluetoothLEDevice.FromBluetoothAddressAsync(address)
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (bluetooth is null) return null;
            var services = await RazerBluetoothDiscovery.GetGattServicesAsync(bluetooth, cancellationToken)
                .ConfigureAwait(false);
            try
            {
                if (services.Status != GattCommunicationStatus.Success) return null;
                var wanted = layla ? RazerLaylaProtocol.ServiceUuid : RazerBleProtocol30.ServiceUuid;
                var writeUuid = layla ? RazerLaylaProtocol.WriteUuid : RazerBleProtocol30.WriteCharacteristicUuid;
                var notifyUuid = layla ? RazerLaylaProtocol.NotifyUuid : RazerBleProtocol30.NotifyCharacteristicUuid;
                foreach (var service in services.Services)
                {
                    if (service.Uuid != wanted) continue;
                    var characteristics = await RazerBluetoothDiscovery.GetCharacteristicsAsync(
                        service, cancellationToken).ConfigureAwait(false);
                    if (characteristics.Status != GattCommunicationStatus.Success) continue;
                    var write = characteristics.Characteristics.FirstOrDefault(item => item.Uuid == writeUuid);
                    var notify = characteristics.Characteristics.FirstOrDefault(item => item.Uuid == notifyUuid);
                    if (write is null || notify is null) continue;
                    if ((write.CharacteristicProperties &
                        (GattCharacteristicProperties.Write | GattCharacteristicProperties.WriteWithoutResponse)) == 0)
                        continue;
                    if ((notify.CharacteristicProperties &
                        (GattCharacteristicProperties.Notify | GattCharacteristicProperties.Indicate)) == 0)
                        continue;
                    var id = string.IsNullOrWhiteSpace(bluetooth.DeviceId)
                        ? $"BluetoothLE#{address:X12}"
                        : bluetooth.DeviceId;
                    return (id, bluetooth.Name ?? string.Empty, null);
                }
            }
            finally
            {
                foreach (var service in services.Services)
                    service.Dispose();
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

    private static string ResolveLaylaName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        !string.Equals(name.Trim(), "Razer Stereo", StringComparison.OrdinalIgnoreCase) &&
        !string.Equals(name.Trim(), "Razer BLE", StringComparison.OrdinalIgnoreCase)
            ? name
            : "Razer Wireless Control Pod";

    private static ulong? PropertyAddress(DeviceInformation item) =>
        RazerBluetoothDiscovery.ParseAddress(
            item.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var value) ? value : null);

    private static string? PropertyContainer(DeviceInformation item) =>
        item.Properties.TryGetValue("System.Devices.ContainerId", out var value) ? value?.ToString() : null;

    private static void AddOrMerge(List<RazerBleDevice> devices, RazerBleDevice candidate)
    {
        var index = RazerBluetoothDiscovery.FindDeviceIndex(devices, candidate);
        if (index >= 0)
            devices[index] = RazerBluetoothDiscovery.MergeDevice(devices[index], candidate);
        else
            devices.Add(candidate);
    }

    private sealed record HidIdentity(ushort ProductId, string Name, string? ContainerId);
}

/// <summary>
/// GATT client for protocol 30: service 52401523, write 52401524, notify 52401525.
/// </summary>
public sealed class WindowsRazerBleTransport : IRazerBleTransport
{
    private readonly BluetoothLEDevice? _bluetooth;
    private readonly GattDeviceService _service;
    private readonly GattCharacteristic _write;
    private readonly GattCharacteristic _notify;
    private readonly GattWriteOption _writeOption;
    private readonly bool _layla;
    private readonly SemaphoreSlim _exchange = new(1, 1);
    private readonly Channel<byte[]> _incoming = Channel.CreateUnbounded<byte[]>();
    private long _connectionVersion;

    public long? ConnectionVersion
    {
        get
        {
            try
            {
                return _service.Session.SessionStatus == GattSessionStatus.Active
                    ? Volatile.Read(ref _connectionVersion) : null;
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or ObjectDisposedException)
            {
                return null;
            }
        }
    }

    private void OnSessionStatusChanged(GattSession sender, GattSessionStatusChangedEventArgs args)
    {
        if (args.Status == GattSessionStatus.Closed) Interlocked.Increment(ref _connectionVersion);
    }

    private WindowsRazerBleTransport(
        BluetoothLEDevice? bluetooth,
        GattDeviceService service,
        GattCharacteristic write,
        GattCharacteristic notify,
        bool layla)
    {
        _bluetooth = bluetooth;
        _service = service;
        _write = write;
        _notify = notify;
        _layla = layla;
        // Razer's BLEProtocol30 uses writeWithoutResponse whenever the characteristic
        // supports it, and a write request otherwise.
        _writeOption = (write.CharacteristicProperties & GattCharacteristicProperties.WriteWithoutResponse) != 0
            ? GattWriteOption.WriteWithoutResponse
            : GattWriteOption.WriteWithResponse;
        _notify.ValueChanged += OnValueChanged;
        _service.Session.SessionStatusChanged += OnSessionStatusChanged;
    }

    public static async Task<WindowsRazerBleTransport> ConnectAsync(
        string deviceId,
        CancellationToken cancellationToken = default,
        bool layla = false)
    {
        BluetoothLEDevice? bluetooth = null;
        GattDeviceService? service = null;
        IReadOnlyList<GattDeviceService> servicesToDispose = [];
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
                    throw new InvalidOperationException("The Razer BLE device could not be opened.");

                var services = await RazerBluetoothDiscovery.GetGattServicesAsync(bluetooth, cancellationToken)
                    .ConfigureAwait(false);
                servicesToDispose = services.Services;
                if (services.Status != GattCommunicationStatus.Success)
                    throw new InvalidOperationException(
                        $"Reading the Razer BLE GATT services failed: {services.Status}.");
                var wanted = layla ? RazerLaylaProtocol.ServiceUuid : RazerBleProtocol30.ServiceUuid;
                service = services.Services.FirstOrDefault(item => item.Uuid == wanted);
                if (service is null)
                    throw new InvalidOperationException("The Razer BLE service was not found.");
            }

            // Keep the peripheral connected for the whole session.
            service.Session.MaintainConnection = true;

            var write = await FindCharacteristicAsync(
                service, layla ? RazerLaylaProtocol.WriteUuid : RazerBleProtocol30.WriteCharacteristicUuid, cancellationToken).ConfigureAwait(false);
            var notify = await FindCharacteristicAsync(
                service, layla ? RazerLaylaProtocol.NotifyUuid : RazerBleProtocol30.NotifyCharacteristicUuid, cancellationToken).ConfigureAwait(false);

            var status = await notify.WriteClientCharacteristicConfigurationDescriptorAsync(
                GattClientCharacteristicConfigurationDescriptorValue.Notify).AsTask(cancellationToken).ConfigureAwait(false);
            if (status != GattCommunicationStatus.Success)
                throw new InvalidOperationException($"Subscribing to the Razer BLE notify characteristic failed: {status}.");

            cancellationToken.ThrowIfCancellationRequested();
            return new WindowsRazerBleTransport(bluetooth, service, write, notify, layla);
        }
        catch
        {
            service?.Dispose();
            bluetooth?.Dispose();
            throw;
        }
        finally
        {
            foreach (var item in servicesToDispose)
                if (!ReferenceEquals(item, service)) item.Dispose();
        }
    }

    public Task<byte[]?> ExchangeAsync(
        ReadOnlyMemory<byte> frame,
        TimeSpan timeout,
        CancellationToken cancellationToken) => ExchangeAsync(frame, timeout, cancellationToken,
            ConnectionVersion ?? throw new OperationCanceledException("The BLE connection is unavailable."));

    public async Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> frame, TimeSpan timeout,
        CancellationToken cancellationToken, long connectionVersion)
    {
        CheckConnection(connectionVersion);
        await _exchange.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            CheckConnection(connectionVersion);
            while (_incoming.Reader.TryRead(out _))
            {
                // Drop notifications left over from an earlier command.
            }

            await WriteFrameAsync(frame, connectionVersion, cancellationToken).ConfigureAwait(false);
            CheckConnection(connectionVersion);

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout);
            var response = _layla ? null : new RazerBleResponseBuffer(frame.ToArray());
            try
            {
                while (true)
                {
                    var fragment = await _incoming.Reader.ReadAsync(timeoutSource.Token).ConfigureAwait(false);
                    CheckConnection(connectionVersion);
                    if (_layla)
                    {
                        // Layla notifications are complete frames; ignore other transactions.
                        if (fragment.Length == 0 || fragment[0] != frame.Span[0]) continue;
                        return fragment;
                    }
                    if (response!.Append(fragment) is { } complete) return complete;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                CheckConnection(connectionVersion);
                return response?.Finish();
            }
        }
        finally
        {
            _exchange.Release();
        }
    }

    public void Dispose()
    {
        _service.Session.SessionStatusChanged -= OnSessionStatusChanged;
        _notify.ValueChanged -= OnValueChanged;
        _incoming.Writer.TryComplete();
        _service.Dispose();
        _bluetooth?.Dispose();
        _exchange.Dispose();
    }

    private void OnValueChanged(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        CryptographicBuffer.CopyToByteArray(args.CharacteristicValue, out var value);
        _incoming.Writer.TryWrite(value);
    }

    private void CheckConnection(long version)
    {
        if (ConnectionVersion != version) throw new OperationCanceledException("The BLE connection changed.");
    }

    private async Task WriteFrameAsync(ReadOnlyMemory<byte> frame, long version, CancellationToken cancellationToken)
    {
        if (_layla)
        {
            await WriteAsync(frame, version, cancellationToken).ConfigureAwait(false);
            return;
        }
        // Razer writes the 8-byte header as its own GATT write and sends the payload
        // in 20-byte chunks; one long write exceeds the default BLE MTU.
        var headerLength = Math.Min(RazerBleProtocol30.RequestHeaderLength, frame.Length);
        await WriteAsync(frame.Slice(0, headerLength), version, cancellationToken).ConfigureAwait(false);
        for (var offset = headerLength; offset < frame.Length; offset += RazerBleProtocol30.PayloadChunkLength)
        {
            await WriteAsync(
                frame.Slice(offset, Math.Min(RazerBleProtocol30.PayloadChunkLength, frame.Length - offset)),
                version, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WriteAsync(ReadOnlyMemory<byte> value, long version, CancellationToken cancellationToken)
    {
        CheckConnection(version);
        var result = await _write.WriteValueWithResultAsync(
            CryptographicBuffer.CreateFromByteArray(value.ToArray()),
            _writeOption).AsTask(cancellationToken).ConfigureAwait(false);
        if (result.Status != GattCommunicationStatus.Success)
        {
            throw new IOException($"GATT write failed: {result.Status}.");
        }
    }

    private static async Task<GattCharacteristic> FindCharacteristicAsync(
        GattDeviceService service,
        Guid uuid,
        CancellationToken cancellationToken)
    {
        var result = await RazerBluetoothDiscovery.GetCharacteristicsAsync(service, cancellationToken)
            .ConfigureAwait(false);
        var characteristic = result.Status == GattCommunicationStatus.Success
            ? result.Characteristics.FirstOrDefault(item => item.Uuid == uuid)
            : null;
        if (characteristic is null)
        {
            throw new InvalidOperationException($"The Razer BLE characteristic {uuid} is missing: {result.Status}.");
        }

        return characteristic;
    }
}


