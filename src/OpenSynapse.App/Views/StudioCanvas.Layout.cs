using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Lighting;
using Windows.Foundation;

namespace OpenSynapse.App.Views;

/// <summary>Viewport fitting and host positioning in design coordinates.</summary>
public sealed partial class StudioCanvas
{
    private const double FitPadding = 40;

    private void BeginMove(HostState host, Point point)
    {
        DeviceInvoked?.Invoke(host.InstanceId);
        _moveHost = host;
        _moveStart = point;
        _moveX = host.BaseX;
        _moveY = host.BaseY;
    }

    private void MoveTo(Point point)
    {
        if (_moveHost is not { } host) return;
        var factor = _zoom / 100;
        var dx = point.X - _moveStart.X;
        var dy = point.Y - _moveStart.Y;
        // A click with the move tool selects the device without snapping it onto the grid.
        var click = Math.Abs(dx) < MarqueeThreshold && Math.Abs(dy) < MarqueeThreshold;
        host.BaseX = click ? _moveX : StudioCanvasPlacement.Snap(_moveX + dx / factor, host.VisualWidth);
        host.BaseY = click ? _moveY : StudioCanvasPlacement.Snap(_moveY + dy / factor, host.VisualHeight);
        PositionHost(host, factor);
    }

    private void EndMove()
    {
        if (_moveHost is not { } host) return;
        _moveHost = null;
        if (host.BaseX == _moveX && host.BaseY == _moveY) return;
        DeviceMoved?.Invoke(host.InstanceId, host.BaseX, host.BaseY);
    }

    internal void SetActiveDevice(string? instanceId)
    {
        // Keep the default footprint order behind the active device. The marquee sits one higher.
        foreach (var host in _hosts)
        {
            var active = !string.IsNullOrEmpty(instanceId) && StudioLedSelection.SameInstance(host.InstanceId, instanceId);
            Canvas.SetZIndex(host.Element, active ? _hosts.Count : host.DefaultZIndex);
        }
    }

    private LedEntry? LedAt(Point point)
    {
        // Pen drags capture the pointer on Surface. Match the topmost host that WinUI would hit,
        // including its transparent background, so gaps don't paint LEDs on a covered device.
        var factor = _zoom / 100;
        var x = point.X / factor;
        var y = point.Y / factor;
        HostState? front = null;
        foreach (var host in _hosts)
        {
            if (x < host.BaseX || x > host.BaseX + host.VisualWidth ||
                y < host.BaseY || y > host.BaseY + host.VisualHeight) continue;
            if (front is null || Canvas.GetZIndex(host.Element) > Canvas.GetZIndex(front.Element)) front = host;
        }
        return front is null ? null : _ledEntries.FindLast(entry =>
            entry.Host == front && StudioCanvasGeometry.Contains(entry.AbsoluteBounds(), x, y));
    }

    /// <summary>Fits the devices' bounding box, not the empty 10000x10000 canvas.</summary>
    public void FitToView()
    {
        if (_hosts.Count == 0) return;
        var minX = double.MaxValue;
        var minY = double.MaxValue;
        var maxX = double.MinValue;
        var maxY = double.MinValue;
        foreach (var host in _hosts)
        {
            minX = Math.Min(minX, host.BaseX);
            minY = Math.Min(minY, host.BaseY);
            maxX = Math.Max(maxX, host.BaseX + host.VisualWidth);
            maxY = Math.Max(maxY, host.BaseY + host.VisualHeight);
        }

        var width = ActualWidth > 0 ? ActualWidth : 480;
        var height = ActualHeight > 0 ? ActualHeight : 640;
        var viewportWidth = Scroller.ViewportWidth > 0 ? Scroller.ViewportWidth : width;
        var viewportHeight = Scroller.ViewportHeight > 0 ? Scroller.ViewportHeight : height;
        var contentWidth = Math.Max(1, maxX - minX + FitPadding * 2);
        var contentHeight = Math.Max(1, maxY - minY + FitPadding * 2);
        CancelPendingZoomView();
        SetZoom(Math.Min(viewportWidth / contentWidth, viewportHeight / contentHeight) * 100, null, keepViewAnchor: false);
        var factor = _zoom / 100;
        // The scrollable extent only grows after layout; ChangeView would otherwise clamp to the old size.
        Scroller.UpdateLayout();
        var targetX = Math.Max(0, (minX + maxX) / 2 * factor - viewportWidth / 2);
        var targetY = Math.Max(0, (minY + maxY) / 2 * factor - viewportHeight / 2);
        Scroller.ChangeView(targetX, targetY, null, true);
#if DEBUG
        var dump = Environment.GetEnvironmentVariable("OPENSSYNAPSE_STUDIO_DUMP");
        if (!string.IsNullOrEmpty(dump))
        {
            File.AppendAllText(dump,
                $"{Environment.NewLine}fit zoom={_zoom:0.##} box=({minX:0.#},{minY:0.#})-({maxX:0.#},{maxY:0.#}) viewport={viewportWidth:0}x{viewportHeight:0} target={targetX:0.#},{targetY:0.#} offset={Scroller.HorizontalOffset:0.#},{Scroller.VerticalOffset:0.#}");
        }
#endif
    }

    /// <summary>Current design-space position, so a placement created later does not move the device.</summary>
    public bool TryGetPlacement(string instanceId, out double x, out double y)
    {
        foreach (var host in _hosts)
        {
            if (!string.Equals(host.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase)) continue;
            x = host.BaseX;
            y = host.BaseY;
            return true;
        }

        x = 0;
        y = 0;
        return false;
    }

    // Rotation stays on the host; zoom is applied to the geometry itself. A
    // scale transform on the host makes WinUI composite the device at its
    // layout size, so 300% zoom shows a soft bitmap instead of vector paths.
    private static Transform CreateRotationTransform(double width, double height, int rotation) =>
        new CompositeTransform
        {
            CenterX = width / 2,
            CenterY = height / 2,
            Rotation = rotation,
        };

    private static void PositionHost(HostState host, double factor)
    {
        var (left, top) = StudioCanvasGeometry.ScaledHostOrigin(
            host.BaseX, host.BaseY, host.Width, host.Height, host.Rotation, factor);
        Canvas.SetLeft(host.Element, left);
        Canvas.SetTop(host.Element, top);
        host.Element.Width = host.Width * factor;
        host.Element.Height = host.Height * factor;
        host.Element.RenderTransform = CreateRotationTransform(
            host.Width * factor, host.Height * factor, host.Rotation);
    }
}
