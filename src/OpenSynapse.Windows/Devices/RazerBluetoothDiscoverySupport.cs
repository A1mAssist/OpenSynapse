using System.Buffers.Binary;
using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Security.Cryptography;

namespace OpenSynapse.Windows.Devices;

internal sealed record RazerPairedBluetoothDevice(
    string Id,
    string Name,
    ulong? Address,
    string? ContainerId,
    ushort ProductId);

internal sealed record RazerClassicBluetoothDevice(
    string Id,
    string Name,
    ulong BleAddress,
    string? ContainerId,
    ushort ProductId);

internal sealed record RazerBleAdvertisement(
    ulong Address,
    string Name,
    ushort ProductId,
    IReadOnlyList<Guid> ServiceUuids);

/// <summary>
/// Shared Windows Bluetooth endpoint identity and advertisement helpers. Razer audio
/// headsets and BLE HID devices are identified by their system endpoints first; the
/// BLE advertisement supplies the transport-visible identity Windows can hide.
/// </summary>
internal static class RazerBluetoothDiscovery
{
    internal const ushort RazerCompanyId = 0x1532;
    internal const ushort RazerBluetoothCompanyId = 0x068E;
    internal static readonly Guid AwServiceUuid = RazerAwBleProtocol.ServiceUuid;
    internal static readonly Guid Fe2cServiceUuid = new("0000fe2c-0000-1000-8000-00805f9b34fb");

    internal static async Task<IReadOnlyList<RazerPairedBluetoothDevice>> FindPairedBleAsync(
        CancellationToken cancellationToken = default)
    {
        var selector = BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
        DeviceInformationCollection found;
        try
        {
            found = await DeviceInformation.FindAllAsync(
                    selector,
                    new[] { "System.Devices.Aep.DeviceAddress", "System.Devices.ContainerId" })
                .AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsOptionalPropertyFailure(exception))
        {
            found = await DeviceInformation.FindAllAsync(selector)
                .AsTask(cancellationToken).ConfigureAwait(false);
        }

        return found.Select(item => new RazerPairedBluetoothDevice(
                item.Id,
                item.Name ?? string.Empty,
                ParseAddress(PropertyValue(item, "System.Devices.Aep.DeviceAddress")) ??
                    ParseAddress(item.Id),
                PropertyString(item, "System.Devices.ContainerId"),
                ParseProductId(item.Id)))
            .ToArray();
    }

    internal static async Task<IReadOnlyList<RazerClassicBluetoothDevice>> FindPairedClassicAsync(
        Func<string, string, ushort, bool> include,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(include);
        var selector = BluetoothDevice.GetDeviceSelectorFromPairingState(true);
        DeviceInformationCollection found;
        try
        {
            found = await DeviceInformation.FindAllAsync(
                    selector,
                    new[] { "System.Devices.ContainerId", "System.Devices.Aep.DeviceAddress" })
                .AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsOptionalPropertyFailure(exception))
        {
            found = await DeviceInformation.FindAllAsync(selector)
                .AsTask(cancellationToken).ConfigureAwait(false);
        }

        var result = new List<RazerClassicBluetoothDevice>();
        foreach (var item in found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = item.Name ?? string.Empty;
            var productId = ParseProductId(item.Id);
            if (!include(item.Id, name, productId))
            {
                continue;
            }

            BluetoothDevice? device = null;
            try
            {
                device = await BluetoothDevice.FromIdAsync(item.Id).AsTask(cancellationToken).ConfigureAwait(false);
                var classicAddress = device?.BluetoothAddress ??
                    ParseAddress(PropertyValue(item, "System.Devices.Aep.DeviceAddress"));
                if (classicAddress is not { } address || address == 0)
                {
                    continue;
                }

                result.Add(new RazerClassicBluetoothDevice(
                    item.Id,
                    PreferName(name, device?.Name ?? string.Empty),
                    ToBleAddressFromClassic(address),
                    PropertyString(item, "System.Devices.ContainerId"),
                    productId));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // One paired endpoint that cannot be opened must not hide the others.
            }
            finally
            {
                device?.Dispose();
            }
        }

        return result;
    }

    internal static async Task<IReadOnlyDictionary<ulong, RazerBleAdvertisement>> ScanAdvertisementsAsync(
        Func<RazerBleAdvertisement, bool> accept,
        TimeSpan duration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accept);
        var seen = new Dictionary<ulong, RazerBleAdvertisement>();
        var watcher = new BluetoothLEAdvertisementWatcher
        {
            ScanningMode = BluetoothLEScanningMode.Active,
        };

        void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
        {
            try
            {
                var advertisement = args.Advertisement;
                var name = advertisement.LocalName ?? string.Empty;
                var productId = ReadRazerProductId(advertisement);
                var services = advertisement.ServiceUuids?.ToArray() ?? [];
                var candidate = new RazerBleAdvertisement(args.BluetoothAddress, name, productId, services);
                if (!accept(candidate))
                {
                    return;
                }

                lock (seen)
                {
                    if (seen.TryGetValue(args.BluetoothAddress, out var existing))
                    {
                        seen[args.BluetoothAddress] = existing with
                        {
                            Name = PreferName(existing.Name, candidate.Name),
                            ProductId = existing.ProductId != 0 ? existing.ProductId : candidate.ProductId,
                            ServiceUuids = existing.ServiceUuids.Concat(candidate.ServiceUuids).Distinct().ToArray(),
                        };
                    }
                    else
                    {
                        seen[args.BluetoothAddress] = candidate;
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A malformed advertisement must not stop the scan.
            }
        }

        watcher.Received += OnReceived;
        try
        {
            watcher.Start();
            await Task.Delay(duration, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            watcher.Received -= OnReceived;
            watcher.Stop();
        }

        lock (seen)
        {
            return new Dictionary<ulong, RazerBleAdvertisement>(seen);
        }
    }

    internal static ushort ReadRazerProductId(BluetoothLEAdvertisement advertisement)
    {
        foreach (var manufacturer in advertisement.ManufacturerData)
        {
            CryptographicBuffer.CopyToByteArray(manufacturer.Data, out var data);
            var productId = ReadRazerProductId(manufacturer.CompanyId, data);
            if (productId != 0)
            {
                return productId;
            }
        }

        return 0;
    }

    internal static ushort ReadRazerProductId(ushort companyId, ReadOnlySpan<byte> data)
    {
        if (companyId is not (RazerCompanyId or RazerBluetoothCompanyId) || data.Length < 2)
        {
            return 0;
        }

        // WinRT strips the company ID from ManufacturerData.Data. Tolerate raw buffers too.
        var offset = data.Length >= 4 &&
            BinaryPrimitives.ReadUInt16LittleEndian(data) == companyId ? 2 : 0;
        return BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);
    }

    internal static ulong ToBleAddressFromClassic(ulong classicAddress)
    {
        var fourth = (byte)((classicAddress >> 16) & 0xFF);
        fourth = fourth == 0xFF ? (byte)0 : (byte)(fourth + 1);
        return (classicAddress & ~(0xFFUL << 16)) | ((ulong)fourth << 16);
    }

    internal static ulong? ParseAddress(object? raw) => raw switch
    {
        ulong address => address == 0 ? null : address,
        string text => ParseAddress(text),
        _ => null,
    };

    internal static ulong? ParseAddress(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        var direct = trimmed.Replace(":", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Trim('{', '}');
        if (TryParseHex12(direct, out var simple))
        {
            return simple;
        }

        var bluetoothLe = trimmed.LastIndexOf("BluetoothLE", StringComparison.OrdinalIgnoreCase);
        if (bluetoothLe >= 0)
        {
            var tail = trimmed[(bluetoothLe + "BluetoothLE".Length)..].TrimStart('#', ':', '_');
            var hex = new string(tail.TakeWhile(character =>
                    Uri.IsHexDigit(character) || IsHexSeparator(character))
                .Where(Uri.IsHexDigit)
                .ToArray());
            if (TryParseHex12(hex, out var address))
            {
                return address;
            }
        }

        // BTHENUM audio endpoints carry the radio address before the interface suffix.
        var classicSuffix = trimmed.LastIndexOf("_C00000000", StringComparison.OrdinalIgnoreCase);
        if (classicSuffix >= 12)
        {
            var segmentStart = trimmed.LastIndexOf('\\', classicSuffix) + 1;
            if (classicSuffix - segmentStart >= 12 &&
                TryParseHexTail12(trimmed[segmentStart..classicSuffix], out var classicAddress))
            {
                return classicAddress;
            }
        }

        // HID device paths carry _REV&0001_<mac> and BTHLE paths carry DEV_<mac>.
        var revision = trimmed.LastIndexOf("_REV&", StringComparison.OrdinalIgnoreCase);
        if (revision >= 0)
        {
            var tail = trimmed[(revision + 5)..];
            var separator = tail.IndexOf('_');
            if (separator >= 0 && TryParseHex12(tail[(separator + 1)..], out var address))
            {
                return address;
            }
        }

        var device = trimmed.LastIndexOf("DEV_", StringComparison.OrdinalIgnoreCase);
        if (device >= 0 && TryParseHex12(trimmed[(device + 4)..], out var devAddress))
        {
            return devAddress;
        }

        var ampersand = trimmed.LastIndexOf('&');
        if (ampersand >= 0 && TryParseHex12(trimmed[(ampersand + 1)..], out var tailAddress))
        {
            return tailAddress;
        }

        return null;
    }

    internal static ushort ParseProductId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return 0;
        }

        var productId = RazerBleDevice.ParseProductId(id);
        if (productId != 0)
        {
            return productId;
        }

        return DeviceIdParser.TryParse(id, out var vendorId, out productId) &&
            vendorId is RazerCompanyId or RazerBluetoothCompanyId
                ? productId
                : (ushort)0;
    }

    internal static bool IsRazerStereoName(string? name) =>
        string.Equals(name?.Trim(), "Razer Stereo", StringComparison.OrdinalIgnoreCase);

    internal static bool IsLaylaName(string? name) =>
        !string.IsNullOrWhiteSpace(name) &&
        (name.Contains("Control Pod", StringComparison.OrdinalIgnoreCase) ||
         name.Contains("Layla", StringComparison.OrdinalIgnoreCase));

    internal static bool IsKnownAudioProductId(ushort productId) =>
        productId != 0 &&
        (RazerHeadsetAudioService.Products.ContainsKey(productId) ||
         RazerAwBleHeadsetService.IsSupported(productId) ||
         RazerApBleHeadsetService.IsSupported(productId) ||
         RazerHeadsetChannelCatalog.Resolve(productId) is
             RazerHeadsetChannel.ApBle or RazerHeadsetChannel.AudiowiseBle);

    internal static bool IsProtocol30ProductId(ushort productId) =>
        productId != 0 &&
        (RazerProximitySensorProfiles.IsBleProductId(productId) ||
         RazerProductAliases.IsBleAlias(productId) ||
         // Older rzDevice30 identities from the official manifests without a
         // calibration profile or a wired-product alias entry.
         productId is 0x00C9 or 0x00D2 or 0x025B or 0x0272 or 0x0291 or 0x0297 or
             0x02CE or 0x0F2D or 0x0F36);

    internal static bool SameContainer(string? left, string? right) =>
        Guid.TryParse(left, out var leftId) &&
        Guid.TryParse(right, out var rightId) &&
        leftId != Guid.Empty &&
        leftId == rightId;

    internal static bool MatchesDevice(RazerBleDevice left, RazerBleDevice right)
    {
        if (left.BluetoothAddress is { } leftAddress && right.BluetoothAddress is { } rightAddress)
        {
            return leftAddress == rightAddress;
        }

        if (StringComparer.OrdinalIgnoreCase.Equals(left.Id, right.Id))
        {
            return true;
        }

        return SameContainer(left.ContainerId, right.ContainerId);
    }

    internal static int FindDeviceIndex(IReadOnlyList<RazerBleDevice> devices, RazerBleDevice candidate)
    {
        for (var index = 0; index < devices.Count; index++)
        {
            if (MatchesDevice(devices[index], candidate))
            {
                return index;
            }
        }

        return -1;
    }

    internal static RazerBleDevice MergeDevice(RazerBleDevice existing, RazerBleDevice candidate) =>
        new(
            PreferDeviceId(existing.Id, candidate.Id),
            PreferName(existing.Name, candidate.Name),
            existing.ProductId != 0 ? existing.ProductId : candidate.ProductId)
        {
            ContainerId = !string.IsNullOrWhiteSpace(existing.ContainerId)
                ? existing.ContainerId : candidate.ContainerId,
            BluetoothAddress = existing.BluetoothAddress ?? candidate.BluetoothAddress,
            IsAudioWiseBle = existing.IsAudioWiseBle || candidate.IsAudioWiseBle,
        };

    private static string PreferDeviceId(string first, string second)
    {
        var firstCanonical = first.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase);
        var secondCanonical = second.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase);
        return !firstCanonical && secondCanonical ? second : first;
    }

    internal static string PreferName(string first, string second)
    {
        if (!IsGenericName(first))
        {
            return first;
        }

        return !IsGenericName(second)
            ? second
            : !string.IsNullOrWhiteSpace(first) ? first : second;
    }

    internal static bool IsGenericName(string? name) =>
        string.IsNullOrWhiteSpace(name) ||
        IsRazerStereoName(name) ||
        string.Equals(name.Trim(), "Razer Audio BLE", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name.Trim(), "Razer BLE", StringComparison.OrdinalIgnoreCase);

    internal static async Task<GattDeviceServicesResult> GetGattServicesAsync(
        BluetoothLEDevice bluetooth,
        CancellationToken cancellationToken)
    {
        try
        {
            var uncached = await bluetooth.GetGattServicesAsync(BluetoothCacheMode.Uncached)
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (uncached.Status == GattCommunicationStatus.Success)
            {
                return uncached;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Cached service records can still be usable when the live query is unavailable.
        }

        return await bluetooth.GetGattServicesAsync(BluetoothCacheMode.Cached)
            .AsTask(cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<GattCharacteristicsResult> GetCharacteristicsAsync(
        GattDeviceService service,
        CancellationToken cancellationToken)
    {
        try
        {
            var uncached = await service.GetCharacteristicsAsync(BluetoothCacheMode.Uncached)
                .AsTask(cancellationToken).ConfigureAwait(false);
            if (uncached.Status == GattCommunicationStatus.Success)
            {
                return uncached;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // An unconnected peripheral usually only exposes its cached service tree.
        }

        return await service.GetCharacteristicsAsync(BluetoothCacheMode.Cached)
            .AsTask(cancellationToken).ConfigureAwait(false);
    }

    private static bool IsHexSeparator(char character) => character is ':' or '-';

    private static bool TryParseHex12(string text, out ulong address)
    {
        address = 0;
        if (text.Length < 12 || !text.Take(12).All(Uri.IsHexDigit))
        {
            return false;
        }

        if (text.Length > 12 && Uri.IsHexDigit(text[12]))
        {
            return false;
        }

        return ulong.TryParse(
            text.AsSpan(0, 12),
            NumberStyles.AllowHexSpecifier,
            CultureInfo.InvariantCulture,
            out address);
    }

    private static bool TryParseHexTail12(string text, out ulong address)
    {
        address = 0;
        if (text.Length < 12)
        {
            return false;
        }

        var tail = text[^12..];
        return tail.All(Uri.IsHexDigit) &&
            ulong.TryParse(
                tail,
                NumberStyles.AllowHexSpecifier,
                CultureInfo.InvariantCulture,
                out address);
    }

    private static object? PropertyValue(DeviceInformation item, string key) =>
        item.Properties.TryGetValue(key, out var value) ? value : null;

    private static string? PropertyString(DeviceInformation item, string key) =>
        PropertyValue(item, key)?.ToString();

    private static bool IsOptionalPropertyFailure(Exception exception) =>
        exception is not OperationCanceledException &&
        exception is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException;
}
