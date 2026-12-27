using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using Windows.Foundation;
using Windows.System;
using Windows.UI.ViewManagement;

namespace OpenSynapse.App.Views;

public sealed partial class MappingLayerCapsule : UserControl
{
    private readonly UISettings _settings = new();
    private RazerHidMappingViewModel? _model;
    private int _selected = -1;
    private Point _target;
    private Point _from;
    private long _firstFrame;
    private bool _sliding;

    public MappingLayerCapsule()
    {
        InitializeComponent();
        IsEnabledChanged += (_, _) => Track.Opacity = IsEnabled ? 1 : 0.55;
        Loaded += (_, _) => Position(false);
        Unloaded += (_, _) => StopSlide();
    }

    internal void Bind(RazerHidMappingViewModel? model)
    {
        StopSlide();
        _selected = -1;
        _model = model;
        Segments.Children.Clear();
        Indicator.Visibility = Visibility.Collapsed;
        if (model is null) return;
        foreach (var name in model.LayerNames)
        {
            var button = new RadioButton { Style = (Style)Resources["Segment"], Content = name };
            AutomationProperties.SetName(button, name);
            AutomationProperties.SetAutomationId(button, $"MappingLayer{Segments.Children.Count}");
            Segments.Children.Add(button);
            button.Checked += LayerChecked;
            button.Loaded += (_, _) => Position(false);
        }
        UpdateSelection();
    }

    private void LayerChecked(object sender, RoutedEventArgs args)
    {
        if (_model is null || sender is not RadioButton button) return;
        var index = Segments.Children.IndexOf(button);
        if (index < 0 || index == _selected) return;
        if (IsEnabled && _model.CanRead) _model.LayerIndex = index;
        // A restore or a pending read can reject selection. The VM always wins.
        UpdateSelection();
    }

    internal void UpdateSelection()
    {
        if (_model is null) return;
        var previous = _selected;
        _selected = _model.LayerIndex;
        for (var i = 0; i < Segments.Children.Count; i++)
        {
            var button = (RadioButton)Segments.Children[i];
            button.IsChecked = i == _selected;
            button.IsTabStop = i == _selected;
        }
        if (previous != _selected) Position(previous >= 0);
    }

    private void Navigate(object sender, KeyRoutedEventArgs args)
    {
        args.Handled = NavigateTo(args.Key);
    }

    internal bool NavigateTo(VirtualKey key)
    {
        if (!IsEnabled || _selected < 0) return false;
        var count = Segments.Children.Count;
        var index = key switch
        {
            VirtualKey.Left or VirtualKey.Up => (_selected + count - 1) % count,
            VirtualKey.Right or VirtualKey.Down => (_selected + 1) % count,
            VirtualKey.Home => 0,
            VirtualKey.End => count - 1,
            VirtualKey.Enter => _selected,
            _ => -1
        };
        if (index < 0) return false;
        ((RadioButton)Segments.Children[index]).IsChecked = true;
        if (_selected >= 0) ((RadioButton)Segments.Children[_selected]).Focus(FocusState.Keyboard);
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
        if (!hadTarget || !animate || !_settings.AnimationsEnabled || _from == target)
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
        // The first frame comes after the keyboard redraw, not at the start of the selection handler.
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

public sealed class LayerSegmentPanel : Panel
{
    private int _columns;
    private double _height;
    private double _width;

    internal static (int Columns, Size Size) MeasureTrack(int count, double width, double height, double limit)
    {
        if (count == 0) return default;
        var columns = double.IsFinite(limit) && limit > 0
            ? (int)Math.Clamp(Math.Floor(limit / width), 1, count) : count;
        var rows = (count + columns - 1) / columns;
        return (columns, new Size(columns * width, rows * (height + 8) - 8));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var limit = availableSize.Width > 0 ? availableSize.Width : double.PositiveInfinity;
        _width = 1;
        _height = 32;
        foreach (var child in Children)
        {
            child.Measure(new Size(limit, double.PositiveInfinity));
            _width = Math.Max(_width, child.DesiredSize.Width);
            _height = Math.Max(_height, child.DesiredSize.Height);
        }
        var layout = MeasureTrack(Children.Count, _width, _height, limit);
        _columns = layout.Columns;
        return layout.Size;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (_columns == 0) return finalSize;
        var width = Math.Min(_width, finalSize.Width / _columns);
        for (var i = 0; i < Children.Count; i++)
            Children[i].Arrange(new Rect(i % _columns * width, i / _columns * (_height + 8), width, _height));
        return finalSize;
    }
}
