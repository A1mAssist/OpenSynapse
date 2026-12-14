using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

internal static class RazerHidConnectionText
{
    internal static string Error(RazerHidDeviceConnection connection)
    {
        if (connection.IsReady || connection.EndpointState == RazerHidEndpointState.PairedButDisconnected)
            return string.Empty;
        var restartPending = RazerDriverRestartState.IsPending(connection.Definition.ProductId);
        if (!restartPending && connection.EndpointState == RazerHidEndpointState.RecognizedButUnresolved &&
            RazerEndpointContentionException.IsLightingConflict(connection.Error))
            return AppStrings.Text("RazerHidLightingContention");
        return AppStrings.Text(ErrorKey(connection.EndpointState, restartPending));
    }

    internal static string ErrorKey(RazerHidEndpointState state, bool restartPending) =>
        restartPending || state == RazerHidEndpointState.RestartRequired ? "RazerHidDriverRestartPending" :
        state == RazerHidEndpointState.BusyOrUnavailable ? "RazerHidControlAccessFailed" :
        "RazerHidControlUnresolved";
}
