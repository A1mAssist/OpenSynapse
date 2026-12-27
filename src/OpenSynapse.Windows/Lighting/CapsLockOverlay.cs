using System.Collections.Concurrent;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Lighting;

internal sealed class CapsLockOverlay
{
    internal Func<string, RazerHidColor?>? ActiveColor { get; set; }
    private readonly ConcurrentDictionary<string, byte> _fnHeld = new(StringComparer.OrdinalIgnoreCase);

    // Firmware owns the entire shortcut legend, not just the Caps Lock pixel.
    internal bool FnHeld(string id) => _fnHeld.ContainsKey(id);
    internal bool SetFnHeld(string id, bool down) =>
        down ? _fnHeld.TryAdd(id, 0) : _fnHeld.TryRemove(id, out _);

    private RazerHidColor? Indicator(string id) => FnHeld(id) ? null : ActiveColor?.Invoke(id);

    internal static bool Supports(ushort pid)
    {
        pid = RazerProductAliases.Canonical(pid);
        var definition = StudioKeyboardCatalog.TryGet(pid, out var keyboard)
            ? keyboard : RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, pid);
        return definition is not null && Index(definition) >= 0;
    }

    internal static int Index(RazerHidDeviceConnection target) =>
        target.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite) ? Index(target.Definition) : -1;

    // Bundled Chroma manifests: keyCaps / Caps SVG position -> LedMatrix.DevicePos.
    // The TKL matrix artwork can be narrower than the actual HID row.
    private static int Index(RazerHidDeviceDefinition definition)
    {
        if (definition.MatrixDimensions is not { } size) return -1;
        return (RazerProductAliases.Canonical(definition.ProductId), size.Rows, size.Columns) switch
        {
            (0x02A6 or 0x02A7 or 0x02CF or 0x02D0, 6, 22) => 3 * 22 + 1,
            (0x02B0 or 0x02D1, 5, 15) => 2 * 15,
            (0x02B1, 6, 18) => 3 * 18,
            (0x02E4, 5, 16) => 2 * 16,
            (0x02E5 or 0x02E6, 6, 22) => 3 * 22,
            (0x02EA, 6, 18) => 3 * 18 + 1,
            _ => -1,
        };
    }

    internal void Apply(RazerHidDeviceConnection target, RazerHidColor[] frame, int brightness = 255)
    {
        if (Indicator(target.InstanceId) is not { } color) return;
        var index = Index(target);
        if ((uint)index < (uint)frame.Length)
            frame[index] = new((byte)(color.Red * brightness / 255),
                (byte)(color.Green * brightness / 255), (byte)(color.Blue * brightness / 255));
    }

    internal void Apply(RazerHidDeviceConnection target, RazerRgb[] frame)
    {
        if (Indicator(target.InstanceId) is not { } color) return;
        var index = Index(target);
        if ((uint)index < (uint)frame.Length) frame[index] = new(color.Red, color.Green, color.Blue);
    }
}
