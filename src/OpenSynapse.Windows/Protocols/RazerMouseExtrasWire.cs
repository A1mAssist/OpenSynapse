using OpenSynapse.Core.DevicePacks;

namespace OpenSynapse.Windows.Protocols;

/// <summary>Trusted profile, acceleration and wheel operations over the existing feature transport.</summary>
internal static class RazerMouseExtrasWire
{
    internal static readonly PackJson Definition = TrustedHidData.Load("razer-mouse-extras").Object(
        "profiles", "sensitivity", "scroll", "hapticore", "profileName", "curve", "wheel", "layouts");
    internal static readonly HidCommandSet Profiles = new(Definition["profiles"]);
    internal static readonly HidCommandSet Sensitivity = new(Definition["sensitivity"]);
    internal static readonly HidCommandSet Scroll = new(Definition["scroll"]);
    internal static readonly HidCommandSet Hapticore = new(Definition["hapticore"]);

    private static readonly PackJson Layouts = Definition["layouts"].Object("single", "pair", "color", "name", "curve",
        "tick", "generator", "table", "point", "limits", "stages", "metadata");
    internal static readonly HidFieldLayout Single = new(Layouts["single"], 1);
    internal static readonly HidFieldLayout Pair = new(Layouts["pair"], 1, 1);
    internal static readonly HidFieldLayout Color = new(Layouts["color"], 1, 1, 1, 1);
    internal static readonly HidFieldLayout Name = new(Layouts["name"], 1, 2, 2);
    internal static readonly HidFieldLayout Curve = new(Layouts["curve"], 1, 1, 1, 1, 1);
    internal static readonly HidFieldLayout Tick = new(Layouts["tick"], 1, 1, 1, 1, 4, 4, 4, 4, 4);
    internal static readonly HidFieldLayout Generator = new(Layouts["generator"], 1, 1, 1, 1, 4, 4, 4, 4, 2, 2, 2);
    internal static readonly HidFieldLayout Table = new(Layouts["table"], 1, 1, 1, 2, 2);
    internal static readonly HidFieldLayout Point = new(Layouts["point"], 4, 4);
    internal static readonly HidFieldLayout Limits = new(Layouts["limits"], 2, 2, 2);
    internal static readonly HidFieldLayout Stages = new(Layouts["stages"], 1, 1, 1);
    internal static readonly HidFieldLayout Metadata = new(Layouts["metadata"], 1, 1, 1, 1, 1, 1, 1, 1, 1, 12, 12);
}
