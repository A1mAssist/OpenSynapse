using System.Collections.Frozen;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerChromaStandardService
{
    // Both product bundles define the class-0x0F effect table and the class-0x03
    // per-region brightness pair; neither calls the shared class-0x10 table.
    private static readonly FrozenSet<ushort> PerLedLegacyProducts =
        new ushort[] { 0x0F45, 0x0F6D }.ToFrozenSet();

    // Basilisk V4 HyperSpeed (00EB wired, 00EA wireless receiver) uses
    // rzDevice25's 0F:84/0F:04 brightness pair and rejects the shared
    // 10:85 path with an empty payload.
    private static readonly FrozenSet<ushort> DirectLegacyBrightnessProducts =
        new ushort[] { 0x00EA, 0x00EB, 0x0F2C, 0x0F2E,
            0x00CF, 0x00F1, 0x0F19, 0x0F12, 0x0F27, 0x0F28, 0x0F36, 0x0F59, 0x0F5A,
            0x0F64, 0x0F6A, 0x02DA }.ToFrozenSet();

    // These products use rzIoT network endpoints, never HID91 admission.
    private static readonly FrozenSet<ushort> IotProducts =
        new ushort[] { 0x030C, 0x030D, 0x030E, 0x030F, 0x0310, 0x0316, 0x0317 }.ToFrozenSet();

    internal static bool IsIotProduct(ushort productId) => IotProducts.Contains(productId);

    // GlitterWireless inherits rzDevice25's 0F:84/0F:04 and 0F:82/0F:02 pairs.
    internal static bool IsWirelessArgbProduct(ushort productId) => productId is 0x0F2C or 0x0F2E;

    internal static RazerChromaChannel ChannelFor(ushort productId) => productId switch
    {
        0x0F35 => RazerChromaChannel.None,
        0x0F51 => RazerChromaChannel.LedMatrix,
        _ when PerLedLegacyProducts.Contains(productId) => RazerChromaChannel.LegacyPerLed,
        _ when DirectLegacyBrightnessProducts.Contains(productId) => RazerChromaChannel.LegacyBrightness,
        _ => RazerChromaChannel.Standard,
    };

    internal static IReadOnlyList<RazerChromaDeviceConnection> SelectConnections(
        IEnumerable<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces) =>
        interfaces
            .Where(item => !IsIotProduct(item.ProductId) && item.ProductId != 0x030A)
            // The cooling pad owns its 0F:8x lighting card; standard 10:8x reads
            // are rejected with status 0x05, so a second Chroma row only errors.
            .Where(item => item.ProductId != RazerCoolingPadProtocol.ProductId)
            .Where(item => item.ProductId == 0x0F35
                ? RazerThermalAccessoryService.IsElsaInterface(item)
                : item.FeatureReportByteLength == RazerFeatureReport.Length)
            // Curated class-0x10 devices keep their names. The manifest is the
            // fallback only for devices with no native definition: a native
            // definition without lighting builders (Viper V2 Pro) is not a light.
            .Where(item => Products.ContainsKey(item.ProductId) ||
                (ChromaDeviceCatalog.Resolve(item.ProductId) is not null &&
                 RazerHidDeviceCatalog.BuiltIn.Find(0x1532, item.ProductId) is null))
            // A native definition only owns the lighting when it can actually write it.
            // Catalog clones that keep DPI/polling and drop the lighting builders (Basilisk
            // V4 family and friends) used to vanish from both stacks: the native page had
            // nothing to write and this generic class-0x10 path skipped them for merely
            // having a definition.
            .Where(item => RazerRaptorScarlettService.IsSupported(item.ProductId) ||
                !NativeDefinitionOwnsLighting(item.ProductId))
            // A device with its own native page owns its card; Chroma never adds a second one.
            .Where(item => RazerRaptorScarlettService.IsSupported(item.ProductId) ||
                RazerDeviceRegistry.BuiltIn.Find(0x1532, item.ProductId) is null)
            .Where(item => !RazerHeadsetAudioService.IsKnown(item.ProductId))
            .Where(item => !RazerKeyboardService.IsSupported(item.ProductId))
            .GroupBy(item => item.PhysicalDeviceKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(item => item.Access == DeviceAccessState.Available)
                .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
                .First())
            .OrderBy(item => item.ProductId)
            .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
            .Select(item => Products.TryGetValue(item.ProductId, out var curated)
                ? new RazerChromaDeviceConnection(
                    item.DevicePath, item.ProductId, curated.Name, curated.Category,
                    ChannelFor(item.ProductId), item.PhysicalDeviceKey)
                : new RazerChromaDeviceConnection(
                    item.DevicePath,
                    item.ProductId,
                    string.IsNullOrWhiteSpace(item.ProductName)
                        ? $"Razer Chroma 0x{item.ProductId:X4}"
                        : item.ProductName,
                    CategoryFor(ChromaDeviceCatalog.Resolve(item.ProductId)!.Value),
                    ChannelFor(item.ProductId),
                    item.PhysicalDeviceKey))
            .ToArray();

    internal static bool NativeDefinitionOwnsLighting(ushort productId)
    {
        if (RazerHidDeviceCatalog.BuiltIn.Find(0x1532, productId) is not { } definition)
        {
            return false;
        }

        return RazerHidDeviceService.GetLightingZoneCapabilities(definition).Values.Any(zone =>
            zone.LightingEffects.Count > 0 ||
            zone.CanWriteBrightness ||
            zone.CanWriteColor ||
            zone.CanWriteEffect ||
            zone.CanWriteState);
    }

    private static DeviceCategory CategoryFor(ChromaDeviceKind kind) => kind switch
    {
        ChromaDeviceKind.Keyboard => DeviceCategory.Keyboard,
        ChromaDeviceKind.Mouse => DeviceCategory.Mouse,
        ChromaDeviceKind.Headset => DeviceCategory.Headset,
        ChromaDeviceKind.Mousepad => DeviceCategory.MouseMat,
        ChromaDeviceKind.Keypad => DeviceCategory.Gamepad,
        _ => DeviceCategory.Accessory,
    };
}
