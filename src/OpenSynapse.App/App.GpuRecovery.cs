namespace OpenSynapse.App;

public partial class App
{
    internal void NotifyGpuRecovery(string message) =>
        ShowNotification(AppStrings.Text("GpuRecoveryTitle"), message, "gpu-recovery");
}
