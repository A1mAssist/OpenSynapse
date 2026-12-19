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
/// Anchor editor for the 250-point dynamic sensitivity curve. X is input speed
/// 0..70 counts/ms and Y is the output/input ratio 0.2..1.6. Endpoints keep
/// their X position; internal anchors can be added, dragged, and removed.
/// Writes are committed once after release or a keyboard action.
/// </summary>
public sealed partial class DynamicSensitivityCurveEditor : UserControl
{
    public static readonly DependencyProperty CurveProperty = DependencyProperty.Register(
        nameof(Curve), typeof(object), typeof(DynamicSensitivityCurveEditor),
        new PropertyMetadata(null, OnCurveChanged));

    private const double AnchorHitRadius = 14;
    private const float KeyboardRatioStep = 0.05f;

    private readonly Polyline _curveLine = new() { StrokeThickness = 2, IsHitTestVisible = false };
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
        YAxisMin.Text = FormatRatio(RazerDynamicSensitivityProtocol.CurveMinimumRatio);
        YAxisMax.Text = FormatRatio(RazerDynamicSensitivityProtocol.CurveMaximumRatio);
        XAxisMax.Text = RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum.ToString("0", CultureInfo.InvariantCulture);
        Loaded += (_, _) => Draw();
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

    public IReadOnlyList<float>? WorkingCurve => _working;

    public event EventHandler? CurveCommitted;

    private static string FormatRatio(float value) => value.ToString("0.0##", CultureInfo.InvariantCulture);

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
            editor._selectedIndex = Math.Clamp(editor._selectedIndex, 0, editor._curveModel.Count - 1);
        }
        else
        {
            editor._working = null;
            editor._curveModel = null;
        }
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
                Stroke = grid, StrokeThickness = 1, Opacity = 0.55, IsHitTestVisible = false,
            });
        }
        for (var index = 1; index < 7; index++)
        {
            var x = width * index / 7;
            PlotCanvas.Children.Add(new Line
            {
                X1 = x, X2 = x, Y1 = 0, Y2 = height,
                Stroke = grid, StrokeThickness = 1, Opacity = 0.35, IsHitTestVisible = false,
            });
        }

        if (_curveModel is null) return;
        var accent = (Brush)Application.Current.Resources["AccentBrush"];
        var card = (Brush)Application.Current.Resources["CardBrush"];
        var muted = (Brush)Application.Current.Resources["MutedBrush"];
        _curveLine.Stroke = accent;
        _curveLine.Points = new PointCollection();
        foreach (var anchor in _curveModel.Anchors)
            _curveLine.Points.Add(ToCanvas(anchor));
        PlotCanvas.Children.Add(_curveLine);

        for (var index = 0; index < _curveModel.Count; index++)
        {
            var anchor = _curveModel.Anchors[index];
            if (!float.IsFinite(anchor.InputSpeed) || !float.IsFinite(anchor.Ratio)) continue;
            var point = ToCanvas(anchor);
            var selected = index == _selectedIndex;
            var size = selected ? 14d : 10d;
            var marker = new Ellipse
            {
                Width = size, Height = size,
                Fill = accent,
                Stroke = selected ? muted : card,
                StrokeThickness = selected ? 2 : 1.5,
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(marker, point.X - size / 2);
            Canvas.SetTop(marker, point.Y - size / 2);
            PlotCanvas.Children.Add(marker);
        }
    }

    private Point ToCanvas(RazerDynamicSensitivityAnchor anchor)
    {
        var width = PlotCanvas.ActualWidth;
        var height = PlotCanvas.ActualHeight;
        var x = width * anchor.InputSpeed / RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum;
        var y = height * (1 - (anchor.Ratio - RazerDynamicSensitivityProtocol.CurveMinimumRatio) /
            (RazerDynamicSensitivityProtocol.CurveMaximumRatio - RazerDynamicSensitivityProtocol.CurveMinimumRatio));
        return new Point(Math.Clamp(x, 0, width), Math.Clamp(y, 0, height));
    }

    private float SpeedAt(double x)
    {
        var width = PlotCanvas.ActualWidth;
        return width <= 0 ? 0 : (float)(Math.Clamp(x / width, 0, 1) * RazerDynamicSensitivityProtocol.CurveInputSpeedMaximum);
    }

    private float RatioAt(double y)
    {
        var height = PlotCanvas.ActualHeight;
        if (height <= 0) return RazerDynamicSensitivityProtocol.CurveNeutralRatio;
        return RazerDynamicSensitivityProtocol.CurveMaximumRatio -
            (float)Math.Clamp(y / height, 0, 1) *
            (RazerDynamicSensitivityProtocol.CurveMaximumRatio - RazerDynamicSensitivityProtocol.CurveMinimumRatio);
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

    private void PlotCanvasSizeChanged(object sender, SizeChangedEventArgs e) => Draw();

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
                Draw();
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
        if (added) _working = _curveModel.ToCurve();
        if (!PlotCanvas.CapturePointer(e.Pointer))
        {
            CancelDrag();
            return;
        }
        Draw();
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
            Draw();
        }
        e.Handled = true;
    }

    private void PlotCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_editing || e.Pointer.PointerId != _pointerId) return;
        var commit = _dragChanged;
        _editing = false;
        _dragIndex = -1;
        _dragChanged = false;
        _snapshotModel = null;
        _snapshotCurve = null;
        PlotCanvas.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        if (commit) CommitWorkingCurve();
    }

    private void PlotCanvasPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_editing) CancelDrag();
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
        Draw();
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
                    Draw();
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
        Draw();
    }

    private void AdjustSelectedAnchor(float delta)
    {
        if (_curveModel is null || _selectedIndex < 0 || _selectedIndex >= _curveModel.Count) return;
        var anchor = _curveModel.Anchors[_selectedIndex];
        if (_curveModel.MoveAnchor(_selectedIndex, anchor.InputSpeed, anchor.Ratio + delta))
        {
            _working = _curveModel.ToCurve();
            _keyboardDirty = true;
            Draw();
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
        Draw();
        CommitWorkingCurve();
    }

    private void CommitWorkingCurve()
    {
        _keyboardDirty = false;
        CurveCommitted?.Invoke(this, EventArgs.Empty);
    }
}
