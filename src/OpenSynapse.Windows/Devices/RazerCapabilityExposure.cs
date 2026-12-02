namespace OpenSynapse.Windows.Devices;

public static class RazerCapabilityExposure
{
    /// <summary>
    /// A declared capability stays exposed when its GET probe fails; an unknown
    /// device still needs a successful probe. Only audited bundles are listed.
    /// </summary>
    public static bool ShouldExpose(
        ushort productId,
        RazerHidBackendCapability capability,
        bool probeSucceeded)
    {
        if (probeSucceeded) return true;
        return capability switch
        {
            RazerHidBackendCapability.ProximitySensorRead or
                RazerHidBackendCapability.ProximitySensorWrite =>
                RazerProximitySensorProfiles.TryGet(productId, out _),
            RazerHidBackendCapability.DynamicSensitivityRead or
                RazerHidBackendCapability.DynamicSensitivityWrite =>
                // Pro Click Vertical ships shared commands without a product-level declaration.
                productId is not (0x00C7 or 0x00C8) &&
                RazerHidDeviceService.SupportsDynamicSensitivity(productId),
            _ => false,
        };
    }
}
