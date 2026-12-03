#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Views;

namespace OpenSynapse.App;

public partial class App
{
    private Window? _gpuRecoveryQaWindow;

    private bool TryLaunchGpuRecoveryQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_GPU_RECOVERY_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("GPU recovery QA requires an isolated instance.");
        var panel = new GpuRecoveryPanel();
        panel.InitializePreview();
        var root = new StackPanel { Spacing = 16, Padding = new Thickness(24), Background = (Brush)Resources["CanvasBrush"] };
        root.Children.Add(new TextBlock { Text = AppStrings.Text("GpuModeTitle/Text"), FontSize = 24 });
        root.Children.Add(new TextBlock { Text = "QA preview: no hardware operations or settings writes", TextWrapping = TextWrapping.Wrap });
        root.Children.Add(panel);
        _gpuRecoveryQaWindow = new Window { Title = "GPU recovery QA", Content = new ScrollViewer { Content = root } };
        _gpuRecoveryQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(780, 800));
        _gpuRecoveryQaWindow.Activate();
        return true;
    }
}
#endif
