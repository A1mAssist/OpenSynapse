using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class LightingStudioPage
{
    private void StudioHeaderSizeChanged(object sender, SizeChangedEventArgs e) => UpdateStudioHeaderLayout();

    private void CanvasToolbarSizeChanged(object sender, SizeChangedEventArgs e) => UpdateCanvasToolbarLayout();

    private void UpdateCanvasToolbarLayout()
    {
        if (CanvasToolbar is null || CanvasTools is null || CanvasActions is null ||
            CanvasZoomActions is null || CanvasDeviceActions is null || CanvasToolbar.ActualWidth <= 0) return;
        var available = new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        CanvasTools.Measure(available);
        CanvasZoomActions.Measure(available);
        CanvasDeviceActions.Measure(available);
        var actionWidth = CanvasZoomActions.DesiredSize.Width + CanvasDeviceActions.DesiredSize.Width + CanvasActions.ColumnSpacing;
        var splitActions = actionWidth > CanvasToolbar.ActualWidth;
        CanvasActions.RowSpacing = splitActions ? 8 : 0;
        Grid.SetRow(CanvasDeviceActions, splitActions ? 1 : 0);
        Grid.SetColumn(CanvasDeviceActions, splitActions ? 0 : 1);
        Grid.SetColumnSpan(CanvasDeviceActions, splitActions ? 2 : 1);
        Grid.SetColumnSpan(CanvasZoomActions, splitActions ? 2 : 1);
        // A right-aligned panel wider than its star column clips its first button.
        var narrow = CanvasToolbar.ActualWidth < CanvasTools.DesiredSize.Width +
            actionWidth + CanvasToolbar.ColumnSpacing;
        CanvasToolbar.RowSpacing = narrow ? 8 : 0;
        Grid.SetRow(CanvasActions, narrow ? 1 : 0);
        Grid.SetColumn(CanvasActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(CanvasActions, narrow ? 2 : 1);
        Grid.SetColumnSpan(CanvasTools, narrow ? 2 : 1);
    }

    private void UpdateStudioHeaderLayout()
    {
        if (StudioHeader.ActualWidth <= 0 || StudioActions.Content is not FrameworkElement actions) return;
        var available = new global::Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity);
        actions.Measure(available);
        StudioHeading.Measure(available);
        var narrow = StudioHeader.ActualWidth < StudioHeading.DesiredSize.Width + actions.DesiredSize.Width + 16;
        StudioHeader.RowSpacing = narrow ? 12 : 0;
        Grid.SetRow(StudioActions, narrow ? 1 : 0);
        Grid.SetColumn(StudioActions, narrow ? 0 : 1);
        Grid.SetColumnSpan(StudioActions, narrow ? 2 : 1);
        Grid.SetColumnSpan(StudioHeading, narrow ? 2 : 1);
    }

    private void SetIconButtonLabels()
    {
        SetButtonLabel(ZoomOutButton, "LightingStudioZoomOut", tooltip: true);
        SetButtonLabel(ZoomInButton, "LightingStudioZoomIn", tooltip: true);
        SetButtonLabel(FitViewButton, "LightingStudioFitView", tooltip: true);
        SetButtonLabel(RotateDeviceButton, "LightingStudioRotateDeviceLabel", tooltip: true);
        SetButtonLabel(InspectorToggleButton, "LightingStudioLayerProperties", tooltip: true);
        SetButtonLabel(UndoButton, "LightingStudioUndo", tooltip: true);
        SetButtonLabel(RedoButton, "LightingStudioRedo", tooltip: true);

        SetButtonLabel(OutputScopeButton, "LightingStudioOutputScope", tooltip: true);
        SetButtonLabel(StopButton, "StudioRestoreLighting");
        SetButtonLabel(AddLayerButton, "LightingStudioAdd");
        SetButtonLabel(DuplicateLayerButton, "LightingStudioDuplicate");
        SetButtonLabel(RemoveLayerButton, "LightingStudioRemove");
        SetButtonLabel(GroupLayerButton, "LightingStudioGroup");
        SetButtonLabel(DocumentMenuButton, "LightingStudioDocument");
        SetButtonLabel(SelectAllButton, "LightingStudioSelectAll");
        SetButtonLabel(ApplySelectionButton, "LightingStudioApplySelection");
        SetButtonLabel(ClearSelectionButton, "LightingStudioClearSelection");
        AutomationProperties.SetName(ToolPicker, AppStrings.Text("LightingStudioToolLabel"));
        AutomationProperties.SetName(ZoomPicker, AppStrings.Text("LightingStudioZoomLabel"));
        var regionHint = AppStrings.Text("LightingStudioRegionHint");
        AutomationProperties.SetName(RegionPicker, AppStrings.Text("LightingStudioRegionLabel"));
        ToolTipService.SetToolTip(RegionPicker, regionHint);
        AutomationProperties.SetName(ProjectExpander, AppStrings.Text("LightingStudioProject"));
    }

    private static void SetButtonLabel(Button button, string key, bool tooltip = false)
    {
        var label = AppStrings.Text(key);
        AutomationProperties.SetName(button, label);
        if (tooltip) ToolTipService.SetToolTip(button, label);
    }

    private void ZoomInClick(object sender, RoutedEventArgs e) => DeviceCanvas.ZoomStepUp();

    private void RotateDeviceClick(object sender, RoutedEventArgs e)
    {
        var instanceId = _viewModel?.SelectedDevice?.EffectiveInstanceId;
        if (string.IsNullOrEmpty(instanceId)) return;
        var placed = DeviceCanvas.TryGetPlacement(instanceId, out var left, out var top);
        _viewModel?.RotateSelectedDevice(placed ? left : 5000, placed ? top : 5000);
    }

    private void ZoomOutClick(object sender, RoutedEventArgs e) => DeviceCanvas.ZoomStepDown();

    private void ToggleEditClick(object sender, RoutedEventArgs e)
    {
        _viewModel?.ToggleEditing();
        ApplyEditingState();
        RenderPreview();
    }

    private void SceneCardClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null || sender is not FrameworkElement { DataContext: StudioSceneCard card }) return;
        _viewModel.SelectScene(card.Scene);
        if (_viewModel.IsPlaying != true)
        {
            _viewModel.TogglePlayback();
            UpdatePlayButton();
        }

        _clock.Restart();
        StartPreviewTimer();
        RenderPreview();
    }

    /// <summary>Browse shows devices, canvas, and scenes; editing restores the full editor.</summary>
    internal void ApplyEditingState()
    {
        var editing = _viewModel?.IsEditing == true;
        var visibility = editing ? Visibility.Visible : Visibility.Collapsed;
        ProjectExpander.Visibility = visibility;
        StudioSubtitle.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        SelectedDevicePreview.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        PendingOutputSummary.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        LayerPanel.Visibility = visibility;
        DocumentPanel.Visibility = visibility;
        ToolPicker.Visibility = visibility;
        RotateDeviceButton.Visibility = visibility;
        RotateSeparator.Visibility = visibility;
        InspectorToggleButton.Visibility = visibility;
        InspectorSeparator.Visibility = visibility;
        SelectionActions.Visibility = visibility;
        SetInspectorVisible(editing);
        ScenePanel.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        UpdateStudioHeaderLayout();
        UpdateCanvasToolbarLayout();
        AutomationProperties.SetName(
            EditButton,
            _viewModel?.EditButtonText ?? AppStrings.Text("LightingStudioEdit"));
    }

    private void TogglePlayClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        _viewModel.TogglePlayback();
        UpdatePlayButton();
        if (_viewModel.IsPlaying)
        {
            _clock.Restart();
            StartPreviewTimer();
        }
        else
        {
            _resumePreviewTimer = false;
            _timer.Stop();
            RenderPreview();
        }
    }

    private void UpdatePlayButton()
    {
        var playing = _viewModel?.IsPlaying == true;
        var label = AppStrings.Text(playing ? "StudioPausePreview" : "StudioPreview");
        PlayButtonIcon.Glyph = playing ? "\uE103" : "\uE102";
        PlayButtonLabel.Text = label;
        AutomationProperties.SetName(PlayButton, label);
        PlayButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        UpdateStudioHeaderLayout();
    }

    private async void ApplyClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        _historyTimer.Stop();
        _viewModel.CommitHistory();
        await _viewModel.ApplyAsync(userInitiated: true);
    }

    private async void StopClick(object sender, RoutedEventArgs e)
    {
        if (_viewModel is null) return;
        _resumePreviewTimer = false;
        _timer.Stop();
        await _viewModel.StopAsync();
        UpdatePlayButton();
        RenderPreview();
    }


}
