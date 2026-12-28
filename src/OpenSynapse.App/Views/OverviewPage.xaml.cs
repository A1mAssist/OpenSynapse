using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.ComponentModel;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.Views;

public sealed partial class OverviewPage : UserControl
{
    internal event Action<object>? DeviceRequested;
    internal event Action? VisibilityChanged;
    private MainViewModel? _viewModel;
    private bool _stackCards;

    public OverviewPage()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => AttachViewModel();
        SizeChanged += (_, _) =>
        {
            var stack = ActualWidth < 800;
            if (_stackCards == stack) return;
            _stackCards = stack;
            ApplyLayout();
        };
    }

    internal FrameworkElement TelemetrySection => SystemTelemetrySection;

    internal void ScrollToTop() => PageScrollViewer.ChangeView(
        0, 0, null, disableAnimation: true);

    internal void RefreshLayout()
    {
        if (_viewModel is null) return;
        _viewModel.Home.SetDevices(_viewModel.HomeDevices);
        SyncPerformanceState();
        ApplyLayout();
    }

    private void SyncPerformanceState()
    {
        if (_viewModel is null) return;
        var canCycle = _viewModel.Blade.CanWritePerformanceMode;
        _viewModel.Home.SetPerformanceState(
            canCycle ? _viewModel.Blade.PerformanceModeText : string.Empty,
            canCycle ? _viewModel.ActivePowerSourceText : string.Empty,
            canCycle);
    }

    private void AttachViewModel()
    {
        if (ReferenceEquals(_viewModel, DataContext)) return;
        if (_viewModel is not null)
        {
            _viewModel.Home.PropertyChanged -= HomeChanged;
            _viewModel.PropertyChanged -= ViewModelChanged;
            _viewModel.DeviceRules.PropertyChanged -= ApplicationSwitchingChanged;
            _viewModel.Blade.PropertyChanged -= BladeChanged;
            _viewModel.Telemetry.PropertyChanged -= CpuReadingsChanged;
        }
        _viewModel = DataContext as MainViewModel;
        RefreshCpuReadings();
        if (_viewModel is null) return;
        _viewModel.Home.PropertyChanged += HomeChanged;
        _viewModel.PropertyChanged += ViewModelChanged;
        _viewModel.DeviceRules.PropertyChanged += ApplicationSwitchingChanged;
        _viewModel.Blade.PropertyChanged += BladeChanged;
        _viewModel.Telemetry.PropertyChanged += CpuReadingsChanged;
        _viewModel.Home.UpdateApplicationSwitching(_viewModel.DeviceRules.Enabled);
        RefreshLayout();
    }

    private void CpuReadingsChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is null or "" or nameof(TelemetryWorkspace.CpuSensorText)) RefreshCpuReadings();
    }

    private void RefreshCpuReadings()
    {
        var values = _viewModel?.Telemetry.CpuReadings ?? default;
        var changed = false;
        Set(VoltageCell, CpuVoltage, values.Voltage);
        Set(HottestCell, CpuHottest, values.Hottest);
        Set(PerformanceCell, CpuPerformance, values.Performance);
        Set(EfficientCell, CpuEfficient, values.Efficient);
        Set(PptCell, CpuPpt, values.Ppt);
        if (changed) ArrangeCpuMetrics();

        void Set(StackPanel cell, TextBlock field, string? value)
        {
            var visibility = value is null ? Visibility.Collapsed : Visibility.Visible;
            if (field.Text != (value ?? "")) field.Text = value ?? "";
            if (cell.Visibility == visibility) return;
            cell.Visibility = visibility;
            changed = true;
        }
    }

    private void CpuMetricsResized(object sender, SizeChangedEventArgs args)
    {
        if (args.PreviousSize.Width != args.NewSize.Width) ArrangeCpuMetrics();
    }

    private void ArrangeCpuMetrics()
    {
        if (CpuMetrics.ActualWidth <= 0) return;
        var cells = CpuMetrics.Children.OfType<FrameworkElement>().Where(child => child.Visibility == Visibility.Visible).ToArray();
        var capacity = Math.Max(1, (int)((CpuMetrics.ActualWidth + 12) / 108));
        var rows = (cells.Length + capacity - 1) / capacity;
        var columns = (cells.Length + rows - 1) / rows;
        while (CpuMetrics.ColumnDefinitions.Count < columns) CpuMetrics.ColumnDefinitions.Add(new ColumnDefinition());
        while (CpuMetrics.ColumnDefinitions.Count > columns) CpuMetrics.ColumnDefinitions.RemoveAt(columns);
        while (CpuMetrics.RowDefinitions.Count < rows) CpuMetrics.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (CpuMetrics.RowDefinitions.Count > rows) CpuMetrics.RowDefinitions.RemoveAt(rows);
        for (var i = 0; i < cells.Length; i++)
        {
            Grid.SetColumn(cells[i], i % columns);
            Grid.SetRow(cells[i], i / columns);
        }
    }

    private void BladeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (Visibility == Visibility.Visible &&
            args.PropertyName is null or "" or nameof(BladeWorkspace.PerformanceModeText) or nameof(BladeWorkspace.CanWritePerformanceMode))
            SyncPerformanceState();
    }

    private void HomeChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (Visibility == Visibility.Visible &&
            args.PropertyName is nameof(HomeWorkspace.CardOrder) or nameof(HomeWorkspace.IsEditing)) ApplyLayout();
    }

    private void ApplicationSwitchingChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_viewModel is not null) _viewModel.Home.UpdateApplicationSwitching(_viewModel.DeviceRules.Enabled);
    }

    private void ViewModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_viewModel is null || Visibility != Visibility.Visible) return;
        if (args.PropertyName is null or nameof(MainViewModel.DeviceSelectorItems)) _viewModel.Home.SetDevices(_viewModel.HomeDevices);
        if (args.PropertyName is null or nameof(MainViewModel.ActivePowerSourceText)) SyncPerformanceState();
    }

    private void ApplyLayout()
    {
        if (_viewModel is null) return;
        var home = _viewModel.Home;
        var cards = new[] { StatusSection, DevicesSection, QuickActionsSection, ProfilesSection, SystemTelemetrySection };
        HomeEditorPanel.Visibility = home.EditorVisibility;
        HomeCardsPanel.Visibility = home.BrowseVisibility;
        foreach (var card in cards)
        {
            var visibility = home.IsCardVisible((string)card.Tag) ? Visibility.Visible : Visibility.Collapsed;
            if (card.Visibility != visibility) card.Visibility = visibility;
            if (!HomeCardsPanel.Children.Contains(card)) HomeCardsPanel.Children.Add(card);
        }

        var visibleCards = home.CardOrder.Select(id => cards.Single(card => (string)card.Tag == id))
            .Where(card => card.Visibility == Visibility.Visible)
            .ToArray();

        var placements = new List<(FrameworkElement Card, int Row, int Column, int Span)>();
        var row = 0;
        var column = 0;
        for (var index = 0; index < visibleCards.Length; index++)
        {
            var card = visibleCards[index];
            if ((string)card.Tag == "telemetry")
            {
                placements.Add((card, row, 0, 2));
                row++;
                column = 0;
            }
            else
            {
                // A card with no neighbour in its row takes the whole width instead
                // of leaving half the page empty.
                var alone = _stackCards || column == 0 &&
                    (index + 1 >= visibleCards.Length || (string)visibleCards[index + 1].Tag == "telemetry");
                placements.Add((card, row, column, alone ? 2 : 1));
                if (alone)
                {
                    row++;
                    column = 0;
                }
                else
                {
                    column++;
                    if (column == 2)
                    {
                        row++;
                        column = 0;
                    }
                }
            }
        }

        var rowCount = placements.Count == 0 ? 0 : placements.Max(item => item.Row) + 1;
        while (HomeCardsPanel.RowDefinitions.Count < rowCount)
            HomeCardsPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        while (HomeCardsPanel.RowDefinitions.Count > rowCount)
            HomeCardsPanel.RowDefinitions.RemoveAt(HomeCardsPanel.RowDefinitions.Count - 1);

        foreach (var (card, cardRow, cardColumn, cardSpan) in placements)
        {
            if (Grid.GetRow(card) != cardRow) Grid.SetRow(card, cardRow);
            if (Grid.GetColumn(card) != cardColumn) Grid.SetColumn(card, cardColumn);
            if (Grid.GetColumnSpan(card) != cardSpan) Grid.SetColumnSpan(card, cardSpan);
        }
        VisibilityChanged?.Invoke();
    }

    private void ConnectedDeviceCardClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: { } source })
        {
            DeviceRequested?.Invoke(source);
        }
    }

    private void CancelHomeClick(object sender, RoutedEventArgs e) => _viewModel?.Home.CancelEdit();
    private async void SaveHomeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel) await viewModel.Home.SaveEditAsync();
    }

    private async void ResetHomeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel) await viewModel.Home.ResetAsync();
    }

    private static HomeCardEditorRow? Row(object sender) =>
        (sender as FrameworkElement)?.DataContext as HomeCardEditorRow;

    private void MoveHomeCardUpClick(object sender, RoutedEventArgs e)
    {
        if (Row(sender) is { } row) _viewModel?.Home.Move(row, -1);
    }

    private void MoveHomeCardDownClick(object sender, RoutedEventArgs e)
    {
        if (Row(sender) is { } row) _viewModel?.Home.Move(row, 1);
    }

    private void PinHomeCardClick(object sender, RoutedEventArgs e)
    {
        if (Row(sender) is { } row) _viewModel?.Home.Pin(row);
    }

    private async void CyclePerformanceModeClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel) await viewModel.Blade.CyclePerformanceModeAsync();
    }

    private async void OpenStudioClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is { } viewModel) await viewModel.Home.InvokeQuickActionAsync(HomeLayoutSettings.OpenStudio);
    }
}
