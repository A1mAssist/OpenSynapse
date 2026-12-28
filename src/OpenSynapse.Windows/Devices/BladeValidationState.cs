using System.Collections.Immutable;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed class BladeValidationState
{
    public BladeReadSupport? Support { get; private set; }
    public bool Rejected(string capability) => Support?.Rejected.Contains(capability) == true;
    public bool CpuTachometerUnsupported { get; private set; }
    public bool GpuTachometerUnsupported { get; private set; }
    public string? BrightnessPath { get; set; }
    public string? PerformancePath { get; set; }
    public string? BoostPath { get; set; }
    public string? ChargeLimitPath { get; set; }
    public string? AdapterPowerPath { get; set; }
    public string? PowerModePath { get; set; }
    public string? KeyboardEffectPath { get; set; }
    public string? LocalDimmingPath { get; set; }
    public string? LogoPath { get; set; }
    public string? StartupAnimationPath { get; set; }
    public string? NativeDisplayModePath { get; set; }

    public void Reset(DeviceDescriptor? device = null)
    {
        Support = device is null ? null : new(device, ImmutableHashSet.Create<string>(StringComparer.OrdinalIgnoreCase));
        CpuTachometerUnsupported = GpuTachometerUnsupported = false;
        BrightnessPath = null;
        PerformancePath = null;
        BoostPath = null;
        ChargeLimitPath = null;
        AdapterPowerPath = null;
        PowerModePath = null;
        KeyboardEffectPath = null;
        LocalDimmingPath = null;
        LogoPath = null;
        StartupAnimationPath = null;
        NativeDisplayModePath = null;
    }

    public void CollectErrors(IReadOnlyList<string> readings, List<string> errors)
    {
        if (readings.Count == 0) return;
        var support = Support!;
        var rejected = support.Rejected;
        foreach (var error in readings)
        {
            if (!BladeCapabilityErrors.TryGetUnsupportedCapability(error, out var capability, out var fanId))
            {
                errors.Add(error);
                continue;
            }

            if (fanId is not null)
            {
                CpuTachometerUnsupported |= fanId == BladeThermalProtocol.CpuFanId;
                GpuTachometerUnsupported |= fanId == BladeThermalProtocol.GpuFanId;
                if (!CpuTachometerUnsupported || !GpuTachometerUnsupported) continue;
            }

            // A matching unsupported reply revokes write admission as well as polling.
            rejected = rejected.Add(capability);
            switch (capability)
            {
                case CapabilityIds.KeyboardBrightnessGet: BrightnessPath = null; break;
                case CapabilityIds.KeyboardEffectGet: KeyboardEffectPath = null; break;
                case CapabilityIds.ThermalStateGet: PerformancePath = null; break;
                case CapabilityIds.ChargeLimitGet: ChargeLimitPath = null; break;
                case CapabilityIds.BoostGet: BoostPath = null; break;
                case CapabilityIds.PowerModeGet: PowerModePath = LocalDimmingPath = null; break;
                case CapabilityIds.AdapterPowerGet: AdapterPowerPath = null; break;
            }
        }
        if (rejected != support.Rejected) Support = support with { Rejected = rejected };
    }
}
