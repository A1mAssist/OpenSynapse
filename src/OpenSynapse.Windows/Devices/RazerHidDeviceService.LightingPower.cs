namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    /// <summary>Suppresses software frames during a temporary per-device lighting power override.</summary>
    public Func<string, bool>? LightingPowerSuspended { get; set; }
}
