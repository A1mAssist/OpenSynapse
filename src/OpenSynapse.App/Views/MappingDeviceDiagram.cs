using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace OpenSynapse.App.Views;

public sealed record MappingDiagramHotspot(
    string Id, string Label, double X, double Y, double Width, double Height, string? Detail = null,
    string? Outline = null, double? AnchorX = null, double? AnchorY = null, bool? LabelOnLeft = null, int LabelOrder = 0, bool ShowLeader = true);

// Selection only; drafts and device IO stay with the existing editors.
public sealed class MappingDeviceDiagram : UserControl
{
    private const double LabelWidth = 190;
    private const double LeaderGap = 44;
    private const double LabelPitch = 48;
    private const double ImageLeft = LabelWidth + LeaderGap;
    private readonly Canvas _canvas = new();
    private readonly Image _image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Image _overlay = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly Dictionary<string, InputVisual> _inputs = new(StringComparer.Ordinal);
    private ImageSource? _overlaySource;
    private Rect _overlayBounds;
    private string? _hoveredId;

    private sealed record InputVisual(Button Label, TextBlock Title, TextBlock Detail, Polyline Line,
        Ellipse Dot, Ellipse Ring, Shape HitShape, bool HasOutline, bool ShowLeader, Border? NumberBadge);

    public MappingDeviceDiagram()
    {
        Content = new Viewbox { Child = _canvas, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
        Unloaded += (_, _) => { _image.Source = null; _overlay.Source = null; _hoveredId = null; };
        Loaded += (_, _) => Rebuild();
    }

    public static readonly DependencyProperty DeviceImageProperty = DependencyProperty.Register(
        nameof(DeviceImage), typeof(ImageSource), typeof(MappingDeviceDiagram), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty SourceWidthProperty = DependencyProperty.Register(
        nameof(SourceWidth), typeof(double), typeof(MappingDeviceDiagram), new PropertyMetadata(640d, Changed));
    public static readonly DependencyProperty SourceHeightProperty = DependencyProperty.Register(
        nameof(SourceHeight), typeof(double), typeof(MappingDeviceDiagram), new PropertyMetadata(360d, Changed));
    public static readonly DependencyProperty HotspotsProperty = DependencyProperty.Register(
        nameof(Hotspots), typeof(IReadOnlyList<MappingDiagramHotspot>), typeof(MappingDeviceDiagram), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty SelectedIdProperty = DependencyProperty.Register(
        nameof(SelectedId), typeof(string), typeof(MappingDeviceDiagram), new PropertyMetadata(null, SelectionChanged));
    public static readonly DependencyProperty IsHypershiftProperty = DependencyProperty.Register(
        nameof(IsHypershift), typeof(bool), typeof(MappingDeviceDiagram), new PropertyMetadata(false, SelectionChanged));

    public ImageSource? DeviceImage { get => (ImageSource?)GetValue(DeviceImageProperty); set => SetValue(DeviceImageProperty, value); }
    public double SourceWidth { get => (double)GetValue(SourceWidthProperty); set => SetValue(SourceWidthProperty, value); }
    public double SourceHeight { get => (double)GetValue(SourceHeightProperty); set => SetValue(SourceHeightProperty, value); }
    public IReadOnlyList<MappingDiagramHotspot>? Hotspots { get => (IReadOnlyList<MappingDiagramHotspot>?)GetValue(HotspotsProperty); set => SetValue(HotspotsProperty, value); }
    public string? SelectedId { get => (string?)GetValue(SelectedIdProperty); set => SetValue(SelectedIdProperty, value); }
    public bool IsHypershift { get => (bool)GetValue(IsHypershiftProperty); set => SetValue(IsHypershiftProperty, value); }
    public event Action<string>? HotspotSelected;

    public void SetOverlay(ImageSource? source, double x = 0, double y = 0, double width = 0, double height = 0)
    {
        _overlaySource = source;
        _overlayBounds = new Rect(x, y, Math.Max(0, width), Math.Max(0, height));
        Rebuild();
    }

    public void UpdateDetail(string id, string? detail)
    {
        if (!_inputs.TryGetValue(id, out var input)) return;
        input.Detail.Text = detail ?? string.Empty;
        SetAccessibleLabel(input.Label, id, input.Title.Text, detail);
    }

    private static void Changed(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((MappingDeviceDiagram)sender).Rebuild();
    private static void SelectionChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args) =>
        ((MappingDeviceDiagram)sender).UpdateSelection();

    private void Rebuild()
    {
        _canvas.Children.Clear();
        _inputs.Clear();
        _hoveredId = null;
        if (!double.IsFinite(SourceWidth) || !double.IsFinite(SourceHeight) || SourceWidth <= 0 || SourceHeight <= 0) return;
        var spots = (Hotspots ?? []).Where(spot => !string.IsNullOrWhiteSpace(spot.Id) &&
            double.IsFinite(spot.X + spot.Y + spot.Width + spot.Height) && spot.Width > 0 && spot.Height > 0 &&
            double.IsFinite(spot.AnchorX ?? spot.X) && double.IsFinite(spot.AnchorY ?? spot.Y))
            .DistinctBy(spot => spot.Id).ToArray();
        bool IsLeft(MappingDiagramHotspot spot) => spot.LabelOnLeft ?? (spot.AnchorX ?? spot.X + spot.Width / 2) < SourceWidth / 2;
        var left = spots.Where(IsLeft).OrderBy(spot => spot.LabelOrder).ThenBy(spot => spot.AnchorY ?? spot.Y).ToArray();
        var right = spots.Where(spot => !IsLeft(spot)).OrderBy(spot => spot.LabelOrder).ThenBy(spot => spot.AnchorY ?? spot.Y).ToArray();
        var height = Math.Max(SourceHeight, Math.Max(left.Length, right.Length) * LabelPitch + 24);
        var imageTop = (height - SourceHeight) / 2;
        _canvas.Width = SourceWidth + ImageLeft * 2;
        _canvas.Height = height;
        _image.Width = SourceWidth;
        _image.Height = SourceHeight;
        _image.Source = DeviceImage;
        Canvas.SetLeft(_image, ImageLeft);
        Canvas.SetTop(_image, imageTop);
        _canvas.Children.Add(_image);
        if (_overlaySource is not null)
        {
            _overlay.Source = _overlaySource;
            _overlay.Width = _overlayBounds.Width;
            _overlay.Height = _overlayBounds.Height;
            Canvas.SetLeft(_overlay, ImageLeft + _overlayBounds.X);
            Canvas.SetTop(_overlay, imageTop + _overlayBounds.Y);
            _canvas.Children.Add(_overlay);
        }
        AddColumn(left, true, height, imageTop);
        AddColumn(right, false, height, imageTop);
        UpdateSelection();
    }

    private void AddColumn(IReadOnlyList<MappingDiagramHotspot> spots, bool left, double height, double imageTop)
    {
        var firstY = (height - spots.Count * LabelPitch) / 2;
        for (var index = 0; index < spots.Count; index++)
        {
            var spot = spots[index];
            var labelY = firstY + index * LabelPitch;
            var anchorX = ImageLeft + (spot.AnchorX ?? spot.X + spot.Width / 2);
            var anchorY = imageTop + (spot.AnchorY ?? spot.Y + spot.Height / 2);
            var labelX = left ? 0 : ImageLeft + SourceWidth + LeaderGap;
            var lineX = left ? LabelWidth + 3 : labelX - 3;
            var line = new Polyline
            {
                Points = [new Point(lineX, labelY + 21), new Point(lineX + (left ? 24 : -24), labelY + 21), new Point(anchorX, anchorY)],
                StrokeThickness = 1, IsHitTestVisible = false, Visibility = spot.ShowLeader ? Visibility.Visible : Visibility.Collapsed,
            };
            _canvas.Children.Add(line);
            Shape hit;
            var geometry = string.IsNullOrWhiteSpace(spot.Outline) ? null : StudioCanvas.ConvertGeometry(spot.Outline);
            if (geometry is not null)
            {
                hit = new Path { Data = geometry };
                Canvas.SetLeft(hit, ImageLeft);
                Canvas.SetTop(hit, imageTop);
            }
            else
            {
                hit = new Ellipse { Width = Math.Max(spot.Width, 16), Height = Math.Max(spot.Height, 16) };
                Canvas.SetLeft(hit, ImageLeft + spot.X - Math.Max(0, 16 - spot.Width) / 2);
                Canvas.SetTop(hit, imageTop + spot.Y - Math.Max(0, 16 - spot.Height) / 2);
            }
            hit.Fill = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            hit.PointerPressed += (_, args) => { Select(spot.Id); args.Handled = true; };
            hit.PointerEntered += (_, _) => Hover(spot.Id);
            hit.PointerExited += (_, _) => Hover(null);
            _canvas.Children.Add(hit);
            var dot = new Ellipse { Width = 4, Height = 4, IsHitTestVisible = false, Visibility = spot.ShowLeader ? Visibility.Visible : Visibility.Collapsed };
            Canvas.SetLeft(dot, anchorX - 2);
            Canvas.SetTop(dot, anchorY - 2);
            _canvas.Children.Add(dot);
            var ring = new Ellipse { Width = 12, Height = 12, StrokeThickness = 1, IsHitTestVisible = false };
            Canvas.SetLeft(ring, anchorX - 6);
            Canvas.SetTop(ring, anchorY - 6);
            _canvas.Children.Add(ring);
            var title = new TextBlock
            {
                Text = spot.Label, FontSize = 12, TextAlignment = left ? TextAlignment.Right : TextAlignment.Left,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var detail = new TextBlock
            {
                Text = spot.Detail ?? string.Empty, FontSize = 14,
                TextAlignment = left ? TextAlignment.Right : TextAlignment.Left, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            FrameworkElement labelContent;
            Border? numberBadge = null;
            if (spot.ShowLeader)
            {
                var text = new StackPanel { Spacing = 1 };
                text.Children.Add(title);
                text.Children.Add(detail);
                labelContent = text;
            }
            else
            {
                var row = new Grid { ColumnSpacing = 9 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = left ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = left ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });
                title.TextAlignment = TextAlignment.Center;
                title.VerticalAlignment = VerticalAlignment.Center;
                numberBadge = new Border { Width = 24, Height = 24, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Child = title };
                Grid.SetColumn(numberBadge, left ? 1 : 0);
                Grid.SetColumn(detail, left ? 0 : 1);
                detail.VerticalAlignment = VerticalAlignment.Center;
                row.Children.Add(numberBadge);
                row.Children.Add(detail);
                labelContent = row;
            }
            var label = new Button
            {
                Content = labelContent, Width = LabelWidth, Height = 42, Padding = new Thickness(8, 3, 8, 3),
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(3), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            };
            label.Click += (_, _) => Select(spot.Id);
            label.PointerEntered += (_, _) => Hover(spot.Id);
            label.PointerExited += (_, _) => Hover(null);
            label.GotFocus += (_, _) => Hover(spot.Id);
            label.LostFocus += (_, _) => Hover(null);
            SetAccessibleLabel(label, spot.Id, spot.Label, spot.Detail);
            Canvas.SetLeft(label, labelX);
            Canvas.SetTop(label, labelY);
            _canvas.Children.Add(label);
            _inputs.Add(spot.Id, new(label, title, detail, line, dot, ring, hit, geometry is not null, spot.ShowLeader, numberBadge));
        }
    }

    private static void SetAccessibleLabel(Button label, string id, string title, string? detail)
    {
        var name = string.IsNullOrWhiteSpace(detail) ? title : $"{title}: {detail}";
        AutomationProperties.SetAutomationId(label, "MappingHotspot_" + id);
        AutomationProperties.SetName(label, name);
        ToolTipService.SetToolTip(label, name);
    }

    private void Select(string id)
    {
        SelectedId = id;
        HotspotSelected?.Invoke(id);
    }

    private void Hover(string? id)
    {
        _hoveredId = id;
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        var accent = IsHypershift ? Color.FromArgb(255, 253, 134, 17) : Color.FromArgb(255, 68, 214, 44);
        var accentBrush = new SolidColorBrush(accent);
        var neutral = Application.Current.Resources["MutedBrush"] as Brush;
        foreach (var (id, input) in _inputs)
        {
            var active = id == SelectedId || id == _hoveredId;
            var brush = active ? accentBrush : neutral;
            input.Line.Stroke = brush;
            input.Line.Opacity = active ? 1 : 0.4;
            input.Dot.Fill = brush;
            input.Ring.Stroke = accentBrush;
            input.Ring.Visibility = active && input.ShowLeader ? Visibility.Visible : Visibility.Collapsed;
            if (input.NumberBadge is { } badge) badge.BorderBrush = brush;
            input.Title.Foreground = brush;
            input.Detail.Foreground = active ? accentBrush : Application.Current.Resources["DataBrush"] as Brush;
            input.Label.Background = new SolidColorBrush(active ? Color.FromArgb(22, accent.R, accent.G, accent.B) : Microsoft.UI.Colors.Transparent);
            input.HitShape.Fill = new SolidColorBrush(active && input.HasOutline ? Color.FromArgb(100, accent.R, accent.G, accent.B) : Microsoft.UI.Colors.Transparent);
        }
    }
}
