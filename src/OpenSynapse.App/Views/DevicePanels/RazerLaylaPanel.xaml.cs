using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views.DevicePanels;

public sealed partial class RazerLaylaPanel : UserControl
{
    private RazerLaylaViewModel? _model;
    private RazerLaylaMappingRow? _observedRow;
    private bool _synchronizingSelection;
    private bool? _wideEditor;
    private bool? _wideDiagram;

    public string TopButtonLabel => AppStrings.Text("LaylaDiagramTopButton");
    public string DialLabel => AppStrings.Text("LaylaDiagramDial");
    public string SourceButtonLabel => AppStrings.Text("LaylaDiagramSourceButton");
    public string DiagramHelp => AppStrings.Text("LaylaDiagramHelp");
    public string AllGesturesLabel => AppStrings.Text("LaylaAllGestures");
    public string EditorLabel => AppStrings.Text("LaylaMappingEditor");

    public RazerLaylaPanel() => InitializeComponent();

    private void PanelLoaded(object sender, RoutedEventArgs e) => AttachModel();
    private void PanelUnloaded(object sender, RoutedEventArgs e) => DetachModel();
    private void PanelDataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (IsLoaded) AttachModel();
    }

    private void AttachModel()
    {
        DetachModel();
        _model = DataContext as RazerLaylaViewModel;
        if (_model is not null) _model.PropertyChanged += ModelPropertyChanged;
        SynchronizeSelection();
    }

    private void DetachModel()
    {
        if (_model is not null) _model.PropertyChanged -= ModelPropertyChanged;
        if (_observedRow is not null) _observedRow.PropertyChanged -= SelectedRowPropertyChanged;
        _model = null;
        _observedRow = null;
    }

    private void ModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(RazerLaylaViewModel.SelectedRow)) SynchronizeSelection();
    }

    private void SelectedRowPropertyChanged(object? sender, PropertyChangedEventArgs e) => SynchronizeSelection();

    private void SynchronizeSelection()
    {
        if (_synchronizingSelection) return;
        _synchronizingSelection = true;
        try
        {
            var selected = _model?.SelectedRow;
            if (_observedRow is not null) _observedRow.PropertyChanged -= SelectedRowPropertyChanged;
            _observedRow = selected;
            if (_observedRow is not null) _observedRow.PropertyChanged += SelectedRowPropertyChanged;
            foreach (var list in new[] { TopGestures, DialGestures, SourceGestures, AllGestures })
                list.SelectedItem = selected is not null && list.Items.Contains(selected) ? selected : null;
            foreach (var button in new[] { TopPart, ClockwisePart, AnticlockwisePart, SourcePart })
            {
                var rows = button == TopPart ? _model?.TopRows : button == SourcePart ? _model?.SourceRows :
                    _model?.Rows.Where(row => row.Id == button.Tag as string).ToArray();
                var highlighted = selected is not null && rows?.Contains(selected) == true;
                button.BorderBrush = (Brush)Application.Current.Resources[highlighted ? "AccentBrush" : "LineStrongBrush"];
                if (rows is not { Count: > 0 }) continue;
                AutomationProperties.SetName(button, button == TopPart ? TopButtonLabel : button == SourcePart ? SourceButtonLabel : rows[0].Name);
                ToolTipService.SetToolTip(button, string.Join(Environment.NewLine, rows.Select(row => row.Name + ": " + row.SelectedName)));
            }
        }
        finally { _synchronizingSelection = false; }
    }

    private void GestureSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_synchronizingSelection && _model is not null && e.AddedItems.FirstOrDefault() is RazerLaylaMappingRow row)
            _model.SelectedRow = row;
    }

    private void DiagramPartClick(object sender, RoutedEventArgs e)
    {
        if (_model is not null && sender is Button { Tag: string id })
            _model.SelectedRow = _model.Rows.FirstOrDefault(row => row.Id == id);
    }

    private void MappingLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 960;
        if (_wideEditor == wide) return;
        _wideEditor = wide;
        EditorColumn.Width = new(wide ? 288 : 0);
        Grid.SetRow(MappingEditor, wide ? 0 : 1);
        Grid.SetColumn(MappingEditor, wide ? 1 : 0);
        MappingEditor.Margin = new(0, wide ? 0 : 16, 0, 0);
    }

    private void DiagramLayoutSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var wide = e.NewSize.Width >= 620;
        if (_wideDiagram == wide) return;
        _wideDiagram = wide;
        DeviceColumn.Width = wide ? new(224) : new(1, GridUnitType.Star);
        DialColumn.Width = wide ? new(1, GridUnitType.Star) : new(0);
        Grid.SetColumn(DeviceDrawing, wide ? 1 : 0);
        Grid.SetColumnSpan(DeviceDrawing, wide ? 1 : 2);
        Grid.SetRow(TopGroup, wide ? 0 : 1);
        Grid.SetColumn(DialGroup, wide ? 2 : 1);
        Grid.SetRow(DialGroup, wide ? 0 : 1);
        Grid.SetColumn(SourceGroup, wide ? 1 : 0);
        Grid.SetColumnSpan(SourceGroup, wide ? 1 : 2);
        Grid.SetRow(SourceGroup, wide ? 1 : 2);
    }

    private async void ReloadClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerLaylaViewModel pod) await pod.LoadAsync();
    }

    private async void SaveClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerLaylaViewModel pod) await pod.SaveAsync();
    }

    private async void SaveOledClick(object sender, RoutedEventArgs e)
    {
        if (DataContext is RazerLaylaViewModel pod) await pod.ApplyOledAsync();
    }
}
