using Microsoft.UI.Windowing;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    internal bool IsMainWindowVisible => AppWindow.IsVisible &&
        AppWindow.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized };

    internal void UpdatePerformanceSamplingState()
    {
        var visible = IsMainWindowVisible;
        _viewModel.MainWindowVisible = visible;
        _lightingStudioPage?.SetPreviewSuspended(!visible);
        // Floating windows retain their own sampling needs when the main window is hidden.
        var curveWindowOpen = _bladeFanCurveWindow is not null;
        _viewModel.Refresh.SetDeviceWatchActive(visible || curveWindowOpen);
        _viewModel.Telemetry.SetPerformanceSamplingEnabled(
            _performanceOverlayEnabled || curveWindowOpen ||
            (visible &&
             ((IsPageCurrent("overview") && _viewModel.Home.IsCardVisible("telemetry")) ||
              (IsPageCurrent("devices") && _devicesPage?.IsBladePanelVisible == true))));
        _viewModel.Refresh.SetDeviceReadoutSamplingEnabled(
            curveWindowOpen ||
            (visible && (IsPageCurrent("devices") || IsPageCurrent("diagnostics"))));
        _viewModel.Refresh.SetDiagnosticsRebuildEnabled(
            visible && IsPageCurrent("diagnostics"));
    }
}
