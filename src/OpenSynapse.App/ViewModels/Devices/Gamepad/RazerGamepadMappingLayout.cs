namespace OpenSynapse.App.ViewModels;

internal sealed record RazerGamepadMappingInput(
    byte ButtonId, string Label, double X, double Y, double Width, double Height,
    double AnchorX, double AnchorY, bool LabelOnLeft, int LabelOrder);

internal sealed record RazerGamepadMappingOverlay(double X, double Y, double Width, double Height);

internal sealed record RazerGamepadMappingView(
    string LabelKey, IReadOnlyList<RazerGamepadMappingInput> Inputs,
    double Width = 372, double Height = 251, RazerGamepadMappingOverlay? Overlay = null)
{
    public bool AdditionalKeys => Overlay is not null;
}

internal static class RazerGamepadMappingLayouts
{
    // Native canvas dots become photo coordinates: x + 7.5 + 175 - 199, y + 2.5 - 44.5.
    private static RazerGamepadMappingInput Key(byte id, string label, double x, double y, bool left, int order) =>
        new(id, label, x - 17, Math.Max(0, y - 10), 34, 20, x, y, left, order);

    private static readonly IReadOnlyList<RazerGamepadMappingView> WolverineV3 =
        [new("M1–M6",
        [
            Key(16, "M1", 118.5, 11, true, 0), Key(17, "M2", 258.5, 11, false, 0),
            Key(18, "M3", 81.5, 142, true, 1), Key(19, "M4", 284.5, 142, false, 1),
            Key(20, "M5", 81.5, 192, true, 2), Key(21, "M6", 284.5, 192, false, 2),
        ], Overlay: new(61, -1.5, 245, 218))];
    private static readonly IReadOnlyList<RazerGamepadMappingView> WolverineV4 =
        [new("M1–M6 · Share",
        [
            Key(16, "M1", 111.5, 11, true, 0), Key(17, "M2", 258.5, 11, false, 0),
            Key(61, "Share", 183.5, 116, true, 1),
            Key(18, "M3", 81.5, 142, true, 2), Key(19, "M4", 284.5, 142, false, 1),
            Key(20, "M5", 81.5, 192, true, 3), Key(21, "M6", 284.5, 192, false, 2),
        ], Overlay: new(66, -0.5, 236, 219))];
    private static readonly IReadOnlyList<RazerGamepadMappingView> Raiju =
        [new("M1–M6",
        [
            Key(16, "M1", 108.5, 8, true, 0), Key(17, "M2", 264.5, 8, false, 0),
            Key(18, "M3", 80.5, 135, true, 1), Key(19, "M4", 290.5, 135, false, 1),
            Key(20, "M5", 80.5, 184, true, 2), Key(21, "M6", 290.5, 184, false, 2),
        ], Overlay: new(64, -7.5, 245, 218))];
    // The original Kitsune page has static artwork; readback inputs remain editable in the list.
    private static readonly IReadOnlyList<RazerGamepadMappingView> Kitsune =
        [new("RazerGamepadDiagramTop", [], 712, 540)];

    internal static IReadOnlyList<RazerGamepadMappingView> ForProduct(ushort productId) => productId switch
    {
        0x0A4C => WolverineV3, 0x0A74 => WolverineV4,
        0x1030 => Raiju, 0x1013 => Kitsune,
        // shortcut: unverified models keep their editable list until original artwork is verified.
        _ => [],
    };
}
