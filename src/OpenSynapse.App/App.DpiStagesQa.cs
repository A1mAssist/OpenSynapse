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
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_DPI_STAGES_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("DPI QA requires an isolated instance.");
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_DPI_QA_RESULT") is { Length: > 0 } result)
        {
            Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread().TryEnqueue(async () =>
            {
                try
                {
                    await DevicesPage.VerifyDpiRegressionAsync();
                    await CheckDpiProfileReplayQaAsync();
                    await File.WriteAllTextAsync(result, "PASS DPI stages");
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
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse DPI Stages QA", Content = new ScrollViewer
        {
            Content = content, Background = (Brush)Resources["CanvasBrush"],
        }};
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1100, 1040));
        _settingAutoApplyQaWindow.Activate();
        _ = LoadAsync();
        return true;

        async Task LoadAsync()
        {
            try { content.Content = await DevicesPage.CreateDpiStagesQaAsync(); }
            catch (Exception error) { content.Content = new TextBlock { Text = "FAIL " + error, TextWrapping = TextWrapping.Wrap }; }
        }
    }
}
#endif
