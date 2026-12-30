using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Blade panel and SKU reports from rzDevice25 module 94735. The JS defines
/// P=[2,13,9] "Set VGA Configure Setting", L=[2,13,137] "Get VGA Configure Setting",
/// b=[2,13,138] "Get VGA Hardware Information", x=[2,13,139] "Get Synapse UI Setting",
/// H=[1,13,142] "Get Mini LED Panel Resolution", K=[1,13,14] "Set Mini LED Panel Resolution",
/// and Y=[1,13,143] "Get SKU hardware configuration".
/// </summary>
public static class BladePanelConfigProtocol
{
    private static readonly OpenSynapse.Core.DevicePacks.HidFeatureCommand
        Resolution = BladeWire.Command(CapabilityIds.NativeDisplayModeGet),
        SetResolution = BladeWire.Command(CapabilityIds.NativeDisplayModeSet),
        Configure = BladeWire.Command(CapabilityIds.DisplayMuxGet),
        SetConfigure = BladeWire.Command(CapabilityIds.DisplayMuxSet),
        Hardware = BladeWire.Command(CapabilityIds.DisplayMuxCapabilitiesGet),
        Sku = BladeWire.Command(CapabilityIds.SkuHardwareConfigurationGet);
    public static readonly byte TransactionId = BladeWire.Transaction, CommandClass = Resolution.Class,
        MiniLedPanelResolutionDataSize = Resolution.Size, GetMiniLedPanelResolutionCommandId = Resolution.Id,
        SetMiniLedPanelResolutionCommandId = SetResolution.Id, VgaConfigureDataSize = Configure.Size,
        GetVgaConfigureCommandId = Configure.Id, SetVgaConfigureCommandId = SetConfigure.Id,
        VgaHardwareDataSize = Hardware.Size, GetVgaHardwareCommandId = Hardware.Id,
        SynapseUiDataSize = BladeWire.PanelUi.Size, GetSynapseUiCommandId = BladeWire.PanelUi.Id,
        SkuHardwareDataSize = Sku.Size, GetSkuHardwareCommandId = Sku.Id;

    public static byte[] CreateGetMiniLedPanelResolutionRequest() =>
        RazerFeatureReport.CreateRequest(TransactionId, Resolution);

    public static byte[] CreateSetMiniLedPanelResolutionRequest(BladeNativeDisplayMode resolution)
    {
        if (!Enum.IsDefined(resolution))
        {
            throw new ArgumentOutOfRangeException(nameof(resolution));
        }

        return RazerFeatureReport.CreateRequest(TransactionId, SetResolution, [(byte)resolution]);
    }

    public static BladeNativeDisplayMode ParseMiniLedPanelResolution(ReadOnlySpan<byte> response)
    {
        var request = CreateGetMiniLedPanelResolutionRequest();
        Validate(response, request, MiniLedPanelResolutionDataSize, "Blade Mini LED panel resolution");

        var raw = response[RazerFeatureReport.ArgumentsOffset];
        return raw switch
        {
            0x00 => BladeNativeDisplayMode.Uhd,
            0x01 => BladeNativeDisplayMode.Fhd,
            _ => throw new InvalidOperationException(
                $"Blade returned an unknown Mini LED panel resolution: 0x{raw:X2}."),
        };
    }

    public static byte[] CreateGetVgaConfigureSettingRequest() =>
        RazerFeatureReport.CreateRequest(TransactionId, Configure, BladeWire.DisplayPayload());

    /// <summary>
    /// JS: <c>e[0]=0,e[1]=n</c>. Module 13546 names the second byte
    /// <c>vgaConfigureValue</c> but defines no enum, so it is exposed unchanged.
    /// </summary>
    public static byte[] CreateSetVgaConfigureSettingRequest(byte value) =>
        RazerFeatureReport.CreateRequest(TransactionId, SetConfigure, BladeWire.DisplayPayload(value));

    public static BladeVgaConfigureSetting ParseVgaConfigureSetting(ReadOnlySpan<byte> response)
    {
        var request = CreateGetVgaConfigureSettingRequest();
        Validate(response, request, VgaConfigureDataSize, "Blade VGA configure setting");

        var offset = RazerFeatureReport.ArgumentsOffset;
        return new BladeVgaConfigureSetting(response[offset + 1 - BladeWire.Value], response[offset + BladeWire.Value]);
    }

    public static byte[] CreateGetVgaHardwareInformationRequest() =>
        RazerFeatureReport.CreateRequest(TransactionId, Hardware, BladeWire.DisplayPayload());

    public static BladeVgaHardwareInformation ParseVgaHardwareInformation(ReadOnlySpan<byte> response)
    {
        var request = CreateGetVgaHardwareInformationRequest();
        Validate(response, request, VgaHardwareDataSize, "Blade VGA hardware information");

        var offset = RazerFeatureReport.ArgumentsOffset;
        var raw = response[offset + BladeWire.Value];
        return new BladeVgaHardwareInformation(
            raw,
            (raw & BladeWire.Vga[0]) != 0,
            (raw & BladeWire.Vga[1]) != 0,
            (raw & BladeWire.Vga[2]) != 0,
            (raw & BladeWire.Vga[3]) != 0);
    }

    public static byte[] CreateGetSynapseUiSettingRequest() =>
        RazerFeatureReport.CreateRequest(TransactionId, BladeWire.PanelUi, BladeWire.DisplayPayload());

    public static BladeSynapseUiSetting ParseSynapseUiSetting(ReadOnlySpan<byte> response)
    {
        var request = CreateGetSynapseUiSettingRequest();
        Validate(response, request, SynapseUiDataSize, "Blade Synapse UI setting");

        var offset = RazerFeatureReport.ArgumentsOffset;
        var raw = response[offset + BladeWire.Value];
        return new BladeSynapseUiSetting(response[offset + 1 - BladeWire.Value], raw, (byte)(raw & BladeWire.UiMask));
    }

    public static byte[] CreateGetSkuHardwareConfigurationRequest() =>
        RazerFeatureReport.CreateRequest(TransactionId, Sku);

    public static BladeSkuHardwareConfiguration ParseSkuHardwareConfiguration(
        ReadOnlySpan<byte> response)
    {
        var request = CreateGetSkuHardwareConfigurationRequest();
        Validate(response, request, SkuHardwareDataSize, "Blade SKU hardware configuration");

        var raw = response[RazerFeatureReport.ArgumentsOffset];
        return new BladeSkuHardwareConfiguration(
            (raw & BladeWire.Sku[0]) != 0,
            (raw & BladeWire.Sku[1]) != 0,
            (raw & BladeWire.Sku[2]) != 0,
            raw);
    }

    private static void Validate(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request,
        byte minimumArguments,
        string feature)
    {
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimumArguments))
        {
            throw new InvalidOperationException(
                $"{feature} returned an invalid or out-of-order feature report.");
        }
    }
}

public readonly record struct BladeVgaConfigureSetting(
    byte Total,
    byte Value);

public readonly record struct BladeVgaHardwareInformation(
    byte Raw,
    bool MicrosoftHybrid,
    bool DedicatedGpuOnly,
    bool DynamicDisplaySwitch,
    bool DedicatedIntegratedGpuOnly);

public readonly record struct BladeSynapseUiSetting(
    byte Total,
    byte Raw,
    byte SwitchInterface);
