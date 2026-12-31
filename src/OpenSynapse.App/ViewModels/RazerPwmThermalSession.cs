using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

internal sealed record RazerPwmThermalSession(
    RazerChromaDeviceConnection Connection,
    RazerPwmThermalRuntime Runtime,
    string DeviceKey) : IAsyncDisposable
{
    public ValueTask DisposeAsync() => Runtime.DisposeAsync();
}
