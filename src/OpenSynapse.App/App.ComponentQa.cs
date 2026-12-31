#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.ViewModels
{
    internal static partial class DeviceComponents
    {
        internal static ComponentOption[]? QaOptions;

        internal static async Task PrepareComponentsQaAsync()
        {
            VerifyBladeAudioComponents();
            var boot = 1u;
            var path = AppDataPaths.Combine("qa-boot.json");
            var store = new DeviceRebootMarkerStore(path, () => boot);
            if (!store.MarkPending(42) || !store.IsPending(42, false)) throw new InvalidOperationException("Missing restart flag.");
            boot++;
            if (store.IsPending(42, false) || !File.Exists(path) || store.IsPending(42) || File.Exists(path))
                throw new InvalidOperationException("Passive reboot check modified the marker.");

            var connected = true;
            var calls = 0;
            var installed = false;
            DownloadProgressState? progress = null;
            var driver = await CheckOptionAsync(ComponentKind.Filters, "Razer Huntsman V3 Pro TKL", () => connected,
                _ => Task.FromResult(new ComponentResult(installed ? ComponentStatus.Installed : ComponentStatus.Missing)),
                async (report, ct) =>
                {
                    report(250, 1000, 150);
                    await Task.Delay(100, ct);
                    report(1000, 1000, 0, true);
                    report(75, 100, 50);
                    if (progress is not { Value: 75, IsIndeterminate: false }) throw new InvalidOperationException("Second download hidden.");
                    installed = ++calls == 2;
                    return new ComponentResult(ComponentStatus.Installed); // First post-check must reject a false success.
                }, default);
            progress = driver.Progress;
            connected = false;
            if ((await driver.Install!(default)).Status != ComponentStatus.Unavailable || calls != 0)
                throw new InvalidOperationException("Disconnected device reached the installer.");
            connected = true;
            QaOptions = [driver,
                new(ComponentKind.Thx, "Razer Nari Ultimate", ComponentStatus.Repair, _ => Task.FromResult(new ComponentResult(ComponentStatus.Restart))),
                new(ComponentKind.Xtu, "Razer Blade 16", ComponentStatus.Missing, _ => throw new InvalidOperationException("Unselected")),
                new(ComponentKind.PawnIo, "Razer Blade 16", ComponentStatus.Missing, Manual: new Uri(CpuPowerLimitWorkspace.PawnIoDownloadUri)),
                new(ComponentKind.Chroma, "RzChromaSDK64.dll", ComponentStatus.Installed)];
            foreach (var kind in Enum.GetValues<ComponentKind>())
                if ((driver with { Kind = kind }).Purpose == "ComponentUse" + kind) throw new InvalidOperationException(kind.ToString());
        }
    }
}

namespace OpenSynapse.App
{
    public partial class App
    {
        private static async Task RunComponentsQaAsync(MainWindow window)
        {
            Directory.CreateDirectory(AppDataPaths.Root);
            var code = 1;
            try
            {
                await DeviceComponents.PrepareComponentsQaAsync();
                window.AppWindow.IsShownInSwitchers = false;
                window.AppWindow.Move(new(-20000, -20000));
                File.WriteAllText(AppDataPaths.Combine("introduction-v2.done"), "1");
                File.WriteAllText(AppDataPaths.Combine("release-notes-version.txt"), "999.0.0");
                window.StartHiddenLaunch();
                window.AppWindow.Show(false);
                await WaitForDialogQaAsync(() => window.CanShowLaunchDialog);
                window.RequestNavigation("components");
                ComponentPicker? Picker() => DevicesPage.DpiQaDescendants(window.RootLayoutElement).OfType<ComponentPicker>().FirstOrDefault();
                await WaitForDialogQaAsync(() => Picker() is { ActualWidth: > 0 });
                var picker = Picker()!;
                await Task.Delay(240);
                var card = (FrameworkElement)picker.Parent;
                await CaptureElementAsync(card, AppDataPaths.Combine("components.png"), (int)card.ActualWidth, (int)card.ActualHeight);
                await VerifyPickerQaAsync(picker);
                File.WriteAllText(AppDataPaths.Combine("result.txt"), "PASS components");
                code = 0;
            }
            catch (Exception error) { File.WriteAllText(AppDataPaths.Combine("result.txt"), "FAIL " + error); }
            window.Close();
            Environment.Exit(code);
        }

        private static async Task VerifyPickerQaAsync(ComponentPicker picker)
        {
            var rows = (ItemsControl)picker.FindName("Rows");
            var action = (Button)picker.FindName("Install");
            var checks = DevicesPage.DpiQaDescendants(rows).OfType<CheckBox>().Where(box => box.Visibility == Visibility.Visible).ToArray();
            if (checks.Length != 3 || checks.Any(box => box.IsChecked != false) || action.IsEnabled ||
                !DevicesPage.DpiQaDescendants(rows).OfType<HyperlinkButton>().Any(button => button.Visibility == Visibility.Visible && button.NavigateUri is not null))
                throw new InvalidOperationException($"Unexpected component controls: {checks.Length}.");
            foreach (var box in checks.Take(2))
                ((IToggleProvider)FrameworkElementAutomationPeer.CreatePeerForElement(box).GetPattern(PatternInterface.Toggle)).Toggle();
            await WaitForDialogQaAsync(() => action.IsEnabled);
            var task = picker.InstallSelectedAsync();
            await picker.InstallSelectedAsync();
            if (!picker.IsInstalling || action.IsEnabled || DeviceComponents.QaOptions![0].Progress?.Value != 25)
                throw new InvalidOperationException("Progress or duplicate install guard failed.");
            await task;
            if (rows.ItemsSource as ComponentOption[] is not [{ Status: ComponentStatus.Failed, Selected: true },
                { Status: ComponentStatus.Restart }, { Status: ComponentStatus.Missing }, ..] || !action.IsEnabled)
                throw new InvalidOperationException("Retry selection or per-item results lost.");
            await picker.InstallSelectedAsync();
            if (rows.ItemsSource as ComponentOption[] is not [{ Status: ComponentStatus.Installed }, ..] || action.IsEnabled || picker.IsInstalling)
                throw new InvalidOperationException("Retry did not settle.");
        }
    }
}
#endif
