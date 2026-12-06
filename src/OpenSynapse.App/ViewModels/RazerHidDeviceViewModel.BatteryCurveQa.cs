#if DEBUG
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    internal static async Task VerifyBatteryCurveAsync()
    {
        byte hardware = 2;
        var writes = 0;
        var saveSucceeds = true;
        var transport = new KeyboardAutoApplyQaTransport(request =>
        {
            Require(request[7] == 7 && request[8] == 0x14, "Battery type attempted an unverified read.");
            hardware = request[9];
            writes++;
            var response = request.ToArray();
            response[1] = 2;
            response[89] = RazerFeatureReport.CalculateCrc(response);
            return response;
        });
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(0x1532, 0x00B8)!;
        var connection = new RazerHidDeviceConnection(definition, "qa-battery", "qa-battery",
            RazerHidEndpointState.Resolved, new HashSet<RazerHidBackendCapability>
            { RazerHidBackendCapability.BatteryDischargeCurveWrite },
            new Dictionary<RazerHidLedZone, RazerHidLightingZoneCapabilities>(), null);
        var service = new RazerHidDeviceService(RazerHidDeviceCatalog.BuiltIn, transport);
        var profile = new ProfileDefinition();
        var document = ProfileDocument.CreateDefault();
        await using var mouse = new RazerHidDeviceViewModel(service, connection,
            getActiveProfile: () => profile, getProfileDocument: () => document,
            saveProfileAsync: _ => Task.FromResult(saveSucceeds));
        Require(mouse.SelectedBatteryCurveIndex == -1 && mouse.PrepareBatteryChemistryAutoApply(default) is null &&
            mouse.BatteryCurveReadVisibility == Visibility.Collapsed, "An unknown battery type was presented as known.");
        mouse.SelectedBatteryCurveIndex = 0;
        var apply = mouse.PrepareBatteryChemistryAutoApply(default);
        Require(apply is not null && await apply() is null && hardware == 0 && writes == 1,
            "First selection could not apply without a readback.");
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        Require(profile.Devices[key].Viper.BatteryChemistry == 0 && mouse._basicState is null &&
            mouse.PrepareBatteryChemistryAutoApply(default) is null, "Selection was not saved or fabricated a readback.");
        await using (var reopened = new RazerHidDeviceViewModel(service, connection, getActiveProfile: () => profile))
            Require(reopened.SelectedBatteryCurveIndex == 0 && reopened.PrepareBatteryChemistryAutoApply(default) is null,
                "Reopening lost the saved battery type or submitted it again.");
        mouse.SelectedBatteryCurveIndex = 1;
        apply = mouse.PrepareBatteryChemistryAutoApply(default)!;
        saveSucceeds = false;
        Require(await apply() is not null && hardware == 0 && writes == 3 &&
            mouse.SelectedBatteryCurveIndex == 0 && profile.Devices[key].Viper.BatteryChemistry == 0,
            "Save failure did not restore the previous profile, selection and hardware setting.");
        saveSucceeds = true;
        Require(await apply() is null && hardware == 1 && writes == 4 &&
            profile.Devices[key].Viper.BatteryChemistry == 1 && mouse.PrepareBatteryChemistryAutoApply(default) is null,
            "Retry lost the captured selection or saved confirmation.");
        profile = new ProfileDefinition();
        mouse.SelectedBatteryCurveIndex = 2;
        saveSucceeds = false;
        Require(await mouse.PrepareBatteryChemistryAutoApply(default)!() is not null && writes == 5 && hardware == 2 &&
            mouse.SelectedBatteryCurveIndex == -1 && profile.Devices[key].Viper.BatteryChemistry is null &&
            mouse.ErrorText == AppStrings.Text("RazerHidSettingProfileSaveRollbackFailed"),
            "An unknown previous value was guessed during rollback.");

        static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
#endif
