using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Macros;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private readonly record struct Evidence(RazerHidDeviceDefinition Device, IEnumerable<RazerHidLightingZoneCapabilities> Zones);

    private static readonly HidCapabilityRules<Evidence, RazerHidBackendCapability> CapabilityRules =
        new(TrustedHidData.Load("razer-capabilities"), new()
        {
            ["rate-ladder"] = e => e.Device.PollingRates.Count > 0,
            ["laptop"] = e => e.Device.Category == DeviceCategory.Laptop,
            ["keyboard"] = e => e.Device.Category == DeviceCategory.Keyboard,
            ["static-mod-tap"] = e => e.Device.Category == DeviceCategory.Keyboard &&
                RazerKeyboardModTap.SupportsStaticHid(e.Device.ProductId),
            ["onboard-macros"] = e => RazerOnboardMacroDevices.Products.Contains(e.Device.ProductId),
            ["probe-scroll"] = e => RazerMouseFeatureCatalog.UsesProfiledScroll(e.Device.ProductId) ||
                RazerMouseFeatureCatalog.DeclaresNoScrollControls(e.Device.ProductId),
            ["matrix"] = e => e.Device.MatrixDimensions is not null,
            ["zone-BrightnessRead"] = e => e.Zones.Any(z => z.CanReadBrightness),
            ["zone-BrightnessWrite"] = e => e.Zones.Any(z => z.CanWriteBrightness),
            ["zone-LedStateRead"] = e => e.Zones.Any(z => z.CanReadState),
            ["zone-LedStateWrite"] = e => e.Zones.Any(z => z.CanWriteState),
            ["zone-LedEffectRead"] = e => e.Zones.Any(z => z.CanReadEffect),
            ["zone-LedEffectWrite"] = e => e.Zones.Any(z => z.CanWriteEffect),
            ["zone-LedColorWrite"] = e => e.Zones.Any(z => z.CanWriteColor),
            ["zone-LedBlinkingWrite"] = e => e.Zones.Any(z => z.CanWriteBlinking),
            ["zone-LightingEffectWrite"] = e => e.Zones.Any(z => z.LightingEffects.Count > 0),
        });

    internal static IReadOnlySet<RazerHidBackendCapability> GetCapabilities(RazerHidDeviceDefinition device) =>
        ResolveCapabilities(device, GetLightingZoneCapabilities(device).Values);

    private static IReadOnlySet<RazerHidBackendCapability> ResolveCapabilities(
        RazerHidDeviceDefinition device, IEnumerable<RazerHidLightingZoneCapabilities> zones) =>
        CapabilityRules.Resolve(new(device, zones), device.ProductId, device.HasSourceCapability,
            name => device.Transactions.ContainsKey(name) || device.CommandSequences.ContainsKey(name));
}
