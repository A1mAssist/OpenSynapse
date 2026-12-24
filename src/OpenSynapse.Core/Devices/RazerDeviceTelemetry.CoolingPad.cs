namespace OpenSynapse.Core.Devices;

public partial interface IRazerDeviceTelemetryReader
{
    /// <summary>
    /// Mirrors Synapse's hyperBoostSystem fan sync: tells the Blade EC which wired
    /// HyperBoost cooling pad is connected. The EC only releases HyperBoost's extra
    /// CPU/GPU power budget after that 00:58 list names the pad.
    /// </summary>
    ValueTask<bool> SetBladeCoolingPadConnectionAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        bool connected,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(false);
}
