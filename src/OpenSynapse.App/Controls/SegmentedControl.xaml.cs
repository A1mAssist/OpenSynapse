using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI.ViewManagement;

namespace OpenSynapse.App.Controls;

internal readonly record struct SegmentOption(string Key, string? Id = null, string? Glyph = null, bool IconOnly = false);

public sealed partial class SegmentedControl : UserControl
{
    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource), typeof(object), typeof(SegmentedControl),
        new PropertyMetadata(null, (owner, _) => ((SegmentedControl)owner).Rebuild()));
    public static readonly DependencyProperty SelectedIndexProperty = DependencyProperty.Register(
        nameof(SelectedIndex), typeof(int), typeof(SegmentedControl),
        new PropertyMetadata(-1, (owner, _) => ((SegmentedControl)owner).SyncSelection()));

    private static readonly UISettings Settings = new();
    private int _selected = -1;
    private Point _target;
    private Point _from;
    private long _firstFrame;
    private bool _sliding;

    public object? ItemsSource { get => GetValue(ItemsSourceProperty); set => SetValue(ItemsSourceProperty, value); }
    public int SelectedIndex { get => (int)GetValue(SelectedIndexProperty); set => SetValue(SelectedIndexProperty, value); }
    public bool UseDropDownWhenNarrow { get; set; }
    public bool IsCompact
    {
        get => Segments.IsCompact;
        set
        {
            if (Segments.IsCompact == value) return;
            Segments.IsCompact = value;
            Track.Margin = new Thickness(value ? 3 : 4);
            if (ItemsSource is not null) Rebuild();
        }
    }

    // For operations that may reject a request, the owner supplies the accepted index via OneWay binding.
    internal event EventHandler<int>? SelectionRequested;
    internal event EventHandler? SelectionCommitted;

    public SegmentedControl()
    {
        InitializeComponent();
        IsEnabledChanged += (_, _) => UpdateEnabledState();
        Loaded += (_, _) => { UpdateEnabledState(); Position(false); };
        Unloaded += (_, _) => StopSlide();
    }

    private void UpdateEnabledState() => Track.Opacity = IsEnabled ? 1 : 0.55;

    internal void SetHeader(string text)
    {
        Caption.Text = text;
        Caption.Visibility = Visibility.Visible;
        AutomationProperties.SetLabeledBy(this, Caption);
    }

    internal void SetOptions(params SegmentOption[] options) => ItemsSource = options;

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!UseDropDownWhenNarrow) return base.MeasureOverride(availableSize);

        // SegmentPanel can fit unequal widths. Measure the actual buttons even while the track is hidden.
        var required = Track.Margin.Left + Track.Margin.Right;
        var unbounded = new Size(double.PositiveInfinity, double.PositiveInfinity);
        foreach (var button in Segments.Children)
        {
            button.Measure(unbounded);
            required += button.DesiredSize.Width;
        }
        var narrow = ItemsSource is IEnumerable<string> && required > availableSize.Width;
        if (narrow != (Track.Visibility == Visibility.Collapsed))
        {
            if (DropDown is null)
            {
                FindName(nameof(DropDown));
                AutomationProperties.SetLabeledBy(DropDown, AutomationProperties.GetLabeledBy(this));
                SyncDropDown();
            }
            Outline.Visibility = Track.Visibility = narrow ? Visibility.Collapsed : Visibility.Visible;
            DropDown!.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
        }
        var desired = base.MeasureOverride(availableSize);
        return narrow ? new Size(availableSize.Width, desired.Height) : desired;
    }

    private void SyncDropDown()
    {
        if (DropDown.ItemsSource != ItemsSource)
        {
            // Replacing localized items may change the selection before the bound index is restored.
            DropDown.SelectionChanged -= DropDownSelectionChanged;
            DropDown.ItemsSource = ItemsSource;
            DropDown.SelectionChanged += DropDownSelectionChanged;
        }
        DropDown.SelectedIndex = _selected;
    }

    private void DropDownSelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (DropDown.Visibility == Visibility.Visible && DropDown.SelectedIndex >= 0 && DropDown.SelectedIndex != _selected)
            Request(DropDown.SelectedIndex);
    }

    private void Rebuild()
    {
        StopSlide();
        _selected = -1;
        Segments.Children.Clear();
        Indicator.Visibility = Visibility.Collapsed;
        if (ItemsSource is SegmentOption[] options)
            foreach (var option in options) AddButton(null, option);
        else if (ItemsSource is IEnumerable<string> names)
            foreach (var name in names) AddButton(name, default);
        SyncSelection();
        if (UseDropDownWhenNarrow) InvalidateMeasure();
    }

    private void AddButton(string? text, SegmentOption option)
    {
        var index = Segments.Children.Count;
        var label = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };
        if (text is null) Localized.SetUid(label, option.Key);
        else label.Text = text;
        var button = new SegmentButton { Style = (Style)Resources["Segment"] };
        if (IsCompact)
        {
            label.FontSize = 13;
            button.MinHeight = 26;
            button.Padding = new Thickness(9, 2, 9, 2);
        }
        if (option.Glyph is { } glyph)
        {
            var icon = new FontIcon { Glyph = glyph, FontFamily = (FontFamily)Application.Current.Resources["IconFontFamily"], FontSize = 15 };
            if (option.IconOnly)
            {
                button.Content = icon;
                ToolTipService.SetToolTip(button, label);
            }
            else
            {
                var row = new Grid { ColumnSpacing = 6 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(label, 1);
                row.Children.Add(icon);
                row.Children.Add(label);
                button.Content = row;
            }
        }
        else button.Content = label;
        AutomationProperties.SetLabeledBy(button, label);
        var id = AutomationProperties.GetAutomationId(this);
        if (option.Id is not null || !string.IsNullOrEmpty(id))
            AutomationProperties.SetAutomationId(button, option.Id ?? $"{id}{index}");
        button.Checked += (_, _) => { if (index != _selected) Request(index); };
        button.Reselected += (_, _) => Request(index);
        button.Loaded += (_, _) => Position(false);
        Segments.Children.Add(button);
    }

    private void Request(int index)
    {
        if (IsEnabled && SelectionRequested is { } request) request(this, index);
        else if (IsEnabled && index != SelectedIndex)
        {
            SelectedIndex = index;
            if (SelectedIndex == index) SelectionCommitted?.Invoke(this, EventArgs.Empty);
        }
        // UI Automation can check a radio button before the owner has accepted the change.
        SyncSelection();
    }

    private void SyncSelection()
    {
        var previous = _selected;
        _selected = SelectedIndex >= 0 && SelectedIndex < Segments.Children.Count ? SelectedIndex : -1;
        if (DropDown is not null) SyncDropDown();
        for (var i = 0; i < Segments.Children.Count; i++)
        {
            var button = (RadioButton)Segments.Children[i];
            button.IsChecked = i == _selected;
            button.IsTabStop = i == Math.Max(0, _selected);
        }
        if (_selected < 0)
        {
            StopSlide();
            Indicator.Visibility = Visibility.Collapsed;
        }
        else if (previous != _selected)
        {
            Position(previous >= 0);
            if (previous >= 0 && ((Control)Segments.Children[previous]).FocusState == FocusState.Keyboard)
                ((Control)Segments.Children[_selected]).Focus(FocusState.Keyboard);
        }
    }

    private void Navigate(object sender, KeyRoutedEventArgs args)
    {
        if (!args.Handled && NavigateTo(args.Key)) args.Handled = true;
    }

    internal bool NavigateTo(VirtualKey key)
    {
        if (!IsEnabled || Segments.Children.Count == 0) return false;
        var count = Segments.Children.Count;
        var rowStep = Segments.Columns > 0 && Segments.Columns < count ? Segments.Columns : 1;
        var index = key switch
        {
            VirtualKey.Left => (Math.Max(0, _selected) + count - 1) % count,
            VirtualKey.Right => (_selected + 1) % count,
            VirtualKey.Up => (Math.Max(0, _selected) + count - rowStep) % count,
            VirtualKey.Down => _selected < 0 ? 0 : (_selected + rowStep) % count,
            VirtualKey.Home => 0,
            VirtualKey.End => count - 1,
            VirtualKey.Enter => Math.Max(0, _selected),
            _ => -1
        };
        if (index < 0) return false;
        Request(index);
        if (_selected >= 0 && Segments.Children[_selected] is Control { FocusState: not FocusState.Keyboard } selected)
            selected.Focus(FocusState.Keyboard);
        return true;
    }

    private void SegmentsResized(object sender, SizeChangedEventArgs args) =>
        Position(_sliding);

    private void Position(bool animate)
    {
        if (_selected < 0 || _selected >= Segments.Children.Count ||
            Segments.Children[_selected] is not RadioButton { ActualWidth: > 0 } button) return;
        var target = button.TransformToVisual(Segments).TransformPoint(default);
        Indicator.Width = button.ActualWidth;
        Indicator.Height = button.ActualHeight;
        var hadTarget = Indicator.Visibility == Visibility.Visible;
        if (hadTarget && target == _target && (_sliding || (Offset.X == target.X && Offset.Y == target.Y))) return;
        _target = target;
        _from = new Point(Offset.X, Offset.Y);
        StopSlide();
        Indicator.Visibility = Visibility.Visible;
        if (!hadTarget || !animate || !IsLoaded || !Settings.AnimationsEnabled || _from == target)
        {
            Offset.X = target.X;
            Offset.Y = target.Y;
            return;
        }
        _sliding = true;
        CompositionTarget.Rendering += SlideFrame;
    }

    private void SlideFrame(object? sender, object args)
    {
        // Start on the first rendered frame, even if the host rebuilt its view synchronously.
        if (_firstFrame == 0) _firstFrame = Stopwatch.GetTimestamp();
        var progress = Math.Min(1, Stopwatch.GetElapsedTime(_firstFrame).TotalMilliseconds / 180);
        var eased = 1 - Math.Pow(1 - progress, 3);
        Offset.X = _from.X + (_target.X - _from.X) * eased;
        Offset.Y = _from.Y + (_target.Y - _from.Y) * eased;
        if (progress >= 1) StopSlide();
    }

    private void StopSlide()
    {
        if (_sliding) CompositionTarget.Rendering -= SlideFrame;
        _sliding = false;
        _firstFrame = 0;
    }
}

// Clicking the current preset can retry a failed hardware write or reopen a collapsed editor.
internal sealed partial class SegmentButton : RadioButton
{
    internal event EventHandler? Reselected;

    protected override void OnToggle()
    {
        if (IsChecked == true) Reselected?.Invoke(this, EventArgs.Empty);
        else base.OnToggle();
    }
}

public sealed class SegmentPanel : Panel
{
    internal bool IsCompact { get; set; }
    internal int Columns { get; private set; }
    private double _height;
    private double _naturalWidth;

    internal static (int Columns, Size Size) MeasureTrack(int count, double width, double height, double limit)
    {
        if (count == 0) return default;
        var columns = double.IsFinite(limit) && limit > 0
            ? (int)Math.Clamp(Math.Floor(limit / width), 1, count) : count;
        if (count is 3 or 4 && columns == count - 1) columns = count / 2;
        var rows = (count + columns - 1) / columns;
        return (columns, new Size(columns * width, rows * (height + 8) - 8));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var limit = availableSize.Width > 0 ? availableSize.Width : double.PositiveInfinity;
        double width = 1;
        _height = 0;
        _naturalWidth = 0;
        foreach (var child in Children)
        {
            child.Measure(new Size(limit, double.PositiveInfinity));
            _naturalWidth += child.DesiredSize.Width;
            width = Math.Max(width, child.DesiredSize.Width);
            _height = Math.Max(_height, child.DesiredSize.Height);
        }
        var layout = MeasureTrack(Children.Count, width, _height, limit);
        // A single long translation need not force short neighbours onto a second row.
        if ((IsCompact || layout.Columns < Children.Count) && _naturalWidth <= limit)
        {
            Columns = Children.Count;
            return new Size(_naturalWidth, _height);
        }
        _naturalWidth = 0;
        Columns = layout.Columns;
        return layout.Size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Columns == 0) return finalSize;
        var extra = Math.Max(0, finalSize.Width - _naturalWidth) / Columns;
        double x = 0;
        for (var i = 0; i < Children.Count; i++)
        {
            if (i % Columns == 0) x = 0;
            var width = extra + (_naturalWidth == 0 ? 0 : Children[i].DesiredSize.Width);
            Children[i].Arrange(new Rect(x, i / Columns * (_height + 8), width, _height));
            x += width;
        }
        return finalSize;
    }
}
