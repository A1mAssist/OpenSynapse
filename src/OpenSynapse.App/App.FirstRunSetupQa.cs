#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    private static async Task RunSetupQaAsync(MainWindow window)
    {
        Directory.CreateDirectory(AppDataPaths.Root);
        var code = 1;
        try
        {
            await DeviceComponents.PrepareComponentsQaAsync();
            var marker = AppDataPaths.Combine("introduction-v2.done");
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.Move(new(-20000, -20000));
            window.StartHiddenLaunch();
            await Task.Delay(250);
            if (FirstRunSetup.Active is not null || File.Exists(marker)) throw new InvalidOperationException("Silent setup.");
            window.AppWindow.Show(false);
            await WaitForDialogQaAsync(() => FirstRunSetup.Active is not null);
            var dialog = FirstRunSetup.Active!;
            await CaptureDialogQaAsync(dialog, "welcome");
            await GoAsync("PrimaryButton", "SetupDevices");
            window.ViewModel.StartupScanPending = true;
            await GoAsync("PrimaryButton", "SetupComponents");
            if (((FrameworkElement)dialog.FindName("Waiting")).Visibility != Visibility.Visible)
                throw new InvalidOperationException("Early setup reported a completed scan.");
            window.ViewModel.StartupScanPending = false;
            await WaitForDialogQaAsync(() => ((ComponentPicker)dialog.FindName("Picker")).Visibility == Visibility.Visible);
            await CaptureDialogQaAsync(dialog, "optional");
            var box = DevicesPage.DpiQaDescendants((DependencyObject)dialog.Content).OfType<CheckBox>()
                .First(b => b.DataContext is ComponentOption { Kind: ComponentKind.Filters });
            ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(box).GetPattern(PatternInterface.Toggle)).Toggle();
            await WaitForDialogQaAsync(() => dialog.PrimaryButtonText == AppStrings.FormatText("ComponentsInstall", 1));
            await CaptureDialogQaAsync(dialog, "selected");
            await GoAsync("CloseButton", "SetupPreferences");
            await CaptureDialogQaAsync(dialog, "preferences");
            await GoAsync("SecondaryButton", "SetupComponents");
            if (dialog.PrimaryButtonText != AppStrings.FormatText("ComponentsInstall", 1)) throw new InvalidOperationException("Selection lost.");
            await GoAsync("CloseButton", "SetupPreferences");
            var theme = (SegmentedControl)dialog.FindName("Theme");
            theme.SelectedIndex = (int)AppThemeMode.Light;
            await GoAsync("PrimaryButton", "SetupComplete");
            if (window.BehaviorSettings.GetThemeMode() != AppThemeMode.Light || !AppThemeService.IsLightTheme ||
                DeviceComponents.QaOptions![0].Progress?.Visibility == Visibility.Visible) throw new InvalidOperationException("Preferences or opt-out failed.");
            await CaptureDialogQaAsync(dialog, "complete");
            await GoAsync("PrimaryButton", null);
            await WaitForDialogQaAsync(() => File.Exists(marker));
            window.AppWindow.Hide();
            window.AppWindow.Show(false);
            await Task.Delay(250);
            if (FirstRunSetup.Active is not null || Updates.ReleaseNotes.ActiveDialog is not null ||
                !File.Exists(AppDataPaths.Combine("release-notes-version.txt"))) throw new InvalidOperationException("Repeated setup or missing baseline.");
            File.WriteAllText(AppDataPaths.Combine("result.txt"), "PASS setup");
            code = 0;

            async Task GoAsync(string button, string? expected)
            {
                var root = (DependencyObject)dialog.Content;
                while (VisualTreeHelper.GetParent(root) is { } parent && parent is not ContentDialog) root = parent;
                var control = DevicesPage.DpiQaDescendants(root).OfType<Button>().Single(b => b.Name == button);
                ((IInvokeProvider)FrameworkElementAutomationPeer.CreatePeerForElement(control).GetPattern(PatternInterface.Invoke)).Invoke();
                await WaitForDialogQaAsync(() => expected is null ? FirstRunSetup.Active is null : Equals(dialog.Title, AppStrings.Text(expected)));
            }
        }
        catch (Exception error) { File.WriteAllText(AppDataPaths.Combine("result.txt"), "FAIL " + error); }
        window.Close();
        Environment.Exit(code);
    }
}
#endif
