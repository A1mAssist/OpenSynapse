#if DEBUG
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal static async Task VerifySnapTapRecoveryAsync()
    {
        foreach (ushort productId in new ushort[] { 0x02A6, 0x02A7, 0x02B0, 0x02CF })
        {
            var legacy = productId is 0x02A6 or 0x02A7;
            var failSnapTap = true;
            var failKeys = false;
            var wrongReadback = false;
            var failReadback = false;
            var pendingReadback = false;
            var snapReads = 0;
            var writes = 0;
            var saves = 0;
            byte profileId = 2;
            byte[] payload = [2, 1, 0, 31, 33, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
            var transport = new KeyboardAutoApplyQaTransport(request =>
            {
                var response = request.ToArray();
                response[1] = 2;
                if (request[7] == 5 && request[8] == 0x88)
                {
                    // Slot 1 contains the selected preset's GUID, not a separate editable preset.
                    response[13] = RazerOnboardProfileProtocol.ProfileNameStructureLength;
                    response[14] = request[9] == 1 ? profileId : request[9];
                }
                else if (request[7] == 5 && request[8] == 0x81)
                    new byte[] { 4, 1, 2, 3, 4 }.CopyTo(response, 9);
                else if (request[8] is 0xA1 or 0xA7)
                {
                    Require(request[9] == profileId || request[9] == 1, "Snap Tap read the wrong preset.");
                    Require(request[8] == (legacy ? 0xA1 : 0xA7), "Snap Tap used the wrong device protocol.");
                    snapReads++;
                    var mismatch = pendingReadback && wrongReadback;
                    var timeout = pendingReadback && failReadback;
                    if (pendingReadback) pendingReadback = wrongReadback = failReadback = false;
                    if (failSnapTap || timeout) throw new RazerDeviceTimeoutException("QA Snap Tap busy");
                    if (legacy)
                    {
                        response[10] = payload[2];
                        response[11] = payload[3];
                        response[12] = payload[4];
                    }
                    else payload.CopyTo(response, 9);
                    response[9] = request[9];
                    if (mismatch) response[legacy ? 10 : 11] ^= 1;
                }
                else if (request[8] is 0x21 or 0x27)
                {
                    Require(request[8] == (legacy ? 0x21 : 0x27), "Snap Tap write changed device protocol.");
                    Require(request[9] == profileId, "Snap Tap rewrote the synchronized copy or a different preset.");
                    writes++;
                    pendingReadback = true;
                    if (legacy)
                    {
                        payload = new byte[15];
                        payload[0] = request[9];
                        payload[1] = request[11] == 0 ? (byte)0 : (byte)1;
                        payload[2] = request[10];
                        payload[3] = request[11];
                        payload[4] = request[12];
                    }
                    else payload = request[9..24];
                }
                else if (request[8] is 0x99 or 0x9A)
                {
                    if (failKeys) throw new RazerDeviceTimeoutException("QA per-key busy");
                }
                response[89] = RazerFeatureReport.CalculateCrc(response);
                return response;
            });
            var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
            var connection = SnapTapQaConnection(productId);
            var profile = new ProfileDefinition();
            await using var vm = new RazerHidDeviceViewModel(service, connection,
                getActiveProfile: () => profile,
                saveProfileAsync: _ => { saves++; return Task.FromResult(true); });
            vm._analogKeyVisualLoaded = true;
            await vm.LoadAnalogKeyAsync();
            Require(vm._analogKeyLayoutLoaded && vm.AnalogSnapTapVisibility == Visibility.Visible &&
                !vm.CanApplyAnalogSnapTap && vm.CanReadAnalogSnapTap && snapReads == 1,
                "First failure hid Snap Tap or left writes enabled.");
            Require(vm.AnalogSnapTapStatusText != AppStrings.Text("SnapTapReading"), "Read error is missing.");
            failSnapTap = false;
            await vm.LoadAnalogKeyAsync();
            Require(vm.CanApplyAnalogSnapTap && snapReads == 2 && vm.AnalogSnapTapPairs.Count == 1,
                "Cached layout prevented a Snap Tap retry.");
            Require(vm.AnalogSnapTapPairLimit == (legacy ? 1 : 4) && vm.CanAddAnalogSnapTapPair == !legacy,
                "Snap Tap pair controls ignored the selected device protocol.");
            Require(vm.AnalogSnapTapPairHelp.Contains(legacy ? "1" : "4"), "Snap Tap help has the wrong pair limit.");
            if (legacy)
            {
                vm.AddAnalogSnapTapPair();
                Require(vm.AnalogSnapTapPairs.Count == 1, "A single-pair device accepted another pair.");
            }

            vm._analogKeyLayoutLoaded = false;
            vm._analogSnapTapAvailable = false;
            failKeys = true;
            await vm.LoadAnalogKeyAsync();
            Require(vm.CanApplyAnalogSnapTap && snapReads == 3, "Per-key failure blocked Snap Tap.");
            profileId = 3;
            await vm.LoadAnalogKeyAsync();
            Require(snapReads == 4, "Switching onboard profiles kept stale Snap Tap state.");
            failSnapTap = true;
            await vm.LoadAnalogSnapTapAsync();
            Require(vm.AnalogSnapTapVisibility == Visibility.Visible && !vm.CanApplyAnalogSnapTap,
                "Refresh failure hid the setting or left stale writes enabled.");
            failSnapTap = false;
            await vm.LoadAnalogSnapTapAsync();
            Require(vm.CanApplyAnalogSnapTap, "Explicit refresh did not recover.");

            wrongReadback = true;
            vm.AnalogSnapTapEnabled = true;
            await vm.ApplyAnalogSnapTapAsync();
            Require(writes == 2 && payload[2] == 0 && saves == 0 && vm.HasError && !vm.AnalogSnapTapEnabled,
                "Mismatched readback was saved or not rolled back.");
            Require(vm.CanEditAnalogKey && vm.AnalogKeyVisibility == Visibility.Visible,
                "Snap Tap write failure disabled unrelated analog settings.");
            wrongReadback = false;
            vm.AnalogSnapTapEnabled = true;
            await vm.ApplyAnalogSnapTapAsync();
            Require(writes == 3 && saves == 1 && !vm.HasError, "Write retry did not recover.");
            failReadback = true;
            vm.AnalogSnapTapEnabled = false;
            await vm.ApplyAnalogSnapTapAsync();
            Require(writes == 5 && saves == 1 && payload[2] == 1 && vm.HasError && vm.AnalogSnapTapEnabled,
                "Failed write readback was reported as success or did not restore the previous setting.");
            failReadback = false;
            await vm.LoadAnalogSnapTapAsync();
            profileId = 4;
            vm.AnalogSnapTapEnabled = false;
            await vm.ApplyAnalogSnapTapAsync();
            Require(writes == 5 && saves == 1, "A stale draft reached another onboard profile.");
            vm.HandleOptionalFailure(new InvalidDataException("QA truncated"), RazerHidBackendCapability.AnalogKeyRead);
            Require(vm.CanReadAnalogSnapTap, "Malformed optional read permanently removed a capability.");
            vm.RemoveAnalogSnapTapPair(vm.AnalogSnapTapPairs[0]);
            await vm.ApplyAnalogSnapTapAsync();
            Require(!vm.HasError && !vm.AnalogSnapTapEnabled && vm.AnalogSnapTapPairs.Count == 0 &&
                payload[1] == 0 && payload[2] == 0, "Removing the final Snap Tap pair did not clear it.");
            var unavailableZones = new HashSet<RazerHidLedZone>();
            foreach (var failure in new Exception[] { new InvalidDataException("QA truncated"),
                new NotSupportedException("QA rejected", new RazerCommandRejectedException("0x03")),
                new RazerDeviceTimeoutException("QA busy"), new IOException("QA disconnected") })
            {
                await vm.ReadZoneAsync(RazerHidLedZone.Backlight, unavailableZones,
                    () => Task.FromException(failure));
                Require(unavailableZones.Count == 0 && !vm.RequiresRescan,
                    "A transient lighting read removed the zone or paused the device.");
            }
            var recovered = false;
            await vm.ReadZoneAsync(RazerHidLedZone.Backlight, unavailableZones,
                () => { recovered = true; return Task.CompletedTask; });
            Require(recovered, "Lighting read did not retry after failure.");
            await vm.ReadZoneAsync(RazerHidLedZone.Backlight, unavailableZones,
                () => Task.FromException(new NotSupportedException("QA unsupported")));
            Require(unavailableZones.Contains(RazerHidLedZone.Backlight), "Unsupported lighting read was not disabled.");
        }

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }

    internal static async Task<RazerHidDeviceViewModel> CreateSnapTapRecoveryPreviewAsync()
    {
        var first = true;
        var transport = new KeyboardAutoApplyQaTransport(request =>
        {
            if (request[8] == 0xA1 && first)
            {
                first = false;
                throw new RazerDeviceTimeoutException("QA busy");
            }
            var response = request.ToArray();
            response[1] = 2;
            response[9] = 1;
            if (request[8] == 0xA1)
            {
                byte[] data = [1, 0, 31, 33];
                data.CopyTo(response, 9);
            }
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return response;
        });
        var vm = new RazerHidDeviceViewModel(new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport),
            SnapTapQaConnection(0x02A7));
        vm.InitializeAnalogKeyLayout();
        await vm.LoadAnalogSnapTapAsync();
        return vm;
    }

    private static RazerHidDeviceConnection SnapTapQaConnection(ushort productId) =>
        new(RazerHidDeviceCatalog.BuiltIn.Find(0x1532, productId)!, $"qa-snap-{productId}", $"qa-snap-{productId}",
            RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>
            {
                RazerHidBackendCapability.AnalogKeyRead, RazerHidBackendCapability.AnalogKeyWrite,
                RazerHidBackendCapability.OnboardProfileRead,
            }, new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
}
#endif
