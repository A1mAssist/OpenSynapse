#if DEBUG
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchTrayMenuQa()
    {
        var output = Environment.GetEnvironmentVariable("OPENSSYNAPSE_TRAY_QA_OUT");
        if (string.IsNullOrWhiteSpace(output)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Tray QA requires isolated storage.");
        Directory.CreateDirectory(output);
        _ = VerifyTrayMenuAsync(output);
        return true;
    }

    private async Task VerifyTrayMenuAsync(string output)
    {
        async Task CaptureAsync(FrameworkElement element, string name)
        {
            element.UpdateLayout();
            var scale = ReadmeScreenshotScale / element.XamlRoot.RasterizationScale;
            await CaptureElementAsync(element, Path.Combine(output, name + ".png"),
                (int)Math.Round(element.ActualWidth * scale), (int)Math.Round(element.ActualHeight * scale));
        }

        var result = Path.Combine(output, "result.txt");
        UnhandledException += (_, e) => File.WriteAllText(result, "FAIL " + e.Exception);
        MainWindow? window = null;
        TrayMenuWindow? menu = null;
        string outcome;
        try
        {
            var model = await CreateReadmeScreenshotModelAsync();
            _behaviorSettings = AppBehaviorSettings.Load();
            window = new MainWindow(_behaviorSettings, model, readmeScreenshot: true);
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new(-20000, -20000, ReadmeScreenshotWidth, ReadmeScreenshotHeight));
            window.ApplyReadmeScreenshotAppearance();
            window.AppWindow.Show(false);
            menu = CreateTrayMenu(model);
            await window.NavigateReadmeScreenshotAsync("settings");
            var root = window.ReadmeScreenshotRoot;
            var scale = root.XamlRoot.RasterizationScale;
            window.AppWindow.Resize(new((int)(ReadmeScreenshotWidth * scale), (int)(ReadmeScreenshotHeight * scale)));
            window.AddReadmeScreenshotWindowChrome();
            var toggle = window.TraySettingsQa.ShowTrayPerformanceToggle();
            if (!toggle.IsOn) throw new InvalidOperationException("Tray performance shortcuts must default to on.");
            toggle.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
            foreach (var state in new[] { "on", "off", "restored" })
            {
                var enabled = state != "off";
                toggle.IsOn = enabled;
                var saved = AppBehaviorSettings.Load();
                if (saved.TrayPerformanceModesEnabled != enabled || !saved.TrayBatteryLevelsEnabled)
                    throw new InvalidOperationException($"Incorrect saved tray settings: {state}.");
                var panel = menu.LayoutTrayQa(enabled);
                await Task.Delay(250);
                await CaptureAsync(panel, "menu-" + state);
                if (state != "restored") await CaptureAsync(root, "settings-" + state);
            }
            await menu.VerifyPowerRowQaAsync();
            menu.CloseMenuHost();
            menu = null;
            await window.NavigateReadmeScreenshotAsync("devices");
            await window.VerifyBladePowerUiAsync();
            outcome = "PASS: on / off / restored; settings persisted, battery retained; Blade controls, device panel loading and idle eviction.";
        }
        catch (Exception error) { outcome = "FAIL " + error; }
        try
        {
            menu?.CloseMenuHost();
            if (window is not null) await window.StopTrayQaAsync();
        }
        catch (Exception error) { outcome = "FAIL shutdown: " + error + Environment.NewLine + outcome; }
        if (window is null) Exit();
        else window.Close();
        File.WriteAllText(result, outcome);
    }
}

public sealed partial class MainWindow
{
    internal Views.SettingsPage TraySettingsQa => SettingsPage;

    internal async Task StopTrayQaAsync()
    {
        // Finish pending unbinds and cancellation while the XAML dispatcher still owns the window.
        await NavigateAsync("overview");
        await StopReadmeQaAsync();
        await WaitForNextRenderAsync();
    }

    internal async Task VerifyBladePowerUiAsync()
    {
        var blade = _viewModel.Blade;
        blade.PropertyChanged += OnViewModelPropertyChanged;
        try
        {
            await _devicesPage!.VerifyBladeSectionsQaAsync();
            var live = new RazerDeviceLiveTelemetry(BladePerformanceMode.Balanced, BladeFanMode.Automatic,
                3000, 2620, 2480, null, null, null, false, [], DateTimeOffset.UtcNow)
            {
                BladeSettings = new(65, true, BladeCpuBoostMode.High, BladeGpuBoostMode.Low, null, null, null, null, null),
            };
            blade.ApplyLiveTelemetry(live);
            await Task.Yield();
            if (blade.ChargeLimitText != "65%" || !blade.OneTimeFullChargeEnabled ||
                blade.CpuBoostIndex != 2 || blade.GpuBoostIndex != 0 ||
                _devicesPage.FindName("ChargeLimitCombo") is not Microsoft.UI.Xaml.Controls.ComboBox { SelectedIndex: 3 })
                throw new InvalidOperationException("Blade controls missed a live reading.");

            var device = _viewModel.CurrentDeviceDescriptors.Single(d => DeviceProtocolFamilies.IsBlade(d.ProtocolFamily));
            blade.ApplyLiveTelemetry(live with
            {
                BladeSupport = new(device, System.Collections.Immutable.ImmutableHashSet.Create(CapabilityIds.ChargeLimitGet)),
                BladeSettings = live.BladeSettings with { ChargeLimitPercent = null },
            });
            if (blade.CanSetChargeLimit || blade.ChargeLimitIndex != -1)
                throw new InvalidOperationException("A rejected charge limit remained actionable.");

            blade.PerformancePowerProfileIndex = 3;
            var draft = (blade.PerformanceModeIndex, blade.CpuBoostIndex, blade.GpuBoostIndex);
            blade.ApplyLiveTelemetry(live with { BladePerformanceMode = BladePerformanceMode.Custom,
                BladeSettings = live.BladeSettings with { CpuBoost = BladeCpuBoostMode.Low, GpuBoost = BladeGpuBoostMode.High } });
            if (blade.ConfirmedPerformanceMode != BladePerformanceMode.Custom || blade.PerformancePowerProfileIndex != 3 ||
                draft != (blade.PerformanceModeIndex, blade.CpuBoostIndex, blade.GpuBoostIndex))
                throw new InvalidOperationException("An AC mode change replaced the battery editor.");
        }
        finally { blade.PropertyChanged -= OnViewModelPropertyChanged; }
    }
}

public sealed partial class TrayMenuWindow
{
    internal async Task VerifyPowerRowQaAsync()
    {
        var first = new TaskCompletionSource<bool>();
        VerifyPower = _ => first.Task;
        PopulatePerformanceRows([new(0, "Balanced", "", true), new(1, "HyperBoost", "", false, RequiresPower: true)]);
        var boost = _performanceRows[1];
        var pending = RefreshPerformancePowerAsync();
        if (boost.IsEnabled || !_performanceRows[0].IsEnabled) throw new InvalidOperationException("Unverified tray mode.");
        VerifyPower = _ => Task.FromResult(true);
        await RefreshPerformancePowerAsync();
        first.SetResult(false);
        await pending;
        if (boost != _performanceRows[1] || !boost.IsEnabled) throw new InvalidOperationException("Stale tray power check.");
    }

    internal FrameworkElement LayoutTrayQa(bool enabled)
    {
        // Use the real menu layout without opening a desktop popup or installing its input hooks.
        PopulateMenuRows();
        if ((_performanceRows.Count > 0) != enabled || (PerformancePanel.Visibility == Visibility.Visible) != enabled ||
            PerformanceSeparator.Visibility != PerformancePanel.Visibility || _batteryRows.Count != 1 ||
            _batteryValues[0].Text != "84%" || BatteryPanel.Visibility != Visibility.Visible)
            throw new InvalidOperationException($"Unexpected tray rows (performance={enabled}).");
        var scale = MenuRoot.XamlRoot.RasterizationScale;
        AppWindow.MoveAndResize(new(-20000, -20000, (int)Math.Ceiling(MeasurePanelWidthDip() * scale),
            (int)Math.Ceiling(MeasureContentHeightDip() * scale)));
        AppWindow.Show(false);
        return MenuPanel;
    }
}
#endif
