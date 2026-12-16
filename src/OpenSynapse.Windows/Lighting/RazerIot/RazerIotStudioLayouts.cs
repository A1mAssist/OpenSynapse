using OpenSynapse.Core.Lighting;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Studio matrix geometry derived from the official Chroma Studio device manifests.
/// Runtime region and effect ids still come from the device; these shapes only
/// describe how a region's LEDs are laid out on the Studio canvas.
/// </summary>
public sealed record RazerIotStudioShape(
    int Rows,
    int Columns,
    StudioLedLayout Layout);

public static class RazerIotStudioLayouts
{
    private static readonly IReadOnlyDictionary<ushort, RazerIotStudioShape> Shapes =
        new Dictionary<ushort, RazerIotStudioShape>
        {
            [0x030C] = Single(1, 1),          // DeviceManifest_780_0: 1x1, region 5
            [0x030D] = Dense(10, 8, swizzle: true), // DeviceManifest_781_0: 10x8, region 5
            [0x030E] = Single(1, 1),          // DeviceManifest_782_0: 1x1, region 5
            [0x030F] = Single(1, 1),          // DeviceManifest_783_0: 1x1, region 5
            [0x0310] = Dense(1, 240),         // DeviceManifest_784_0: 1x240 matrix
            [0x0316] = MonitorLightBar(),     // DeviceManifest_790_0: 1x50 matrix, 40 LEDs
            [0x0317] = SingleRegionStandingBars(), // DeviceManifest_791_0: 30x1 per region
        };

    public static bool TryGet(ushort productId, out RazerIotStudioShape shape) =>
        Shapes.TryGetValue(productId, out shape!);

    public static RazerIotStudioShape Get(ushort productId) =>
        Shapes.TryGetValue(productId, out var shape)
            ? shape
            : throw new ArgumentOutOfRangeException(nameof(productId), productId,
                "The product is not part of the verified Razer IoT Studio catalog.");

    private static RazerIotStudioShape Single(int rows, int columns) =>
        Dense(rows, columns);

    private static RazerIotStudioShape Dense(int rows, int columns, bool swizzle = false)
    {
        var leds = new List<StudioLedMap>(rows * columns);
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var deviceColumn = swizzle ? (column + 1) % columns : column;
                leds.Add(new StudioLedMap(row, column, row, deviceColumn));
            }
        }

        return new RazerIotStudioShape(
            rows,
            columns,
            StudioLedLayout.Create(rows, columns, rows, columns, leds));
    }

    private static RazerIotStudioShape MonitorLightBar()
    {
        const int columns = 50;
        const int deviceColumns = 40;
        var leds = new List<StudioLedMap>(deviceColumns);
        for (var column = 0; column < 20; column++)
        {
            leds.Add(new StudioLedMap(0, column, 0, column));
        }

        for (var column = 30; column < 50; column++)
        {
            leds.Add(new StudioLedMap(0, column, 0, column - 10));
        }

        return new RazerIotStudioShape(
            1,
            columns,
            StudioLedLayout.Create(1, columns, 1, deviceColumns, leds));
    }

    private static RazerIotStudioShape SingleRegionStandingBars()
    {
        const int rows = 30;
        var leds = Enumerable.Range(0, rows)
            .Select(row => new StudioLedMap(row, 0, row, 0))
            .ToArray();
        return new RazerIotStudioShape(
            rows,
            1,
            StudioLedLayout.Create(rows, 1, rows, 1, leds));
    }
}
