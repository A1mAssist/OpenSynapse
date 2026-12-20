using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using OpenSynapse.Windows.Protocols;
using Windows.Foundation;
using Windows.System;

namespace OpenSynapse.App.Controls;

/// <summary>
/// Synapse-style editor for the custom dynamic sensitivity graph. X is input
/// speed 0..70 counts/ms and Y is the output/input ratio 0..6. The graph is a
/// smooth monotone cubic through its anchors, with a labelled 1.0 grid line.
/// Endpoints keep their X position; internal anchors can be added, dragged,
/// and removed. Pointer drags update only the existing visuals so the captured
/// pointer is never interrupted by a visual-tree rebuild.
/// </summary>
public sealed partial class DynamicSensitivityCurveEditor : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve), typeof(object), typeof(DynamicSensitivityCurveEditor),
        new PropertyMetadata(null, OnCurveChanged));

    public static readonly DependencyProperty AnchorsProperty = DependencyProperty.Register(
        nameof(Anchors), typeof(object), typeof(DynamicSensitivityCurveEditor),
        new PropertyMetadata(null, OnAnchorsChanged));

    private const double AnchorHitRadius = 16;
    private const float KeyboardRatioStep = 0.1f;
    private const int XAxisTickStep = 10;

    private readonly Polyline _curveLine = new() { StrokeThickness = 2.5, IsHitTestVisible = false };
    private readonly Polygon _areaFill = new() { IsHitTestVisible = false, Opacity = 0.16 };
    private readonly TextBlock _valueLabel = new() { FontSize = 11, IsHitTestVisible = false };
    private readonly List<Ellipse> _markers = new();
    private readonly string _hint;
    private RazerDynamicSensitivityAnchorCurve? _curveModel;
    private float[]? _working;
    private RazerDynamicSensitivityAnchorCurve? _snapshotModel;
    private float[]? _snapshotCurve;
    private bool _editing;
    private bool _dragChanged;
    private bool _keyboardDirty;
    private int _dragIndex = -1;
    private int _selectedIndex;
    private uint _pointerId;

    public DynamicSensitivityCurveEditor()
    {
        InitializeComponent();
        _hint = AppStrings.Text("DynamicSensitivityCurveHint");
        HintText.Text = _hint;
        var title = AppStrings.Text("DynamicSensitivityTitle");
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetHelpText(this, _hint);
        AutomationProperties.SetName(PlotCanvas, title);
        AutomationProperties.SetHelpText(PlotCanvas, _hint);
        PlotCanvas.ManipulationMode = ManipulationModes.None;
        // AddHandler(handledEventsToo) keeps the drag alive even when a parent
        // ScrollViewer marks a pointer event handled.
        PlotCanvas.AddHandler(UIElement.PointerPressedEvent,
            new PointerEventHandler(PlotCanvasPointerPressed), true);
        PlotCanvas.AddHandler(UIElement.PointerMovedEvent,
            new PointerEventHandler(PlotCanvasPointerMoved), true);
        PlotCanvas.AddHandler(UIElement.PointerReleasedEvent,
            new PointerEventHandler(PlotCanvasPointerReleased), true);
        PlotCanvas.AddHandler(UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(PlotCanvasPointerCaptureLost), true);
        PlotCanvas.AddHandler(UIElement.PointerCanceledEvent,
            new PointerEventHandler(PlotCanvasPointerCaptureLost), true);
        Loaded += (_, _) => RebuildVisuals();
        IsEnabledChanged += (_, _) =>
        {
            Opacity = IsEnabled ? 1 : 0.45;
            if (!IsEnabled) CancelDrag();
        };
    }

    public object? Curve
    {
        get => GetValue(CurveProperty);
        set => SetValue(CurveProperty, value);
    }

    public object? Anchors
    {
        get => GetValue(AnchorsProperty);
        set => SetValue(AnchorsProperty, value);
    }

    public IReadOnlyList<float>? WorkingCurve => _working;

    public IReadOnlyList<RazerDynamicSensitivityAnchor>? WorkingAnchors => _curveModel?.Anchors;

    public event EventHandler? CurveCommitted;

    private static string FormatRatio(float value) => value.ToString("0.0##", CultureInfo.InvariantCulture);

    private static string FormatTick(float value) => value.ToString("0.0", CultureInfo.InvariantCulture);

    private static void OnCurveChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (DynamicSensitivityCurveEditor)sender;
        if (editor._editing) return;
        var incoming = (args.NewValue as IEnumerable<float>)?.ToArray();
        if (incoming is { Length: RazerDynamicSensitivityProtocol.CustomCurvePointCount } &&
            incoming.All(value => float.IsFinite(value)))
        {
            // A write-back of the curve we just committed must not re-extract
            // anchors and move the user's points.
            if (editor._working is { } current && current.AsSpan().SequenceEqual(incoming.AsSpan()))
                return;
            editor._working = incoming;
            editor._curveModel = RazerDynamicSensitivityAnchorCurve.FromCurve(incoming);
        }
        else
        {
            editor._working = null;
            editor._curveModel = null;
        }
        editor.AfterModelReplaced();
    }

    private static void OnAnchorsChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
    {
        var editor = (DynamicSensitivityCurveEditor)sender;
        if (editor._editing) return;
        var incoming = (args.NewValue as IEnumerable<RazerDynamicSensitivityAnchor>)?.ToArray();
        if (incoming is not { Length: >= 2 }) return;
        if (editor._curveModel is not null && editor._curveModel.Anchors.SequenceEqual(incoming)) return;
        try
        {
            editor._curveModel = RazerDynamicSensitivityAnchorCurve.FromAnchors(incoming);
        }
        catch (ArgumentException)
        {
            return;
        }
        editor.AfterModelReplaced();
    }

    private void AfterModelReplaced()
    {
        if (_curveModel is not null)
            _selectedIndex = Math.Clamp(_selectedIndex, 0, _curveModel.Count - 1);
        else
            _selectedIndex = 0;
        RebuildVisuals();
    }

    private float YFor(float ratio) => (float)(PlotCanvas.ActualHeight *
        (1 - ratio / RazerDynamicSensitivityProtocol.CurveMaximumRatio));

    private Point ToCanvas(RazerDynamicSensitivityAnchor anchor)
    {
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        var x = width * anchor.InputSpeed / RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum;
        var y = height * (1 - anchor.Ratio / RazerDynamicSensitivityProtocol.CurveMaximumRatio);
        return new Point(Math.Clamp(x, 0, width), Math.Clamp(y, 0, height));
    }

    private float SpeedAt(double x)
    {
        var width = PlotCanvas.ActualWidth;
        return width <= 0 ? 0 : (float)(Math.Clamp(x / width, 0, 1) *
            RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum);
    }

    private float RatioAt(double y)
    {
        var height = PlotCanvas.ActualHeight;
        if (height <= 0) return RazerDynamicSensitivityProtocol.CurveNeutralRatio;
        return (float)((1 - Math.Clamp(y / height, 0, 1)) *
            RazerDynamicSensitivityProtocol.CurveMaximumRatio);
    }

    private void RebuildVisuals()
    {
        PlotCanvas.Children.Clear();
        _markers.Clear();
        YAxisCanvas.Children.Clear();
        XAxisCanvas.Children.Clear();
        if (_curveModel is null) return;
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width <= 0 || height <= 8) return;

        var grid = (Brush)Application.Current.Resources["LineBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var card = (Brush)Application.Current.Resources["CardBrush"];

        var yTicks = (int)MathF.Round(RazerDynamicSensitivityProtocol.CurveMaximumRatio);
        for (var index = 0; index <= yTicks; index++)
        {
            var value = RazerDynamicSensitivityProtocol.CurveMaximumRatio * index / yTicks;
            var y = YFor(value);
            if (index > 0 && index < yTicks)
            {
                PlotCanvas.Children.Add(new Line
                {
                    X1 = 0, X2 = width, Y1 = y, Y2 = y,
                    Stroke = grid, StrokeThickness = 1, Opacity = index == 1 ? 0.9 : 0.5,
                    IsHitTestVisible = false,
                });
            }
            var label = new TextBlock
            {
                Text = FormatTick(value), FontSize = 11, Foreground = muted,
                Width = 34, TextAlignment = TextAlignment.Right,
            };
            Canvas.SetLeft(label, 0);
            Canvas.SetTop(label, Math.Clamp(y - 8, 0, Math.Max(0, height - 16)));
            YAxisCanvas.Children.Add(label);
        }

        for (var speed = 0; speed <= RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum;
             speed += XAxisTickStep)
        {
            var x = width * speed / RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum;
            if (speed > 0 && speed < RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum)
            {
                PlotCanvas.Children.Add(new Line
                {
                    X1 = x, X2 = x, Y1 = 0, Y2 = height,
                    Stroke = grid, StrokeThickness = 1, Opacity = 0.35,
                    IsHitTestVisible = false,
                });
            }
            var label = new TextBlock
            {
                Text = speed.ToString("0", CultureInfo.InvariantCulture),
                FontSize = 11, Foreground = muted,
                Width = 32, TextAlignment = TextAlignment.Center,
            };
            Canvas.SetLeft(label, x - 16);
            Canvas.SetTop(label, 2);
            XAxisCanvas.Children.Add(label);
        }

        _areaFill.Fill = accent;
        PlotCanvas.Children.Add(_areaFill);
        _curveLine.Stroke = accent;
        PlotCanvas.Children.Add(_curveLine);
        for (var index = 0; index < _curveModel.Count; index++)
        {
            var marker = new Ellipse
            {
                Fill = accent, Stroke = card, StrokeThickness = 1.5, IsHitTestVisible = false,
            };
            _markers.Add(marker);
            PlotCanvas.Children.Add(marker);
        }
        _valueLabel.Foreground = muted;
        PlotCanvas.Children.Add(_valueLabel);
        UpdateVisuals();
    }

    private void UpdateVisuals()
    {
        if (_curveModel is null) return;
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        if (width <= 0 || height <= 8 || _markers.Count != _curveModel.Count) return;

        var samples = _curveModel.ToCurve();
        var line = new PointCollection();
        var area = new PointCollection { new Point(0, height) };
        for (var index = 0; index < samples.Length; index++)
        {
            var point = new Point(width * index / (samples.Length - 1), YFor(samples[index]));
            line.Add(point);
            area.Add(point);
        }
        area.Add(new Point(width, height));
        _curveLine.Points = line;
        _areaFill.Points = area;

        for (var index = 0; index < _curveModel.Count; index++)
        {
            var anchor = _curveModel.Anchors[index];
            if (!float.IsFinite(anchor.InputSpeed) || !float.IsFinite(anchor.Ratio)) continue;
            var point = ToCanvas(anchor);
            var marker = _markers[index];
            var selected = index == _selectedIndex;
            var size = selected ? 16d : 12d;
            marker.Width = size;
            marker.Height = size;
            marker.StrokeThickness = selected ? 2.5 : 1.5;
            Canvas.SetLeft(marker, point.X - size / 2);
            Canvas.SetTop(marker, point.Y - size / 2);
        }

        var chosen = _curveModel.Anchors[Math.Clamp(_selectedIndex, 0, _curveModel.Count - 1)];
        _valueLabel.Text = chosen.Ratio.ToString("0.00", CultureInfo.InvariantCulture);
        var labelPoint = ToCanvas(chosen);
        Canvas.SetLeft(_valueLabel, Math.Clamp(labelPoint.X + 12, 0, Math.Max(0, width - 36)));
        Canvas.SetTop(_valueLabel, Math.Clamp(labelPoint.Y - 22, 0, Math.Max(0, height - 16)));
    }

    private int AnchorAt(Point position)
    {
        if (_curveModel is null) return -1;
        var found = -1;
        var closest = AnchorHitRadius * AnchorHitRadius;
        for (var index = 0; index < _curveModel.Count; index++)
        {
            var point = ToCanvas(_curveModel.Anchors[index]);
            var dx = point.X - position.X;
            var dy = point.Y - position.Y;
            var distance = dx * dx + dy * dy;
            if (distance <= closest)
            {
                closest = distance;
                found = index;
            }
        }
        return found;
    }

    private void PlotCanvasSizeChanged(object sender, SizeChangedEventArgs e) => RebuildVisuals();

    private void PlotCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!IsEnabled || _curveModel is null || _editing ||
            PlotCanvas.ActualWidth <= 0 || PlotCanvas.ActualHeight <= 8) return;
        var pointer = e.GetCurrentPoint(PlotCanvas);
        var position = pointer.Position;
        var hit = AnchorAt(position);

        if (pointer.Properties.IsRightButtonPressed)
        {
            if (hit > 0 && hit < _curveModel.Count - 1 && _curveModel.RemoveAnchor(hit))
            {
                _selectedIndex = Math.Clamp(hit, 0, _curveModel.Count - 1);
                _working = _curveModel.ToCurve();
                RebuildVisuals();
                CommitWorkingCurve();
            }
            e.Handled = true;
            return;
        }
        if (!pointer.Properties.IsLeftButtonPressed) return;

        Focus(FocusState.Pointer);
        var snapshotModel = _curveModel.Clone();
        var snapshotCurve = _working?.ToArray();
        var added = false;
        if (hit < 0)
        {
            hit = _curveModel.AddAnchor(SpeedAt(position.X), RatioAt(position.Y));
            if (hit < 0) return;
            added = true;
        }
        _selectedIndex = hit;
        _editing = true;
        _dragIndex = hit;
        _dragChanged = added;
        _snapshotModel = snapshotModel;
        _snapshotCurve = snapshotCurve;
        _pointerId = e.Pointer.PointerId;
        if (added)
        {
            _working = _curveModel.ToCurve();
            RebuildVisuals();
        }
        if (!PlotCanvas.CapturePointer(e.Pointer))
        {
            CancelDrag();
            return;
        }
        UpdateVisuals();
        e.Handled = true;
    }

    private void PlotCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_editing || e.Pointer.PointerId != _pointerId || _dragIndex < 0 || _curveModel is null) return;
        var position = e.GetCurrentPoint(PlotCanvas).Position;
        if (_curveModel.MoveAnchor(_dragIndex, SpeedAt(position.X), RatioAt(position.Y)))
        {
            _working = _curveModel.ToCurve();
            _dragChanged = true;
            // Only reposition existing shapes here. Calling Children.Clear()
            // while a pointer is captured makes WinUI drop the ongoing moves.
            UpdateVisuals();
        }
        e.Handled = true;
    }

    private void PlotCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_editing || e.Pointer.PointerId != _pointerId) return;
        FinishDrag(_dragChanged);
        PlotCanvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
    }

    private void PlotCanvasPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_editing) FinishDrag(_dragChanged);
    }

    private void FinishDrag(bool commit)
    {
        _editing = false;
        _dragIndex = -1;
        _dragChanged = false;
        _snapshotModel = null;
        _snapshotCurve = null;
        if (commit) CommitWorkingCurve();
    }

    private void CancelDrag()
    {
        if (!_editing) return;
        _editing = false;
        _dragIndex = -1;
        _dragChanged = false;
        if (_snapshotModel is not null && _snapshotCurve is not null)
        {
            _curveModel = _snapshotModel;
            _working = _snapshotCurve;
            _selectedIndex = Math.Clamp(_selectedIndex, 0, _curveModel.Count - 1);
        }
        _snapshotModel = null;
        _snapshotCurve = null;
        RebuildVisuals();
    }

    private void EditorKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!IsEnabled || _curveModel is null) return;
        if (_editing)
        {
            if (e.Key == VirtualKey.Escape)
            {
                CancelDrag();
                PlotCanvas.ReleasePointerCaptures();
                e.Handled = true;
            }
            return;
        }

        switch (e.Key)
        {
            case VirtualKey.Left:
                SelectAnchor(Math.Max(0, _selectedIndex - 1));
                e.Handled = true;
                break;
            case VirtualKey.Right:
                SelectAnchor(Math.Min(_curveModel.Count - 1, _selectedIndex + 1));
                e.Handled = true;
                break;
            case VirtualKey.Home:
                SelectAnchor(0);
                e.Handled = true;
                break;
            case VirtualKey.End:
                SelectAnchor(_curveModel.Count - 1);
                e.Handled = true;
                break;
            case VirtualKey.Up:
            case VirtualKey.Down:
                AdjustSelectedAnchor(e.Key == VirtualKey.Up ? KeyboardRatioStep : -KeyboardRatioStep);
                e.Handled = true;
                break;
            case VirtualKey.Delete:
                if (_curveModel.RemoveAnchor(_selectedIndex))
                {
                    _selectedIndex = Math.Min(_selectedIndex, _curveModel.Count - 1);
                    _working = _curveModel.ToCurve();
                    RebuildVisuals();
                    CommitWorkingCurve();
                }
                e.Handled = true;
                break;
            case VirtualKey.Enter:
                InsertAnchorFromKeyboard();
                e.Handled = true;
                break;
        }
    }

    private void EditorKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if ((e.Key == VirtualKey.Up || e.Key == VirtualKey.Down) && _keyboardDirty && !_editing)
        {
            CommitWorkingCurve();
            e.Handled = true;
        }
    }

    private void EditorLostFocus(object sender, RoutedEventArgs e)
    {
        if (_editing) CancelDrag();
        else if (_keyboardDirty) CommitWorkingCurve();
    }

    private void SelectAnchor(int index)
    {
        if (_curveModel is null) return;
        _selectedIndex = Math.Clamp(index, 0, _curveModel.Count - 1);
        UpdateVisuals();
    }

    private void AdjustSelectedAnchor(float delta)
    {
        if (_curveModel is null || _selectedIndex < 0 || _selectedIndex >= _curveModel.Count) return;
        var anchor = _curveModel.Anchors[_selectedIndex];
        if (_curveModel.MoveAnchor(_selectedIndex, anchor.InputSpeed, anchor.Ratio + delta))
        {
            _working = _curveModel.ToCurve();
            _keyboardDirty = true;
            UpdateVisuals();
        }
    }

    private void InsertAnchorFromKeyboard()
    {
        if (_curveModel is null) return;
        var left = Math.Clamp(_selectedIndex, 0, _curveModel.Count - 1);
        if (left >= _curveModel.Count - 1) left = _curveModel.Count - 2;
        var first = _curveModel.Anchors[left];
        var second = _curveModel.Anchors[left + 1];
        var index = _curveModel.AddAnchor(
            (first.InputSpeed + second.InputSpeed) / 2,
            (first.Ratio + second.Ratio) / 2);
        if (index < 0) return;
        _selectedIndex = index;
        _working = _curveModel.ToCurve();
        RebuildVisuals();
        CommitWorkingCurve();
    }

    private void CommitWorkingCurve()
    {
        _keyboardDirty = false;
        CurveCommitted?.Invoke(this, EventArgs.Empty);
    }
}
