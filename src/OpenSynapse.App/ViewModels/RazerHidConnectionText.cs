using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

internal static class RazerHidConnectionText
{
    internal static string Error(RazerHidDeviceConnection connection) => connection.IsReady ||
        connection.EndpointState == RazerHidEndpointState.PairedButDisconnected
        ? string.Empty
        : AppStrings.Text(ErrorKey(connection.EndpointState,
            RazerDriverRestartState.IsPending(connection.Definition.ProductId)));

    internal static string ErrorKey(RazerHidEndpointState state, bool restartPending) =>
        restartPending || state == RazerHidEndpointState.RestartRequired ? "RazerHidDriverRestartPending" :
        state == RazerHidEndpointState.BusyOrUnavailable ? "RazerHidControlAccessFailed" :
        "RazerHidControlUnresolved";
}
