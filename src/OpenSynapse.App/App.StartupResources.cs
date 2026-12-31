using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Markup;
using Microsoft.Windows.ApplicationModel.Resources;
using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.App;

public partial class App
{
    private ResourceManager OpenStartupResources()
    {
        // Native controls open the default PRI independently; XAML and localization must use it too.
        var path = ResourceLoader.GetDefaultResourceFilePath();
        var manager = new ResourceManager(path);
        var map = manager.MainResourceMap;
        if (map.TryGetSubtree("Resources") is null ||
            map.TryGetSubtree("Microsoft.UI.Xaml/Resources") is null ||
            map.TryGetValue("Files/Microsoft.UI.Xaml/Themes/themeresources.xbf") is null ||
            map.TryGetValue("Files/Microsoft.UI.Xaml/Themes/generic.xbf") is null)
            throw new InvalidDataException($"Incomplete WinUI resource index: {path}");

        _diagnosticLog.TryWrite("launch", $"Loading WinUI resources from {Path.GetFileName(path)}.");
        return manager;
    }

    private void InitializeStartupResources()
    {
        try
        {
            ResourceManager manager;
            try { manager = OpenStartupResources(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or COMException)
            {
                // Retry only the read, never a partially initialized Application.
                _diagnosticLog.TryWrite("launch", $"Retrying WinUI resource read (0x{error.HResult:X8}).");
                Thread.Sleep(100);
                manager = OpenStartupResources();
            }
            ResourceManagerRequested += (_, args) => args.CustomResourceManager = manager;
            InitializeComponent();
            AppStrings.Enable(manager);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or COMException or InvalidCastException or XamlParseException or ArgumentException)
        {
            _diagnosticLog.TryWrite(DiagnosticLogLevel.Error, "launch", $"WinUI resource initialization failed: {error}");
            var silent = Environment.GetCommandLineArgs().Contains("--silent", StringComparer.OrdinalIgnoreCase);
#if OPENSYNAPSE_PRIVATE_QA
            silent |= !string.IsNullOrEmpty(TestInstance);
#endif
            if (!silent)
            {
                // No XAML or localized strings are available here.
                var message = AppLanguageSettings.Effective switch
                {
                    AppLanguageSettings.Chinese => "无法加载界面资源。请重新启动 OpenSynapse，若仍然失败，请重新安装。",
                    AppLanguageSettings.TraditionalChinese => "無法載入介面資源。請重新啟動 OpenSynapse，若仍然失敗，請重新安裝。",
                    _ => "OpenSynapse couldn't load its interface. Restart the app. If this continues, reinstall OpenSynapse.",
                };
                MessageBoxW(IntPtr.Zero, $"{message}\n\n0x{error.HResult:X8}", "OpenSynapse", 0x10);
            }
            Environment.Exit(1);
        }
    }
}
