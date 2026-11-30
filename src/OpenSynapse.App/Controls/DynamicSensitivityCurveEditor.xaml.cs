using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenSynapse.Windows.Protocols;
using Windows.Foundation;

namespace OpenSynapse.App.Controls;

/// <summary>
/// Drag-to-edit plot for the 250-point dynamic sensitivity curve. The X axis is
/// input speed 0..70 counts/ms and the Y axis is the output/input ratio 1.0..1.6,
/// matching Synapse. Writes are committed by the host after pointer release.
/// </summary>
public sealed partial class DynamicSensitivityCurveEditor : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve), typeof(object), typeof(DynamicSensitivityCurveEditor),
        new PropertyMetadata(null, OnCurveChanged));

    private readonly Polyline _curveLine = new() { StrokeThickness = 2 };
    private float[]? _working;
    private bool _editing;
    private uint _pointerId;

    public DynamicSensitivityCurveEditor()
    {
        InitializeComponent();
        HintText.Text = AppStrings.Text("DynamicSensitivityCurveHint");
        Loaded += (_, _) => Draw();
        IsEnabledChanged += (_, _) => Opacity = IsEnabled ? 1 : 0.45;
    }

    public object? Curve
    {
        get => GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    public IReadOnlyList<float>? WorkingCurve => _working;

    public event EventHandler? CurveCommitted;

    private static void OnCurveChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (DynamicSensitivityCurveEditor)sender;
        if (editor._editing) return;
        editor._working = (args.NewValue as IEnumerable<float>)?.ToArray();
        editor.Draw();
    }

    private void Draw()
    {
        PlotCanvas.Children.Clear();
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width <= 0 || height <= 8) return;

        var grid = (Brush)Application.Current.Resources["LineBrush"];
        for (var index = 1; index < 4; index++)
        {
            var y = height * index / 4;
            PlotCanvas.Children.Add(new Line
            {
                X1 = 0, X2 = width, Y1 = y, Y2 = y,
                Stroke = grid, StrokeThickness = 1, Opacity = 0.55,
            });
        }
        for (var index = 1; index < 7; index++)
        {
            var x = width * index / 7;
            PlotCanvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = 0, Y2 = height,
                Stroke = grid, StrokeThickness = 1, Opacity = 0.35,
            });
        }

        if (_working is not { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount })
            return;
        var accent = (SolidColorBrush)Application.Current.Resources["AccentBrush"];
        _curveLine.Stroke = accent;
        _curveLine.Points = new PointCollection();
        for (var index = 0; index < _working.Length; index++)
        {
            var x = width * index / (_working.Length - 1);
            var y = height * (1 - (_working[index] - RazerDynamicSensitivityProtocol.CurveMinimumRatio) /
                (RazerDynamicSensitivityProtocol.CurveMaximumRatio - RazerDynamicSensitivityProtocol.CurveMinimumRatio));
            _curveLine.Points.Add(new Point(x, Math.Clamp(y, 0, height)));
        }
        PlotCanvas.Children.Add(_curveLine);
    }

    private void PlotCanvasSizeChanged(object sender, SizeChangedEventArgs e) => Draw();

    private void PlotCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsEnabled || _working is null) return;
        _editing = true;
        _pointerId = e.Pointer.PointerId;
        PlotCanvas.CapturePointer(e.Pointer);
        Apply(e.GetCurrentPoint(PlotCanvas).Position);
        e.Handled = true;
    }

    private void PlotCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_editing || e.Pointer.PointerId != _pointerId) return;
        Apply(e.GetCurrentPoint(PlotCanvas).Position);
        e.Handled = true;
    }

    private void PlotCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_editing) return;
        _editing = false;
        PlotCanvas.ReleasePointerCapture(e.Pointer);
        CurveCommitted?.Invoke(this, EventArgs.Empty);
        e.Handled = true;
    }

    private void PlotCanvasPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        _editing = false;
    }

    private void Apply(Point position)
    {
        if (_working is not { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount }) return;
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width <= 0 || height <= 0) return;

        var index = (int)Math.Round(Math.Clamp(position.X / width, 0, 1) * (_working.Length - 1));
        var ratio = RazerDynamicSensitivityProtocol.CurveMaximumRatio -
            (float)Math.Clamp(position.Y / height, 0, 1) *
            (RazerDynamicSensitivityProtocol.CurveMaximumRatio - RazerDynamicSensitivityProtocol.CurveMinimumRatio);
        // Feather five points each side so a drag paints a curve, not a spike.
        for (var offset = -4; offset <= 4; offset++)
        {
            var point = index + offset;
            if (point < 0 || point >= _working.Length) continue;
            var weight = 1 - Math.Abs(offset) / 5f;
            _working[point] = (float)(_working[point] * (1 - weight) + ratio * weight);
        }
        Draw();
    }
}
