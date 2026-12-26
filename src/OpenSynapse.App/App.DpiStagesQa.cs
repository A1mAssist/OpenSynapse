#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Views;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchDpiStagesQa()
    {
        var mode = Environment.GetEnvironmentVariable("OPENSSYNAPSE_DPI_STAGES_QA");
        if (mode is not ("1" or "stages-only")) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("DPI QA requires an isolated instance.");
        var result = Environment.GetEnvironmentVariable("OPENSSYNAPSE_DPI_QA_RESULT");
        if (mode == "1" && result is { Length: > 0 })
        {
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
            {
                try
                {
                    await DevicesPage.VerifyDpiRegressionAsync();
                    await CheckDpiProfileReplayQaAsync();
                    var coverage = await DpiStagesQaFixture.VerifyCatalogAsync();
                    await File.WriteAllTextAsync(result, $"PASS DPI stages; {coverage}");
                }
                catch (Exception error) { await File.WriteAllTextAsync(result, "FAIL " + error); }
                finally { Exit(); }
            });
            return true;
        }
        UnhandledException += (_, args) =>
        {
            Directory.CreateDirectory(OpenSynapse.Core.Storage.AppDataPaths.Root);
            File.WriteAllText(OpenSynapse.Core.Storage.AppDataPaths.Combine("dpi-qa-error.txt"), args.Exception.ToString());
        };
        var content = new ContentControl();
        var viewer = new ScrollViewer { Content = content, Background = (Brush)Resources["CanvasBrush"] };
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse DPI Stages QA", Content = viewer };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1100, 1040));
        if (string.IsNullOrEmpty(result)) _settingAutoApplyQaWindow.Activate();
        else
        {
            var window = _settingAutoApplyQaWindow.AppWindow;
            window.IsShownInSwitchers = false;
            window.Move(new(-20000, -20000));
            window.Show(false);
        }
        _ = LoadAsync();
        return true;

        async Task LoadAsync()
        {
            try
            {
                content.Content = await DevicesPage.CreateDpiStagesQaAsync(mode == "stages-only");
                if (string.IsNullOrEmpty(result)) return;
                await Task.Delay(500);
                viewer.UpdateLayout();
                await CaptureElementAsync(viewer, result + ".png", (int)viewer.ActualWidth, (int)viewer.ActualHeight);
                await File.WriteAllTextAsync(result, "PASS DPI render");
            }
            catch (Exception error)
            {
                if (!string.IsNullOrEmpty(result)) await File.WriteAllTextAsync(result, "FAIL " + error);
                else content.Content = new TextBlock { Text = "FAIL " + error, TextWrapping = TextWrapping.Wrap };
            }
            finally { if (!string.IsNullOrEmpty(result)) Exit(); }
        }
    }
}
#endif
