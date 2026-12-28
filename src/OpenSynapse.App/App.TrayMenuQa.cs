#if DEBUG
using Microsoft.UI.Xaml;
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
        try
        {
            var model = await CreateReadmeScreenshotModelAsync();
            _behaviorSettings = AppBehaviorSettings.Load();
            var window = new MainWindow(_behaviorSettings, model, readmeScreenshot: true);
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new(-20000, -20000, ReadmeScreenshotWidth, ReadmeScreenshotHeight));
            window.ApplyReadmeScreenshotAppearance();
            window.AppWindow.Show(false);
            var menu = CreateTrayMenu(model);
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
            await File.WriteAllTextAsync(result, "PASS: on / off / restored; settings persisted, battery retained.");
            menu.CloseMenuHost();
            window.Close();
        }
        catch (Exception error) { await File.WriteAllTextAsync(result, "FAIL " + error); }
        finally { Exit(); }
    }
}

public sealed partial class MainWindow
{
    internal Views.SettingsPage TraySettingsQa => SettingsPage;
}

public sealed partial class TrayMenuWindow
{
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
