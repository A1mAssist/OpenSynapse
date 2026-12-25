namespace OpenSynapse.Core.Profiles;

public sealed partial class CoolingPadProfileSettings
{
    public int? FanLowRpm { get; set; }
    public int? FanMidRpm { get; set; }
    public int? FanHighRpm { get; set; }
    public bool? SmartButtonCycleEnabled { get; set; }
}
