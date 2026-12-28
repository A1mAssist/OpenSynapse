using Microsoft.UI.Windowing;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private int _diagnosticsRevision;
    internal bool IsMainWindowVisible => AppWindow.IsVisible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    internal void UpdatePerformanceSamplingState()
    {
        var visible = IsMainWindowVisible;
        _viewModel.MainWindowVisible = visible;
        _devicesPage?.UpdateDevicePolling(visible);
        _lightingStudioPage?.SetPreviewSuspended(!visible || !IsPageCurrent("studio"));
        // Floating windows retain their own sampling needs when the main window is hidden.
        var curveWindowOpen = _bladeFanCurveWindow is not null;
        var overlay = _overlayPreviewSettings ?? _behaviorSettings.GetPerformanceOverlay();
        var overlayOpen = _performanceOverlayEnabled || _overlayEditorOpen;
        var overlayReadouts = overlayOpen && overlay.NeedsBladeReadouts;
        var bladeVisible = visible && IsPageCurrent("devices") && _devicesPage?.IsBladePanelVisible == true;
        _viewModel.Telemetry.SetPerformanceSamplingEnabled(
            (overlayOpen && overlay.NeedsSystemTelemetry) || curveWindowOpen ||
            bladeVisible || (visible && IsPageCurrent("overview") && _viewModel.Home.IsCardVisible("telemetry")));
        _viewModel.Refresh.SetDeviceReadoutSamplingEnabled(
            curveWindowOpen || overlayReadouts ||
            (visible && (IsPageCurrent("devices") || IsPageCurrent("diagnostics"))), bladeVisible);
        var diagnostics = visible && IsPageCurrent("diagnostics");
        if (diagnostics != _viewModel.Refresh.DiagnosticsRebuildEnabled)
        {
            _viewModel.Refresh.SetDiagnosticsRebuildEnabled(diagnostics);
            if (diagnostics)
            {
                _viewModel.Diagnostics.EnsureRazerHidRows();
                _viewModel.Refresh.RequestDiagnosticsSnapshot();
                _ = RetryColdDiagnosticsAsync(++_diagnosticsRevision);
            }
        }
        _viewModel.Refresh.SetDeviceWatchActive(visible || curveWindowOpen || overlayReadouts);
    }
}
