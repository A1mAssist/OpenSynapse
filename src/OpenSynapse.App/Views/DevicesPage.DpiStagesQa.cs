#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    internal static async Task<FrameworkElement> CreateDpiStagesQaAsync(bool stagesOnly)
    {
        var fixture = stagesOnly ? DpiStagesQaFixture.CreateStageOnlyFixture() : new DpiStagesQaFixture(0x00A6);
        await fixture.OpenAsync(stagesOnly ? DpiStagesQaFixture.StageOnlyCapabilities() : null);
        var hidTitle = $"HID · {fixture.Vm.Connection.Definition.DisplayName} · DPI";
        var page = new DevicesPage();
        var dpiCard = page.RazerHidDevicePanel.Children.OfType<Border>()
            .Single(border => ReferenceEquals(border.Child, page.HidDpiAutoApply));
        page.RazerHidDevicePanel.Children.Remove(dpiCard);
        var dpiGroup = new StackPanel { Spacing = page.HidDpiAutoApply.Spacing };
        foreach (var child in page.HidDpiAutoApply.Children.ToArray()[..^1])
        {
            page.HidDpiAutoApply.Children.Remove(child);
            dpiGroup.Children.Add(child);
        }
        dpiCard.Child = dpiGroup;
        dpiCard.DataContext = fixture.Vm;
        var card = page.RazerHidDevicePanel.Children.OfType<Border>()
            .Single(border => ReferenceEquals(border.Child, page.HidDpiStagesAutoApply));
        page.RazerHidDevicePanel.Children.Remove(card);
        // The real inputs stay intact; the isolated helper has no MainWindow lifetime.
        var group = new StackPanel { Name = page.HidDpiStagesAutoApply.Name, Spacing = page.HidDpiStagesAutoApply.Spacing };
        foreach (var child in page.HidDpiStagesAutoApply.Children.ToArray()[..^1])
        {
            page.HidDpiStagesAutoApply.Children.Remove(child);
            group.Children.Add(child);
        }
        card.Child = group;
        card.DataContext = fixture.Vm;
        SettingAutoApply.Attach(dpiGroup, page._mouseApplyQueue, () => fixture.Vm.KeyboardAutoApplyContext,
            () => fixture.Vm.PrepareDpiAutoApply(default));
        page._hidDpiStagesApply = SettingAutoApply.Attach(group, page._mouseApplyQueue, () => fixture.Vm.KeyboardAutoApplyContext,
            () => fixture.Vm.PrepareDpiStagesAutoApply(default));
        var bleFixture = new RazerBleDeviceViewModel.DpiStagesQaFixture();
        await bleFixture.OpenAsync();
        var bleCard = page.BlePanel.Children.OfType<Border>()
            .Single(border => ReferenceEquals(border.Child, page.BleDpiStagesAutoApply));
        page.BlePanel.Children.Remove(bleCard);
        var bleGroup = new StackPanel { Spacing = page.BleDpiStagesAutoApply.Spacing };
        foreach (var child in page.BleDpiStagesAutoApply.Children.ToArray()[..^1])
        {
            page.BleDpiStagesAutoApply.Children.Remove(child);
            bleGroup.Children.Add(child);
        }
        bleCard.Child = bleGroup;
        bleCard.DataContext = bleFixture.Vm;
        bleCard.Visibility = Visibility.Collapsed;
        page._bleDpiStagesApply = SettingAutoApply.Attach(bleGroup, page._mouseApplyQueue, () => bleFixture.Vm,
            () => bleFixture.Vm.PrepareDpiStagesAutoApply(default));
        var showBle = false;
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16 };
        var title = new TextBlock { Text = hidTitle, FontSize = 24 };
        root.Children.Add(title);
        root.Children.Add(dpiCard);
        root.Children.Add(card);
        root.Children.Add(bleCard);
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaDpiResult");
        root.Children.Add(status);
        var buttonRows = new StackPanel { Spacing = 8 };
        root.Children.Add(buttonRows);
        StackPanel? buttons = null;
        Button("QaDpiRead", "检查当前状态", async () =>
        {
            await page._mouseApplyQueue.WhenIdle;
            if (showBle)
            {
                Check(bleFixture.Vm.DpiStages.Count == bleFixture.Transport.Stages.Stages.Count &&
                    bleFixture.Vm.ActiveDpiStage == bleFixture.Transport.Stages.ActiveStage &&
                    bleFixture.Vm.DpiX == bleFixture.Transport.X && bleFixture.Vm.DpiY == bleFixture.Transport.Y,
                    "BLE UI/device state");
                status.Text = $"STATE BLE stages={bleFixture.Vm.DpiStages.Count} active={bleFixture.Vm.ActiveDpiStage} dpi={bleFixture.Transport.X}x{bleFixture.Transport.Y} writes={bleFixture.Transport.Writes}";
                return;
            }
            Check(fixture.Vm.DpiStages.Count == fixture.Transport.Stages.Stages.Count &&
                fixture.Vm.ActiveDpiStage == fixture.Transport.Stages.ActiveStage, "UI/device stages");
            if (stagesOnly) Check(fixture.Transport.LiveReads == 0, "unexpected legacy GET");
            var liveInputs = DpiQaDescendants(dpiGroup).OfType<NumberBox>().ToArray();
            Check(dpiCard.Visibility == Visibility.Visible && liveInputs.Length == 2 &&
                liveInputs.All(input => input.Visibility == Visibility.Visible && input.IsEnabled == fixture.Vm.CanWriteDpi),
                "current X/Y inputs must remain visible and follow write availability");
            Check(liveInputs[0].Value == fixture.Vm.DpiX && liveInputs[1].Value == fixture.Vm.DpiY,
                "current X/Y values must survive capability changes");
            Check(card.Visibility == Visibility.Visible && fixture.Vm.DpiStageRowsVisibility ==
                (fixture.Vm.DpiStagesEnabled ? Visibility.Visible : Visibility.Collapsed), "stage mode visibility");
            if (fixture.Vm.DpiStagesEnabled)
            {
                var inputs = DpiQaDescendants(group).OfType<NumberBox>().ToArray();
                Check(inputs.Length == fixture.Vm.DpiStages.Count * 2, "all DPI inputs must be rendered");
                for (var index = 0; index < inputs.Length; index++)
                {
                    var row = fixture.Vm.DpiStages[index / 2];
                    Check(ReferenceEquals(inputs[index].DataContext, row) &&
                        inputs[index].Value == (index % 2 == 0 ? row.X : row.Y), "rendered DPI input must match its row");
                }
            }
            status.Text = $"STATE HID stages={fixture.Vm.DpiStages.Count} active={fixture.Vm.ActiveDpiStage} dpi={fixture.Transport.X}x{fixture.Transport.Y} writes={fixture.Transport.Writes}";
        });
        Button("QaDpiReopen", "重新打开", async () =>
        {
            if (showBle)
            {
                await bleFixture.OpenAsync();
                bleCard.DataContext = bleFixture.Vm;
                status.Text = "REOPENED BLE";
                return;
            }
            await fixture.ReloadAsync(stagesOnly ? DpiStagesQaFixture.StageOnlyCapabilities() : null);
            dpiCard.DataContext = fixture.Vm;
            card.DataContext = fixture.Vm;
            status.Text = "REOPENED";
        });
        Button("QaDpiUnavailable", "模拟写入不可用", async () =>
        {
            Check(fixture.Vm.DpiStagesEnabled, "enable stages before the live write failure");
            fixture.Transport.FailNext = "live-write-unsupported";
            await fixture.Vm.ApplyDpiAsync();
            Check(!fixture.Vm.CanWriteDpi && !fixture.Vm.CanToggleDpiStages, "unavailable writes must be disabled");
            status.Text = "WRITE UNAVAILABLE";
        });
        Button("QaDpiRescan", "模拟需要重新检测", async () =>
        {
            if (showBle)
            {
                bleFixture.FailSave = bleFixture.FailRollback = true;
                bleFixture.Vm.DpiStages[0].X += 100;
                Check(await bleFixture.Vm.PrepareDpiStagesAutoApply(default)!() is not null &&
                    bleFixture.Vm.DpiRequiresRescan && !bleFixture.Vm.CanToggleDpiStages, "BLE failed rollback disables writes");
                bleFixture.FailSave = bleFixture.FailRollback = false;
                status.Text = "RESCAN REQUIRED BLE";
                return;
            }
            fixture.FailSave = fixture.FailRollback = true;
            fixture.Vm.DpiStages[0].X += 100;
            Check(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is not null && fixture.Vm.RequiresRescan &&
                !fixture.Vm.CanWriteDpi && !fixture.Vm.CanWriteDpiStages, "rescan must disable DPI writes");
            fixture.FailSave = fixture.FailRollback = false;
            status.Text = "RESCAN REQUIRED";
        });
        Button("QaDpiRegression", "运行回归", async () =>
        {
            status.Text = "RUNNING";
            await VerifyDpiRegressionAsync();
            status.Text = "PASS HID + BLE: editing, active DPI, metadata, memory, isolation, rollback, retry";
        });
        Button("QaDpiTransport", "切换 HID / BLE", async () =>
        {
            await page._mouseApplyQueue.WhenIdle;
            showBle = !showBle;
            dpiCard.Visibility = card.Visibility = showBle ? Visibility.Collapsed : Visibility.Visible;
            bleCard.Visibility = showBle ? Visibility.Visible : Visibility.Collapsed;
            title.Text = showBle ? "BLE · Protocol 30 · DPI" : hidTitle;
            status.Text = showBle ? "READY BLE" : "READY HID";
        });
        Localized.RefreshTree(root);
        return root;

        void Button(string id, string text, Func<Task> action)
        {
            if (buttons is null || buttons.Children.Count == 3)
            {
                buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8 };
                buttonRows.Children.Add(buttons);
            }
            var button = new Button { Content = text, Style = (Style)Application.Current.Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, id);
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                try { await action(); }
                catch (Exception error) { status.Text = "FAIL " + error; }
                finally { button.IsEnabled = true; }
            };
            buttons.Children.Add(button);
        }
    }

    internal static async Task VerifyDpiRegressionAsync()
    {
        VerifyFeatureFrames();
        VerifyFeatureTransportWireData();
        await VerifyFeatureEndpointLifetimeAsync();
        VerifyFamilyContracts();
        await VerifyReadProbeAdmissionAsync();
        VerifyStandardHidCommands();
        VerifyMappingWireData();
        await VerifyProtocol40WireDataAsync();
        VerifyProtocol25WireData();
        VerifyGipDialectData();
        await VerifyOnboardMacroWireDataAsync();
        VerifyBle30WireData();
        VerifyAudioBleWireData();
        VerifyHeadsetWireData();
        VerifyLeviathanWireData();
        VerifyMixerWireData();
        VerifyAudioFeatureWireData();
        VerifyMxicWireData();
        await VerifyDuplexSessionAsync();
        VerifyMakoXWireData();
        VerifyKrakenWireData();
        VerifyVideoWireData();
        VerifyBlackSharkWireData();
        VerifyLaylaWireData();
        VerifyKrystalWireData();
        VerifyWristRestWireData();
        VerifyGamepadWireData();
        VerifyPairingWireData();
        VerifyHapticsWireData();
        VerifyOledWireData();
        VerifyAnalogWireData();
        VerifyMouseExtrasWireData();
        VerifyMiscWireData();
        VerifyViperWireData();
        VerifyLegacyMouseWireData();
        VerifyKeyboardWireData();
        VerifyP2WireData();
        VerifyArgbWireData();
        VerifyMatrixWireData();
        VerifyChromaWireData();
        VerifyBladeThermalWireData();
        VerifyThermalAccessoryWireData();
        VerifyAccessoryWireData();
        VerifyBladeWireData();
        VerifyScalarDpi();
        VerifyIndexedDpi();
        VerifyPollingWireData();
        foreach (var pid in new ushort[] { 0x00A5, 0x00A6, 0x00D7 })
        {
            await VerifyDpiStageEditsAsync(pid);
            await VerifyDpiStagesAsync(pid);
        }
        await DpiStagesQaFixture.VerifyStageOnlyReadAsync();
        await DpiStagesQaFixture.VerifyPhysicalDpiAsync();
        await RazerBleDeviceViewModel.VerifyDpiStageEditsAsync();
    }

    private static void VerifyPollingWireData()
    {
        var catalog = RazerHidDeviceCatalog.BuiltIn;
        var stock = catalog.Find(0x1532, 0x00DF)!;
        var accelerated = RazerMousePollingPolicy.ForConnection(stock, 0x00B3);
        Check(!RazerHidMouseProtocol.PrefersHighRate(stock) && stock.PollingRates.SequenceEqual([125, 500, 1000]) &&
            RazerHidMouseProtocol.PrefersHighRate(accelerated) && accelerated.PollingRates.SequenceEqual([125, 500, 1000, 2000, 4000, 8000]) &&
            Convert.ToHexString(RazerHidMouseProtocol.GetPollingRate(accelerated, 4).Report, 6, 5) == "0200C00100" &&
            Convert.ToHexString(RazerHidMouseProtocol.SetPollingRate(accelerated, 4000, 4).Single().Report, 6, 5) == "0200400102",
            "stock vs accelerated SE endpoint and fixed high-rate profile");
        Check(ReferenceEquals(RazerMousePollingPolicy.ForConnection(stock, 0x00A4, "VID_1532&PID_00DF"), stock) &&
            RazerMousePollingPolicy.ForConnection(accelerated, 0x00CF).PollingRates.SequenceEqual(stock.PollingRates) &&
            RazerMousePollingPolicy.ForConnection(stock.WithPollingRates([500, 1000, 2000, 4000]), 0x00F1).PollingRates.Max() == 4000 &&
            RazerMousePollingPolicy.ForConnection(catalog.Find(0x1532, 0x00A2)!, 0x00B3).PollingRates.Count == 0,
            "endpoint priority, ordinary receiver, declared ceiling and read-only mouse");
        var legacy = catalog.Find(0x1532, 0x00A6)!.WithPollingRates([100, 125, 200, 250, 333, 500, 1000]);
        var high = catalog.Find(0x1532, 0x00C5)!.WithPollingRates([125, 250, 500, 1000, 2000, 4000, 8000]);
        Verify(legacy, false, [(1, 1000), (2, 500), (3, 333), (4, 250), (5, 200), (8, 125), (10, 100)]);
        Verify(high, true, [(1, 8000), (2, 4000), (4, 2000), (8, 1000), (16, 500), (32, 250), (64, 125)]);

        static void Verify(RazerHidDeviceDefinition device, bool isHigh, (byte Code, int Hz)[] vectors)
        {
            var index = RazerFeatureReport.ArgumentsOffset + (isHigh ? 1 : 0);
            var response = new byte[RazerFeatureReport.Length];
            response[1] = 2;
            response[6] = 1;
            foreach (var (code, hz) in vectors)
            {
                response[index] = code;
                response[89] = RazerFeatureReport.CalculateCrc(response);
                Check(RazerHidMouseProtocol.ParsePollingRate(response, isHigh) == hz &&
                    RazerHidMouseProtocol.SetPollingRate(device, hz, useHighRate: isHigh).All(frame => frame.Report[index] == code),
                    $"polling wire data {isHigh}/{hz}");
            }
            response[index] = 0;
            response[89] = RazerFeatureReport.CalculateCrc(response);
            try { RazerHidMouseProtocol.ParsePollingRate(response, isHigh); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Unknown polling code accepted");
        }
    }

    private static async Task VerifyDpiStageEditsAsync(ushort pid)
    {
        var fixture = new DpiStagesQaFixture(pid);
        await fixture.OpenAsync();
        IMouseDpiStageEditor editor = fixture.Vm;
        var oldRow = fixture.Vm.DpiStages[0];
        while (fixture.Vm.DpiStages.Count < 5)
        {
            Check(editor.AddDpiStage(), "add stage");
            await ApplyAsync();
            Check(fixture.Transport.X == 400 && fixture.Vm.ActiveDpiStage == 1, "adding must keep active DPI");
        }
        Check(!fixture.Vm.CanAddDpiStage && !editor.AddDpiStage(), "sixth stage rejected");
        Check(!editor.SelectDpiStage(oldRow) && !editor.RemoveDpiStage(oldRow), "stale stage accepted");
        for (var index = 0; index < 5; index++)
        {
            fixture.Vm.DpiStages[index].X = (index + 1) * 400;
            fixture.Vm.DpiStages[index].Y = (index + 1) * 400 + 50;
        }
        Check(editor.SelectDpiStage(fixture.Vm.DpiStages[2]), "select through the shared editor");
        await ApplyAsync();
        Check(editor.RemoveDpiStage(fixture.Vm.DpiStages[0]), "remove preceding stage");
        await ApplyAsync();
        Check(fixture.Vm.ActiveDpiStage == 2 && fixture.Transport.X == 1200, "removing an earlier stage keeps sensitivity");
        Check(editor.RemoveDpiStage(fixture.Vm.DpiStages[^1]), "remove later stage");
        await ApplyAsync();
        Check(fixture.Vm.ActiveDpiStage == 2 && fixture.Transport.X == 1200, "removing a later stage keeps sensitivity");
        Check(editor.RemoveDpiStage(fixture.Vm.DpiStages[1]), "remove active stage");
        await ApplyAsync();
        Check(fixture.Vm.ActiveDpiStage == 1 && fixture.Transport.X == 800, "active deletion chooses previous");
        Check(editor.RemoveDpiStage(fixture.Vm.DpiStages[0]), "remove first active stage");
        await ApplyAsync();
        Check(fixture.Vm.ActiveDpiStage == 1 && fixture.Transport.X == 1600 &&
            !fixture.Vm.CanRemoveDpiStage && !editor.RemoveDpiStage(fixture.Vm.DpiStages[0]),
            "first active deletion chooses next and last stage cannot be deleted");
        await fixture.Vm.DisposeAsync();

        async Task ApplyAsync()
        {
            Check(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is null, "edit stage apply");
            Check(fixture.Saved.ActiveStage == fixture.Transport.Stages.ActiveStage &&
                fixture.Saved.Stages.Select(stage => (stage.Number, stage.X, stage.Y, stage.Z))
                .SequenceEqual(fixture.Transport.Stages.Stages.Select(stage => (stage.Number, stage.X, stage.Y, stage.Z))) &&
                fixture.Saved.Stages.Select(stage => (int)stage.Number).SequenceEqual(Enumerable.Range(1, fixture.Saved.Stages.Count)) &&
                fixture.Saved.Stages.All(stage => stage.Z == 71), "saved indices and metadata");
        }
    }

    private static async Task VerifyDpiStagesAsync(ushort pid)
    {
        var fixture = new DpiStagesQaFixture(pid);
        await fixture.OpenAsync();
        Check(fixture.Transport.Writes == 0 && fixture.Vm.PrepareDpiStagesAutoApply(default) is null, "opening must not write");
        fixture.Vm.DpiStagesEnabled = true;
        await ApplyAsync();
        Check(fixture.Transport.Stages.Stages.Count == 5 && fixture.Transport.X == 400, "enable preserves current DPI");
        fixture.Vm.DpiStages[2].X = 1750;
        fixture.Vm.DpiStages[2].Y = 1850;
        fixture.Vm.ActiveDpiStage = 3;
        await ApplyAsync();
        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        Check(fixture.Transport.Stages.Stages.Count == 1 && fixture.Transport.X == 1750 && fixture.Transport.Y == 1850, "disable preserves active DPI");
        await fixture.ReloadAsync();
        Check(!fixture.Vm.DpiStagesEnabled, "disabled mode persists");
        fixture.Vm.DpiStagesEnabled = true;
        await ApplyAsync();
        Check(fixture.Vm.ActiveDpiStage == 3 && fixture.Vm.DpiStages[2].X == 1750 && fixture.Vm.DpiStages[2].Y == 1850,
            "reopening restores custom table and active stage");
        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        fixture.Vm.DpiX = 2100;
        fixture.Vm.DpiY = 2200;
        Check(await fixture.Vm.PrepareDpiAutoApply(default)!() is null, "single-stage live DPI apply");
        Check(fixture.Transport.Stages.Stages.Single().X == 2100 && fixture.Saved.Stages.Single().X == 2100, "single-stage replay keeps new DPI");
        await fixture.ReloadAsync();
        fixture.Vm.DpiStagesEnabled = true;
        await ApplyAsync();
        Check(fixture.Vm.ActiveDpiStage == 3 && fixture.Vm.DpiStages[2].X == 2100 && fixture.Vm.DpiStages[1].X == 800,
            "enable keeps edited live DPI and other saved stages");

        fixture.FailSave = true;
        fixture.Vm.DpiStagesEnabled = false;
        Check(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is not null, "save failure reported");
        Check(fixture.Vm.DpiStagesEnabled && fixture.Transport.Stages.Stages.Count == 5 && fixture.Saved.Stages.Count == 5, "save failure rollback");
        fixture.FailSave = false;
        foreach (var failure in new[] { "stage-write", "stage-readback", "live-write", "live-readback" })
        {
            fixture.Transport.FailNext = failure;
            fixture.Vm.DpiStagesEnabled = false;
            var retry = fixture.Vm.PrepareDpiStagesAutoApply(default)!;
            Check(await retry() is not null, failure + " reported");
            Check(fixture.Vm.DpiStagesEnabled && fixture.Transport.Stages.Stages.Count == 5 &&
                fixture.Transport.X == 2100 && fixture.Saved.Stages.Count == 5, failure + " rollback");
            Check(await retry() is null && !fixture.Vm.DpiStagesEnabled, failure + " retry");
            fixture.Vm.DpiStagesEnabled = true;
            await ApplyAsync();
        }

        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        fixture.Vm.DpiStagesEnabled = true;
        await ApplyAsync();
        fixture.Vm.DpiStages[0].X = 2100;
        fixture.Vm.DpiStages[0].Y = 2200;
        await ApplyAsync();
        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        await fixture.ReloadAsync();
        fixture.Vm.DpiStagesEnabled = true;
        Check(fixture.Vm.ActiveDpiStage == 3, "duplicate sensitivity must preserve the remembered active stage");
        await ApplyAsync();
        fixture.Vm.DpiStagesEnabled = false;
        await ApplyAsync();
        fixture.Vm.DpiStagesEnabled = true;
        var pending = fixture.Vm.PrepareDpiStagesAutoApply(default)!;
        var writes = fixture.Transport.Writes;
        fixture.Document = ProfileDocument.CreateDefault();
        Check(await pending() is not null && fixture.Transport.Writes == writes, "queued edit must not cross profiles");
        await fixture.OpenAsync();
        fixture.Vm.DpiStagesEnabled = true;
        Check(fixture.Vm.DpiStages[2].X == 1600, "new profile must not inherit another profile's remembered stages");
        fixture.FailSave = true;
        fixture.FailRollback = true;
        Check(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is not null &&
            fixture.Vm.RequiresRescan && !fixture.Vm.CanToggleDpiStages && !fixture.Vm.CanWriteDpiStages,
            "failed rollback must require a fresh device read");
        Check(fixture.Vm.DpiVisibility == Visibility.Visible && fixture.Vm.DpiWriteVisibility == Visibility.Visible &&
            fixture.Vm.DpiStagesVisibility == Visibility.Visible && fixture.Vm.DpiStagesWriteVisibility == Visibility.Visible,
            "rescan must retain supported DPI controls");
        await fixture.Vm.DisposeAsync();

        async Task ApplyAsync() => Check(await fixture.Vm.PrepareDpiStagesAutoApply(default)!() is null, "stage apply");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static IEnumerable<DependencyObject> DpiQaDescendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in DpiQaDescendants(child)) yield return descendant;
        }
    }
}
#endif
