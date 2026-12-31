#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    internal static async Task RunAsync()
    {
        VerifyFeatureFrames();
        VerifyFeatureTransportWireData();
        await VerifyFeatureEndpointLifetimeAsync();
        VerifyFamilyContracts();
        await VerifyReadProbeAdmissionAsync();
        VerifyStandardHidCommands();
        VerifyMappingWireData();
        await VerifyProtocol40WireDataAsync();
        VerifyProtocol25WireData();
        VerifyGipDialectData();
        await VerifyOnboardMacroWireDataAsync();
        VerifyBle30WireData();
        VerifyAudioBleWireData();
        VerifyHeadsetWireData();
        VerifyLeviathanWireData();
        VerifyMixerWireData();
        VerifyAudioFeatureWireData();
        VerifyMxicWireData();
        await VerifyDuplexSessionAsync();
        VerifyMakoXWireData();
        VerifyKrakenWireData();
        VerifyVideoWireData();
        VerifyBlackSharkWireData();
        VerifyLaylaWireData();
        VerifyKrystalWireData();
        VerifyWristRestWireData();
        VerifyGamepadWireData();
        VerifyPairingWireData();
        VerifyHapticsWireData();
        VerifyOledWireData();
        VerifyAnalogWireData();
        VerifyMouseExtrasWireData();
        VerifyMiscWireData();
        VerifyViperWireData();
        await VerifyWirelessWakeAsync();
        VerifyLegacyMouseWireData();
        VerifyKeyboardWireData();
        VerifyP2WireData();
        VerifyArgbWireData();
        VerifyMatrixWireData();
        VerifyChromaWireData();
        VerifyBladeThermalWireData();
        VerifyThermalAccessoryWireData();
        VerifyAccessoryWireData();
        VerifyBladeWireData();
        VerifyScalarDpi();
        VerifyIndexedDpi();
        VerifyPollingWireData();
    }

    private static void VerifyPollingWireData()
    {
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var stock = catalog.Find(0x1532, 0x00DF)!;
        var accelerated = RazerMousePollingPolicy.ForConnection(stock, 0x00B3);
        Check(!RazerHidMouseProtocol.PrefersHighRate(stock) && stock.PollingRates.SequenceEqual([125, 500, 1000]) &&
            RazerHidMouseProtocol.PrefersHighRate(accelerated) && accelerated.PollingRates.SequenceEqual([125, 500, 1000, 2000, 4000, 8000]) &&
            Convert.ToHexString(RazerHidMouseProtocol.GetPollingRate(accelerated, 4).Report, 6, 5) == "0200C00100" &&
            Convert.ToHexString(RazerHidMouseProtocol.SetPollingRate(accelerated, 4000, 4).Single().Report, 6, 5) == "0200400102",
            "stock vs accelerated SE endpoint and fixed high-rate profile");
        Check(ReferenceEquals(RazerMousePollingPolicy.ForConnection(stock, 0x00A4, "VID_1532&PID_00DF"), stock) &&
            RazerMousePollingPolicy.ForConnection(accelerated, 0x00CF).PollingRates.SequenceEqual(stock.PollingRates) &&
            RazerMousePollingPolicy.ForConnection(stock.WithPollingRates([500, 1000, 2000, 4000]), 0x00F1).PollingRates.Max() == 4000 &&
            RazerMousePollingPolicy.ForConnection(catalog.Find(0x1532, 0x00A2)!, 0x00B3).PollingRates.Count == 0,
            "endpoint priority, ordinary receiver, declared ceiling and read-only mouse");
        var legacy = catalog.Find(0x1532, 0x00A6)!.WithPollingRates([100, 125, 200, 250, 333, 500, 1000]);
        var high = catalog.Find(0x1532, 0x00C5)!.WithPollingRates([125, 250, 500, 1000, 2000, 4000, 8000]);
        Verify(legacy, false, [(1, 1000), (2, 500), (3, 333), (4, 250), (5, 200), (8, 125), (10, 100)]);
        Verify(high, true, [(1, 8000), (2, 4000), (4, 2000), (8, 1000), (16, 500), (32, 250), (64, 125)]);

        static void Verify(RazerHidDeviceDefinition device, bool isHigh, (byte Code, int Hz)[] vectors)
        {
            var index = RazerFeatureReport.ArgumentsOffset + (isHigh ? 1 : 0);
            var response = new byte[RazerFeatureReport.Length];
            response[1] = 2;
            response[6] = 1;
            foreach (var (code, hz) in vectors)
            {
                response[index] = code;
                response[89] = RazerFeatureReport.CalculateCrc(response);
                Check(RazerHidMouseProtocol.ParsePollingRate(response, isHigh) == hz &&
                    RazerHidMouseProtocol.SetPollingRate(device, hz, useHighRate: isHigh).All(frame => frame.Report[index] == code),
                    $"polling wire data {isHigh}/{hz}");
            }
            response[index] = 0;
            response[89] = RazerFeatureReport.CalculateCrc(response);
            try { RazerHidMouseProtocol.ParsePollingRate(response, isHigh); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unknown polling code accepted");
        }
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
#endif
