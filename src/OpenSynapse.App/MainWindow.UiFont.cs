using Microsoft.UI.Xaml;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    internal void RefreshUiFont()
    {
        AppFontService.ApplyToTree(RootLayout);
        _macroEditorWindow?.RefreshUiFont();
        ApplyToWindowContent(_bladeFanCurveWindow);
        ApplyToWindowContent(_presetEditorWindow);
        ApplyToWindowContent(_performanceOverlayWindow);
    }

    private static void ApplyToWindowContent(Window? window)
    {
        if (window?.Content is DependencyObject content)
        {
            AppFontService.ApplyToTree(content);
        }
    }
}
