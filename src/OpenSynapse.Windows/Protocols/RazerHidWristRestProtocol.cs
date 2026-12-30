using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// The BlackWidow V4 Pro wrist rest is 20 underglow LEDs on row 7 of the
/// keyboard's device matrix. Razer's 653 Chroma Studio manifest maps those
/// LEDs to device row 7, columns 0-19; the main keyboard keys occupy rows 0-6.
/// </summary>
internal static class RazerHidWristRestProtocol
{
    private static readonly PackJson Layout = TrustedHidData.Load("razer-wrist-rest").Object("product", "row", "start", "columns");
    private static readonly ushort Product = Layout["product"].HexId();
    private static readonly byte Row = Layout["row"].Byte(), Start = Layout["start"].Byte();
    private static readonly int Columns = Layout["columns"].Integer(1, Math.Min(25, byte.MaxValue - Start));

    internal static bool Supports(RazerHidDeviceDefinition device) =>
        device.ProductId == Product && device.MatrixDimensions is { } matrix &&
        matrix.Rows > Row && matrix.Columns >= Start + Columns;

    internal static RazerHidRequest CreateSetColorRequest(
        RazerHidDeviceDefinition device,
        RazerHidColor color)
    {
        if (!Supports(device))
        {
            throw new NotSupportedException(
                $"Device 1532:{device.ProductId:X4} does not expose the BlackWidow V4 Pro wrist rest.");
        }

        return RazerHidLightingProtocol.SetCustomRow(
            device,
            Row,
            Start,
            Enumerable.Repeat(color, Columns).ToArray());
    }
}
