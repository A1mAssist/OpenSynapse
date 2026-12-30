using System.Collections.Frozen;
using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Core.Devices;

/// <summary>Product traits that the protocol capability set cannot express.</summary>
public static class RazerDeviceTraits
{
    private static readonly PackJson Data = TrustedHidData.Load("razer-traits").Object("links", "models");
    private static readonly PackJson Links = Data["links"].Object("receiverIndicator", "replaceableBattery", "protocol25Mode");
    private static readonly PackJson Models = Data["models"].Object("extendedFirmware", "defaultDpiStep", "dpiSteps",
        "sharedLighting", "smartDimming", "liveDimming", "threeWayScroll", "noScrollControls", "profiledScroll", "noScrollLevels");

    // Link traits must not leak to siblings. Model traits use the canonical PID.
    private static readonly FrozenSet<ushort> ReplaceableBattery = Products(Links["replaceableBattery"]);
    internal static readonly FrozenSet<ushort> ReceiverIndicator = Products(Links["receiverIndicator"]),
        Protocol25Mode = Products(Links["protocol25Mode"]);
    internal static readonly FrozenSet<ushort> ExtendedFirmware = Products(Models["extendedFirmware"]),
        SharedLighting = Products(Models["sharedLighting"]), SmartDimming = Products(Models["smartDimming"]),
        LiveDimming = Products(Models["liveDimming"]), ThreeWayScroll = Products(Models["threeWayScroll"]),
        NoScrollControls = Products(Models["noScrollControls"]), ProfiledScroll = Products(Models["profiledScroll"]),
        NoScrollLevels = Products(Models["noScrollLevels"]);
    private static readonly int DefaultDpiStep = Models["defaultDpiStep"].Integer(1, ushort.MaxValue);
    private static readonly FrozenDictionary<ushort, int> DpiSteps = Models["dpiSteps"].Array(0, 256)
        .ToDictionary(row => row.Object("model", "step")["model"].HexId(), row => row["step"].Integer(1, ushort.MaxValue))
        .ToFrozenDictionary();

    private static FrozenSet<ushort> Products(PackJson ids) => ids.Array(0, 256).Select(id => id.HexId()).ToFrozenSet();

    internal static int DpiStep(ushort productId) => DpiSteps.GetValueOrDefault(RazerProductAliases.Canonical(productId), DefaultDpiStep);

    // AA/AAA-powered mice. Their charging report is absent or permanently "not charging".
    public static bool UsesReplaceableBattery(ushort productId) => ReplaceableBattery.Contains(productId);
}
