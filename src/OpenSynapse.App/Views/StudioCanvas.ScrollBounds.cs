using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App.Views;

/// <summary>
/// Bounds scrolling to the neighbourhood of the placed devices. The design
/// surface is a 10000x10000 field, so without this a quick wheel gesture could
/// drop the user in an empty area with the device nowhere in sight.
/// </summary>
public sealed partial class StudioCanvas
{
    /// <summary>Pixels of the device bounding box that must stay reachable.</summary>
    private const double ScrollRevealPixels = 96;

    private void ScrollerViewChanged(object? sender, ScrollViewerViewChangedEventArgs e) =>
        ClampScrollToReachableRange();

    private void ClampScrollToReachableRange()
    {
        var x = Scroller.HorizontalOffset;
        var y = Scroller.VerticalOffset;
        ClampToReachableRange(ref x, ref y);
        if (Math.Abs(x - Scroller.HorizontalOffset) < 0.5 &&
            Math.Abs(y - Scroller.VerticalOffset) < 0.5)
        {
            return;
        }

        Scroller.ChangeView(x, y, null, true);
    }

    private void ClampToReachableRange(ref double x, ref double y)
    {
        if (!TryGetReachableOffsetRange(out var minX, out var maxX, out var minY, out var maxY))
        {
            return;
        }

        x = Math.Clamp(x, minX, maxX);
        y = Math.Clamp(y, minY, maxY);
    }

    private bool TryGetReachableOffsetRange(
        out double minX,
        out double maxX,
        out double minY,
        out double maxY)
    {
        minX = 0;
        maxX = 0;
        minY = 0;
        maxY = 0;
        if (_hosts.Count == 0) return false;
        var viewportWidth = Scroller.ViewportWidth;
        var viewportHeight = Scroller.ViewportHeight;
        var factor = _zoom / 100;
        if (viewportWidth <= 0 || viewportHeight <= 0 ||
            !double.IsFinite(factor) || factor <= 0)
        {
            return false;
        }

        var left = double.MaxValue;
        var top = double.MaxValue;
        var right = double.MinValue;
        var bottom = double.MinValue;
        foreach (var host in _hosts)
        {
            left = Math.Min(left, host.BaseX);
            top = Math.Min(top, host.BaseY);
            right = Math.Max(right, host.BaseX + host.VisualWidth);
            bottom = Math.Max(bottom, host.BaseY + host.VisualHeight);
        }

        var contentLeft = left * factor - FitPadding;
        var contentTop = top * factor - FitPadding;
        var contentRight = right * factor + FitPadding;
        var contentBottom = bottom * factor + FitPadding;
        var hardMaxX = Math.Max(0, Surface.Width - viewportWidth);
        var hardMaxY = Math.Max(0, Surface.Height - viewportHeight);
        (minX, maxX) = ReachableAxisRange(
            contentLeft, contentRight, viewportWidth, hardMaxX);
        (minY, maxY) = ReachableAxisRange(
            contentTop, contentBottom, viewportHeight, hardMaxY);
        return true;
    }

    /// <summary>
    /// Allowed offsets keep at least <see cref="ScrollRevealPixels"/> of the
    /// padded device box inside the viewport on that axis.
    /// </summary>
    private static (double Min, double Max) ReachableAxisRange(
        double contentStart,
        double contentEnd,
        double viewport,
        double hardMax)
    {
        var min = Math.Clamp(
            contentStart - viewport + ScrollRevealPixels, 0, hardMax);
        var max = Math.Clamp(contentEnd - ScrollRevealPixels, 0, hardMax);
        if (max >= min) return (min, max);
        // A viewport this small cannot satisfy the reveal margin; keep the
        // content centred instead of producing an inverted range.
        var centered = Math.Clamp(
            (contentStart + contentEnd) / 2 - viewport / 2, 0, hardMax);
        return (centered, centered);
    }
}
