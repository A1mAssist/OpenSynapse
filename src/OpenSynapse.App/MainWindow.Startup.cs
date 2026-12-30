using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    // Keep the first scan and the watch loop in sequence, but off the shell's critical path.
    private async Task InitializeDevicesAsync(CancellationToken token)
    {
        _viewModel.StartupScanPending = true;
        bool scanned;
        try
        {
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            scanned = await RunStartupScanAsync(token);
        }
        finally
        {
            _viewModel.StartupScanPending = false;
        }
        token.ThrowIfCancellationRequested();
        if (!scanned)
        {
            WindowsHidDiscovery.InvalidateInterfaceCache();
            _viewModel.RazerHid.InvalidateUnresolvedEndpointCache();
            _viewModel.RazerHid.InvalidateKeyboardMappingReplay();
            _viewModel.Refresh.RequestDeviceRefresh("startup-incomplete");
        }
        // A tray session may never load the devices page.
        PrimeDeviceBatteries();
        UpdatePerformanceSamplingState();
        _ = ObserveBackgroundLoopAsync(() => _viewModel.Refresh.RunDeviceWatchLoopAsync(token),
            AppStrings.Text("Text_C2463C0F"));
        _ = ObserveBackgroundLoopAsync(() => _viewModel.Refresh.RunBladeTouchpadWatchLoopAsync(token),
            AppStrings.Text("Text_19D052FF"));
        _viewModel.FullscreenPolling.Start(token);
        _diagnosticLog.TryWrite("launch", scanned ? "Device scan finished." : "Device scan incomplete; retry requested.");
        if (!OverviewLoadFailed)
        {
            try
            {
                SettingsPage.StartStartupUpdateCheck();
                _startupPromptPending = true;
                if (LaunchContent.Visibility == Visibility.Collapsed) TryPromptForStartupUpdate();
            }
            catch (Exception error) when (error is COMException or InvalidCastException or Microsoft.UI.Xaml.Markup.XamlParseException)
            {
                _startupPromptPending = false;
                _diagnosticLog.TryWrite("launch", $"Startup update UI unavailable: {error}");
            }
        }
        // A manual Apply during discovery already owns the output.
        if (_lightingStudioPage?.ViewModel?.HasManualOutput != true) await RestoreAppliedStudioLightingAsync();
    }

    private async Task<bool> RunStartupScanAsync(CancellationToken token)
    {
        using var launchRefresh = CancellationTokenSource.CreateLinkedTokenSource(token);
        launchRefresh.CancelAfter(TimeSpan.FromSeconds(8));
        try
        {
            await _viewModel.Refresh.RefreshDevicesAsync(launchRefresh.Token);
            // The workspace handles cancellation internally; a timed-out scan is still incomplete.
            return !launchRefresh.IsCancellationRequested;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnosticLog.TryWrite("launch", $"Startup scan failed: {exception}");
            return false;
        }
    }
}
