#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views.DevicePanels;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchPeripheralFirmwareQa()
    {
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_PERIPHERAL_FIRMWARE_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Firmware QA requires an isolated instance.");

        const ushort productId = 0x7FFD;
        var panel = new PeripheralFirmwarePanel();
        var evidence = new TextBlock { TextWrapping = TextWrapping.Wrap, FontFamily = new FontFamily("Consolas") };
        AutomationProperties.SetAutomationId(evidence, "FirmwareQaEvidence");
        var root = new Grid { Padding = new Thickness(24), RowSpacing = 16,
            Background = (Brush)Resources["CanvasBrush"] };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var toolbar = new StackPanel { Spacing = 10 };
        toolbar.Children.Add(new TextBlock { Text = "Peripheral firmware · isolated fake device",
            FontSize = 22, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var buttons = new Grid { ColumnSpacing = 8, RowSpacing = 8 };
        for (var i = 0; i < 4; i++) buttons.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 2; i++) buttons.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        toolbar.Children.Add(buttons);
        toolbar.Children.Add(evidence);
        root.Children.Add(toolbar);
        var scroll = new ScrollViewer { Content = panel, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);
        PeripheralFirmwareViewModel? model = null;
        string? identity = null;
        string scenarioName = "";
        int queries = 0, downloads = 0, launches = 0, reads = 0;
        var scenarioButtons = new List<Button>();

        AddScenario("Long information", "Long", 0, 0);
        AddScenario("Unknown / no package", "Unknown", 0, 1);
        AddScenario("Offline / cached", "Cached", 0, 2);
        AddScenario("Invalid signature", "Signature", 0, 3);
        AddScenario("Version unchanged", "Unchanged", 1, 0);
        AddScenario("Device disconnected", "Disconnected", 1, 1);
        AddScenario("Target reached", "Success", 1, 2);
        AddScenario("Cancel download", "Cancel", 1, 3);

        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Peripheral Firmware QA", Content = root };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1100, 1040));
        _settingAutoApplyQaWindow.Closed += (_, _) =>
        {
            model?.Dispose();
            if (identity is not null) RazerPeripheralFirmwareMaintenance.Find(productId, identity)?.Dispose();
        };
        UnhandledException += (_, args) =>
        {
            Directory.CreateDirectory(OpenSynapse.Core.Storage.AppDataPaths.Root);
            File.WriteAllText(OpenSynapse.Core.Storage.AppDataPaths.Combine("firmware-qa-error.txt"), args.Exception.ToString());
        };
        _settingAutoApplyQaWindow.Activate();
        _ = SelectScenarioAsync("Long");
        return true;

        void AddScenario(string label, string scenario, int row, int column)
        {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Stretch,
                Style = (Style)Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, "FirmwareQa" + scenario);
            button.Click += async (_, _) => await SelectScenarioAsync(scenario);
            Grid.SetRow(button, row);
            Grid.SetColumn(button, column);
            buttons.Children.Add(button);
            scenarioButtons.Add(button);
        }

        async Task SelectScenarioAsync(string scenario)
        {
            if (model is { IsBusy: true } or { IsMaintained: true }) return;
            model?.Dispose();
            identity = "firmware-ui-qa:" + Guid.NewGuid();
            scenarioName = scenario;
            queries = downloads = launches = reads = 0;
            var current = scenario == "Unknown" ? null : "1.0.0";
            var check = Metadata(scenario);
            var liveIdentity = identity;
            model = new PeripheralFirmwareViewModel(productId, liveIdentity, "Razer QA Keyboard", current, _ =>
            {
                reads++;
                UpdateEvidence();
                return Task.FromResult<string?>(scenario switch
                {
                    "Disconnected" => null,
                    "Unchanged" => "1.0.0",
                    _ => "2.0.0",
                });
            }, _ =>
            {
                queries++;
                return Task.FromResult(new RazerPeripheralFirmwareQuery(check, scenario == "Cached",
                    scenario == "Cached" ? "Simulated network timeout; the successful check below is from yesterday." : null));
            }, async (_, progress, token) =>
            {
                downloads++;
                UpdateEvidence();
                for (var percent = 5; percent <= 100; percent += 5)
                {
                    progress.Report(percent);
                    await Task.Delay(scenario == "Cancel" ? 500 : 50, token);
                }
                return scenario == "Signature"
                    ? new(false, Failure: RazerFirmwareInstallFailure.InvalidPackage, Error: "Simulated invalid Authenticode signature.")
                    : new(true, "fake-verified-updater.exe", SourceUrl: check.DownloadUrl, FileSize: 19482542);
            }, _ =>
            {
                launches++;
                UpdateEvidence();
                return new(true);
            });
            model.PropertyChanged += (_, _) => UpdateEvidence();
            panel.DataContext = model;
            UpdateEvidence();
            await model.EnsureCheckedAsync();
        }

        void UpdateEvidence()
        {
            evidence.Text = $"Scenario={scenarioName}  metadata={queries}  downloads={downloads}  launches={launches}  reads={reads}\n" +
                $"Phase={model?.Phase}  maintenance={model?.IsMaintained}  current={model?.CurrentVersionText}";
            var mayChange = model is null || !model.IsBusy && !model.IsMaintained;
            foreach (var button in scenarioButtons) button.IsEnabled = mayChange;
        }

        RazerPeripheralFirmwareCheck Metadata(string scenario) => new(productId, "Razer QA Keyboard",
            scenario == "Unknown" ? null : "1.0.0", "2.0.0", scenario == "Unknown" ? null : 1,
            scenario == "Unknown" ? null : "https://dl.razerzone.com/drivers/QAUpdater.exe",
            "https://mysupport.razer.com/app/answers/detail/a_id/42", "18.58 MB", "2026-12-01",
            scenario == "Long" ?
            [
                "Improves reconnection after extended idle time and preserves the selected profile when the keyboard reconnects. The application continues to show the device-reported version; this demonstration uses an isolated fake device and never communicates with hardware.",
                "Addresses a firmware issue where a receiver could reconnect before the keyboard finished initialization. This long release note checks wrapping, selection, spacing, and the ability to read the entire announcement inside OpenSynapse.",
                "Maintains compatibility with supported wired and wireless modes. Any connection requirements below are fixture metadata supplied to the production information panel. They must remain readable without opening a browser or executing webpage content.",
            ] : ["Improves reconnection after idle and preserves the active profile."])
        {
            ConnectionRequirements = ["Connect the keyboard directly to a USB port.", "Keep the required receiver connected."],
            InstallationSteps = scenario == "Long" ?
            ["1. Connect the keyboard and receiver as required by the official tool.",
                "2. Start the verified official updater and follow the instructions in its window. The tool may show its own progress or launch another process.",
                "3. Wait until the official tool has finished before ending maintenance in OpenSynapse.",
                "4. Reconnect the device when requested and detect the actual firmware version again."] :
            ["1. Follow the official updater instructions.", "2. Finish the tool, reconnect, and detect the actual version."],
            Components = [new("Keyboard", "2.0.0"), new("Receiver", "1.1.0")],
            SourceUrl = "https://fwsdk.razersynapse.com/FW-releases/719/deviceConfig.json",
            CheckedAt = new DateTimeOffset(2026, 12, scenario == "Cached" ? 6 : 7, 12, 0, 0, TimeSpan.Zero),
        };
    }
}
#endif
