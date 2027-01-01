using OpenSynapse.Core.Sensors;

namespace OpenSynapse.App.ViewModels;

internal static class PowerSourcePresentation
{
    internal static string Format(PowerSourceKind source) => source switch
    {
        PowerSourceKind.FullPowerAdapter => AppStrings.Text("BladeLightingPowerPluggedIn"),
        PowerSourceKind.LowPowerAdapter => AppStrings.Text("BladeLightingPowerLowAdapter"),
        PowerSourceKind.Battery => AppStrings.Text("BladeLightingPowerBattery"),
        _ => "--",
    };
}
