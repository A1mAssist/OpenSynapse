#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.Updates;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App;

public partial class App
{
    // Reuse the stalled-discovery fixture: startup dialogs cannot wait for any hardware.
    private static async Task RunLaunchDialogQaAsync(MainWindow window)
    {
        Directory.CreateDirectory(AppDataPaths.Root);
        var code = 1;
        try
        {
            ReleaseNotes.VerifyReleaseNotes();
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.Move(new(-20000, -20000));
            File.WriteAllText(AppDataPaths.Combine("introduction-v2.done"), "1");
            var seen = AppDataPaths.Combine("release-notes-version.txt");
            if (File.Exists(seen)) throw new InvalidOperationException("Use a fresh QA instance.");
            window.StartHiddenLaunch();
            await Task.Delay(300);
            if (window.AppWindow.IsVisible || File.Exists(seen) || ReleaseNotes.ActiveDialog is not null)
                throw new InvalidOperationException("Hidden startup consumed release notes.");
            window.AppWindow.Show(false);
            await WaitForDialogQaAsync(() => ReleaseNotes.ActiveDialog is not null && File.Exists(seen));
            var dialog = ReleaseNotes.ActiveDialog!;
            await CaptureDialogQaAsync(dialog, "changes");
            var version = (ComboBox)((StackPanel)dialog.Content).Children[0];
            if (version.Items.Count < 2 || version.SelectedIndex != 0 ||
                !version.SelectedItem.ToString()!.StartsWith("v" + File.ReadAllText(seen), StringComparison.Ordinal))
                throw new InvalidOperationException("Wrong current version or missing history.");
            version.SelectedIndex = 1;
            dialog.Hide();
            await WaitForDialogQaAsync(() => ReleaseNotes.ActiveDialog is null);
            if (await ReleaseNotes.TryShowAsync(window.RootLayoutElement.XamlRoot, false, () => true).WaitAsync(TimeSpan.FromSeconds(2)))
                throw new InvalidOperationException("Same-version launch repeated release notes.");
            File.WriteAllText(AppDataPaths.Combine("result.txt"), "PASS " + StartupQaMode);
            code = 0;
        }
        catch (Exception error) { File.WriteAllText(AppDataPaths.Combine("result.txt"), "FAIL " + error); }
        window.Close();
        Environment.Exit(code);
    }

    private static async Task WaitForDialogQaAsync(Func<bool> condition)
    {
        for (var attempt = 0; attempt < 100 && !condition(); attempt++) await Task.Delay(40);
        if (!condition()) throw new TimeoutException("Dialog did not reach its expected state.");
    }

    internal static async Task CaptureDialogQaAsync(ContentDialog dialog, string name)
    {
        await Task.Delay(350);
        var view = (FrameworkElement)dialog.Content;
        while (VisualTreeHelper.GetParent(view) is FrameworkElement parent && parent.ActualWidth < 700)
            view = parent;
        await CaptureElementAsync(view, AppDataPaths.Combine(name + ".png"),
            (int)Math.Ceiling(view.ActualWidth), (int)Math.Ceiling(view.ActualHeight));
    }
}
#endif
