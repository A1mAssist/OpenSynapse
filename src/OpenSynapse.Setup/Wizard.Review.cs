#if PREVIEW
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Setup;

public partial class Wizard
{
    private static async Task ReviewAsync(string[] args)
    {
        var folder = args[1];
        ReviewPolicy(folder);
        if (args.Length == 4)
        {
            var msi = MsiPackage.Read(args[2], args[3], typeof(Wizard).Assembly.GetName().Version);
            Require(msi.Code == args[3] && !msi.LegacyClose, "The wizard MSI belongs to this build and scopes its shutdown action");
            var rejected = false;
            try { MsiPackage.Read(args[2], Guid.NewGuid().ToString("B")); }
            catch (InvalidDataException) { rejected = true; }
            Require(rejected, "A different MSI is rejected");
        }
        using (var install = new ReviewWindow(false, false))
        {
            Require(install.Window.FindName("Folder") == null && !install.Window.Intro.IsVisible,
                "Setup does not show the installation path or introduce a location field");
            install.Window.Capture(folder, "wizard-install");
            var operation = install.Window.RunOperationAsync();
            await Task.Delay(1550);
            Require(install.Window.Stop.IsVisible && !install.Window.Form.IsVisible, "Fresh install can be canceled");
            install.Window.Capture(folder, "wizard-running");
            await operation;
            await Task.Delay(750);
            Require(install.Window.Finish.IsEnabled, "The primary action is enabled after completion");
            install.Window.Capture(folder, "wizard-done");
        }

        using (var canceledInstall = new ReviewWindow(false, false))
        {
            var wizard = canceledInstall.Window;
            var operation = wizard.RunOperationAsync();
            wizard.SignalCancellation();
            await operation;
            Require(wizard.Form.IsEnabled && wizard.Status.Text == "已取消。" && wizard._cancel == null,
                "Canceling a fresh install restores the form");
        }

        using (var upgrade = new ReviewWindow(false, true))
        {
            var wizard = upgrade.Window;
            wizard.Capture(folder, "wizard-upgrade");
            wizard.Silent.IsChecked = false;
            wizard.Silent.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(wizard._startupChanged && wizard.Startup.IsChecked == true &&
                wizard._context.SelectedStartup(wizard._startupChanged, true, false) == StartupIntent.On,
                "Changing only silent startup is saved");
            wizard.Startup.IsChecked = false;
            wizard.Startup.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Require(wizard.Silent.IsChecked == false && wizard.Silent.Visibility == Visibility.Hidden &&
                wizard._context.SelectedStartup(true, false, true) == StartupIntent.Off, "Turning startup off also clears silent startup");
            var operation = wizard.RunOperationAsync();
            wizard.Close();
            Require(wizard.IsVisible && wizard.Stop.Visibility == Visibility.Collapsed && !wizard._cancel.IsCancellationRequested,
                "An upgrade cannot be canceled or dismissed once started");
            await operation;
        }

        using (var uninstall = new ReviewWindow(true, false))
        {
            var wizard = uninstall.Window;
            Require(wizard.Keep.IsChecked == true && !wizard._context.DeleteSettings(true), "Uninstall keeps settings by default");
            wizard.Capture(folder, "wizard-uninstall");
            wizard.Keep.IsChecked = false;
            wizard.UpdateDataHint();
            wizard.Capture(folder, "wizard-uninstall-delete");
            wizard._forceFailure = true;
            await wizard.RunOperationAsync();
            Require(wizard.Form.IsVisible && wizard.Form.IsEnabled && wizard.Keep.IsChecked == false && wizard._cancel == null,
                "Failed uninstall restores the form without changing the data option");
            wizard._forceFailure = false;
            var operation = wizard.RunOperationAsync();
            wizard.SignalCancellation();
            await operation;
            Require(wizard.Form.IsVisible && wizard.Form.IsEnabled && wizard.Status.Text == "已取消。" &&
                wizard.Keep.IsChecked == false && wizard._cancel == null,
                "Canceled uninstall returns to confirmation without changing settings");
        }
        var unknown = new WizardContext { Personal = true, Startup = StartupIntent.Unknown };
        Require(unknown.SelectedStartup(false, false, false) == StartupIntent.Unknown, "An unedited unknown startup preference is not overwritten");
        var otherUser = new WizardContext { Personal = false, Uninstall = true };
        Require(!otherUser.DeleteSettings(false), "Settings of a different account cannot be deleted");
        File.WriteAllText(Path.Combine(folder, "wizard.status"), "PASS");
    }

    private static void ReviewPolicy(string folder)
    {
        const string legacy = "msiexec.exe /x {11111111-2222-3333-4444-555555555555}";
        const string quiet = legacy + " /qn";
        Require(MachineUninstall.IsLegacyEntry(MachineUninstall.Folder + "\\", legacy, quiet) &&
            !MachineUninstall.IsLegacyEntry(folder, legacy, quiet) &&
            !MachineUninstall.IsLegacyEntry(MachineUninstall.Folder, MachineUninstall.Executable, quiet) &&
            !MachineUninstall.IsLegacyEntry(MachineUninstall.Folder, legacy, legacy),
            "Updates migrate only the matching legacy machine uninstall command");
        const string root = @"C:\Program Files\OpenSynapse";
        ReviewShutdown(root);
        var version = new Version(1, 8, 3, 0);
        Require(MsiPackage.Blocked(false, root, root + "\\", "A", version, "A", version) != null &&
            MsiPackage.Blocked(false, root, root, "A", version, "B", version) == null &&
            MsiPackage.Blocked(false, root, root, "A", new Version(1, 9, 0), "B", version) != null &&
            MsiPackage.Blocked(false, root, "", "A", version, "B", version) != null &&
            MsiPackage.Blocked(true, root, root, null, null, null, null) != null, "Installation identity and downgrade checks");
        Require(MsiOperation.Arguments(true).Contains("DESKTOPSHORTCUT=1") && !MsiOperation.Arguments(false).Contains("DESKTOP"),
            "Desktop shortcut is opt-in");
        Require(MsiOperation.Respond(false, true, 0x0a000000) == 2 && MsiOperation.Respond(true, true, 0x0a000000) == 0 &&
            MsiOperation.Result(1602, true, null).Canceled && MsiOperation.Result(3010, false, null).Restart &&
            !MsiOperation.Result(1618, false, null).Success, "Real MSI cancellation and restart policy");
        var settings = new Dictionary<string, object>();
        var command = WindowsStartupManager.FormatCommand(root + @"\current\OpenSynapse.App.exe", true);
        Require(UserIntegration.Resolve(command, settings) == StartupIntent.Silent &&
            UserIntegration.Resolve(null, settings) == StartupIntent.Off &&
            UserIntegration.Resolve(123, settings) == StartupIntent.Unknown, "Registration states");
        settings["StartWithWindows"] = true;
        Require(UserIntegration.Resolve(null, settings) == StartupIntent.On, "Reinstall respects saved startup intent");
        var refusedLink = false;
        try { UserIntegration.RequirePlain(FileAttributes.ReparsePoint | FileAttributes.Directory); }
        catch (IOException) { refusedLink = true; }
        Require(refusedLink, "A junction cannot be traversed by setup");
        var fixture = Path.Combine(folder, Guid.NewGuid().ToString("N"));
        File.WriteAllText(fixture, "{\"ThemeMode\":1,\"Keep\":[1,2]}");
        Require(UserIntegration.ReadDesktopShortcut(fixture) != false, "An older install without a saved shortcut choice defaults on upgrade");
        UserIntegration.SaveIntent(fixture, StartupIntent.Unknown, true);
        Require(UserIntegration.ReadDesktopShortcut(fixture) == true && File.ReadAllText(fixture).Contains("ThemeMode"),
            "The desktop preference persists without changing an unknown startup setting");
        UserIntegration.SaveIntent(fixture, StartupIntent.Silent, false);
        Require(UserIntegration.ReadDesktopShortcut(fixture) == false, "An explicit opt-out stays off on later upgrades");
        UserIntegration.SaveIntent(fixture, StartupIntent.Silent);
        Require(File.ReadAllText(fixture).Contains("\"StartSilent\":true"), "Silent startup persists");
        UserIntegration.SaveIntent(fixture, StartupIntent.Off);
        var result = File.ReadAllText(fixture);
        Require(result.Contains("\"StartWithWindows\":false") && result.Contains("\"StartSilent\":false") &&
            result.Contains("\"Keep\":[1,2]"), "Disabling startup leaves unrelated settings intact");
        var move = new UninstallMove(fixture, folder);
        move.StepAside();
        Require(!File.Exists(fixture), "Uninstaller has vacated the installation directory");
        move.ReturnHome();
        Require(File.ReadAllText(fixture) == result, "Canceled uninstall restores the original file");
        File.Delete(fixture);
    }

    private static void ReviewShutdown(string root)
    {
        const string app = "OpenSynapse.App.exe";
        var path = Path.Combine(root, "current", app);
        var other = root + @".Portable\" + app;
        var requests = new List<int>();
        string Run(params SetupShutdown[] scans)
        {
            requests.Clear();
            var queue = new Queue<SetupShutdown>(scans);
            return SetupShutdown.Wait(true, queue.Dequeue, requests.Add, default);
        }

        var live = new SetupShutdown(root, 1, false);
        live.Observe(11, app, path, "--silent", 1);
        live.Observe(12, app, path, "app --macro-agent", 1);
        live.Observe(13, app, path, "app --open-synapse-service", 0);
        var cleanup = new SetupShutdown(root, 1, false);
        cleanup.Observe(14, "OpenSynapse.RecoveryHost.exe", root + @"\current\OpenSynapse.RecoveryHost.exe", "", 1);
        var ready = new SetupShutdown(root, 1, false);
        ready.Observe(15, "OpenSynapse.ChromaBroker.exe", root + @"\current\OpenSynapse.ChromaBroker.exe", "", 0);
        ready.Observe(16, "Update.exe", @"C:\Other\Update.exe", "", 1);
        Require(Run(live, live, cleanup, ready) == null && requests.Count == 1 && requests[0] == 11,
            "Request tray exit once and drain recovery, leaving the service and broker for MSI");
        requests.Clear();
        Require(SetupShutdown.Wait(false, () => live, requests.Add, default) != null && requests.Count == 0,
            "Never signal an unregistered installation");
        var update = new SetupShutdown(root, 1, false);
        update.Observe(11, app, path, "", 1);
        update.Observe(17, "Update.exe", root + @"\Update.exe", "", 0);
        Require(Run(update) != null && requests.Count == 0 && Run(live, update) != null && requests.Count == 1,
            "An updater blocks both initial shutdown and MSI handoff");
        var foreign = new SetupShutdown(root, 1, false);
        foreign.Observe(18, app, other, "", 1);
        Require(Run(foreign) == null && requests.Count == 0, "A portable copy alone never receives the session event");
        foreign.Observe(11, app, path, "", 1);
        Require(Run(foreign) != null && requests.Count == 0, "An ambiguous session cannot receive a broadcast");
        var legacy = new SetupShutdown(root, 1, true);
        legacy.Observe(18, app, other, "", 1);
        Require(Run(legacy) != null && requests.Count == 0, "Never run a legacy name-only action against another copy");
        var remote = new SetupShutdown(root, 1, false);
        remote.Observe(19, app, path, "", 2);
        Require(Run(remote) != null && requests.Count == 0, "A different login session cannot be closed");
        var restarted = new SetupShutdown(root, 1, false);
        restarted.Observe(20, app, path, "", 1);
        Require(Run(live, restarted) != null && requests.Count == 1, "A restarted instance is not signaled again");
    }

    private void Capture(string folder, string name)
    {
        Surface.UpdateLayout();
        var image = new RenderTargetBitmap((int)Surface.ActualWidth, (int)Surface.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
            dc.DrawRectangle(new VisualBrush(Surface), null, new Rect(Surface.RenderSize));
        image.Render(drawing);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(Path.Combine(folder, name + ".png"))) png.Save(stream);
    }

    private static void Require(bool condition, string description)
    {
        if (!condition) throw new InvalidOperationException(description);
    }

    private sealed class ReviewWindow : IDisposable
    {
        public ReviewWindow(bool uninstall, bool upgrade)
        {
            Window = new Wizard(WizardContext.Preview(uninstall, upgrade))
            {
                _review = true, ShowInTaskbar = false, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000
            };
            Window.Show();
            Window.UpdateLayout();
        }

        public Wizard Window { get; }
        public void Dispose() => Window.Close();
    }
}
#endif
