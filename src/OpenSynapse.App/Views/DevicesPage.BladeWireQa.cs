#if DEBUG
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Displays;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private static void VerifyBladeWireData()
    {
        VerifyBladeLightingInput();
        Frame(BladeAdapterPowerProtocol.CreateGetRequest(), 0, "02078C");
        Check(BladeAdapterPowerProtocol.GetWatts(15) == 310 && BladeAdapterPowerProtocol.GetWatts(16) is null &&
            BladeAdapterPowerProtocol.GetWatts(17) == 280 && BladeAdapterPowerProtocol.GetWatts(20) is null, "adapter gaps");
        Frame(BladePowerSupplyProtocol.CreateGetExternalPowerStatusRequest(), 0, "0100B7");
        Frame(BladeMcuVersionProtocol.CreateGetRequest(), 0, "040087");
        Frame(BladeKeyboardLayoutProtocol.CreateGetLayoutSwitchRequest(), 31, "0102A4");
        Frame(BladePowerModeProtocol.CreateSetRequest(BladeMaxFanMode.Enabled, 0x81), 31, "01070F83");
        Frame(BladePowerModeProtocol.CreateSetOneTimeFullChargeRequest(false, 0xFF), 31, "01070FFB");
        Frame(BladePowerModeProtocol.CreateSetLocalDimmingRequest(true, 1), 31, "01070F09");
        Frame(BladePowerModeProtocol.CreateSetCpuPowerBoostRequest(false, 0xFF), 31, "01070FFE");
        Frame(BladeProduct710Protocol.CreateGetNativeDisplayModeRequest(), 31, "010D8E");
        Frame(BladeProduct710Protocol.CreateSetNativeDisplayModeRequest(BladeNativeDisplayMode.Fhd), 31, "010D0E01");
        Frame(BladeProduct710Protocol.CreateGetSkuHardwareConfigurationRequest(), 31, "010D8F");
        Frame(BladeDisplayMuxProtocol.CreateGetModeRequest(), 31, "020D89");
        Frame(BladeDisplayMuxProtocol.CreateSetModeRequest(BladeDisplayMuxMode.Dds), 31, "020D090002");
        Frame(BladeDisplayMuxProtocol.CreateGetCapabilitiesRequest(), 31, "020D8A");
        Frame(BladePanelConfigProtocol.CreateGetSynapseUiSettingRequest(), 31, "020D8B");
        Frame(BladeSynapsePolicyProtocol.CreateGetFnKeySwapRequest(), 0, "00078B");
        Frame(BladeSynapsePolicyProtocol.CreateSetFnKeyStateRequest(true, 1), 0, "0202060101");
        Frame(BladeSynapsePolicyProtocol.CreateSetTouchpadStatusRequest(true), 0, "030059000101");
        Frame(BladeSynapsePolicyProtocol.CreateSetGameModeRequest(true), 0, "04000801");
        Frame(BladeSynapsePolicyProtocol.CreateSetStartupAnimationRequest(false), 31, "020F180001");
        Frame(BladeSynapsePolicyProtocol.CreateSetAudioMuteStatusRequest(BladeAudioMuteTarget.Microphone, true, 12), 12, "031804000201");
        Frame(BladeSynapsePolicyProtocol.CreateSetLogoEffectRequest(BladeLogoMode.Breathing, 1), 0, "030302010402");
        Frame(BladeLogoProtocol.CreateSetModeRequest(BladeLogoMode.Breathing, 1), 255, "030302010402");
        Frame(BladeLogoProtocol.CreateGetPowerRequest(0), 255, "0303800004");
        Frame(BladeLighting2023Protocol.CreateGetVcLedRequest(), 3, "0303830026");
        Frame(BladeLighting2023Protocol.CreateSetVcLedRequest(true), 3, "030303012601");
        Frame(BladeLighting2023Protocol.CreateWaveRequest(), 3, "060F0201050402");
        var reply = BladeDisplayMuxProtocol.CreateGetModeRequest();
        reply[1] = 2;
        reply[10] = 2;
        reply[89] ^= 2;
        Check(BladeDisplayMuxProtocol.ParseMode(reply, BladeDisplayMuxProtocol.CreateGetModeRequest()) == BladeDisplayMuxMode.Dds,
            "Blade MUX stored value");
        reply[10] = 3;
        reply[89] ^= 1;
        try { BladeDisplayMuxProtocol.ParseMode(reply, BladeDisplayMuxProtocol.CreateGetModeRequest()); }
        catch (InvalidOperationException) { return; }
        throw new InvalidOperationException("Unknown Blade MUX mode accepted");

        static void Frame(byte[] report, byte transaction, string hex)
        {
            var expected = new byte[91];
            expected[2] = transaction;
            Convert.FromHexString(hex).CopyTo(expected, 6);
            for (int i = 3; i < 89; i++) expected[89] ^= expected[i];
            Check(report.SequenceEqual(expected), "Blade command " + hex);
        }
    }

    private static void VerifyBladeLightingInput()
    {
        Check(WindowsKeyboardLightingAdapter.IsBladeKeyboardDevice("HID#vid_1532&pid_02c6&mi_01") &&
            !WindowsKeyboardLightingAdapter.IsBladeKeyboardDevice("HID#vid_1532&pid_02c5") &&
            !WindowsKeyboardLightingAdapter.IsBladeKeyboardDevice("HID#vid_0001&pid_02c6"), "Blade raw input source");
        var keyboard = new WindowsKeyboardLightingAdapter();
        var translated = new List<QuickLightingKeyEvent>();
        var at = TimeSpan.FromSeconds(1);
        keyboard.TranslateRazerKeyReport([4, 212, 0, 10, 212, 3, 11, 211, 9], at, translated);
        keyboard.TranslateRazerKeyReport([3, 0], at, translated);
        keyboard.TranslateRazerKeyReport([4, 10], at, translated);
        keyboard.TranslateRazerKeyReport([4], at, translated);
        keyboard.TranslateRazerKeyReport([4, 10], at, translated);
        Check(translated.Select(key => key.Row).SequenceEqual(new[] { 5, 1, 3, 2, 4, 1 }) &&
            translated.All(key => key.Column == 15 && key.At == at), "Blade lighting press order, hold and release");
        keyboard.ObserveMappingInput(new(BladeMappingInputKind.RazerKey, 211, true));
        keyboard.ObserveMappingInput(new(BladeMappingInputKind.RazerKey, 211, false));
        translated.Clear();
        keyboard.DrainTo(translated);
        Check(translated is [{ Row: 4, Column: 15 }], "Blade mapped input shares the report positions");
        keyboard.DisposeAsync().GetAwaiter().GetResult();

        var mapping = new BladeRazerKeyReportDecoder();
        Check(mapping.Process([4, 10, 10]) is [{ Code: 10, IsDown: true }] && mapping.Process([4]).Count == 0 &&
            mapping.Process([4, 0]) is [{ Code: 10, IsDown: false }], "Blade mapping ignores an empty payload");
    }
}
#endif
