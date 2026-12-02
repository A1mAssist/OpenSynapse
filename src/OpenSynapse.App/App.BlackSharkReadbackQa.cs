#if DEBUG
using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchBlackSharkReadbackQa()
    {
        var source = Environment.GetEnvironmentVariable("OPENSSYNAPSE_BLACKSHARK_READBACK_QA");
        if (string.IsNullOrWhiteSpace(source)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Headset readback QA requires an isolated instance.");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var document = XDocument.Load(source);
        var element = new XElement(document.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "BlackSharkPanel"));
        foreach (var attribute in document.Root!.Attributes().Where(a => a.IsNamespaceDeclaration))
            element.SetAttributeValue(attribute.Name, attribute.Value);
        element.SetAttributeValue("Visibility", "Visible");
        element.Attribute("DataContext")!.Remove();
        foreach (var item in element.Descendants())
        {
            item.Attribute("Click")?.Remove();
            if ((string?)item.Attribute("IsEnabled") is { } binding && binding.StartsWith("{Binding CanEdit"))
                item.SetAttributeValue("Tag", binding[9..^1]);
        }
        var panel = (StackPanel)XamlReader.Load(element.ToString());
        var hardware = new BlackSharkEqQaTransport();
        var connection = new BlackSharkHeadsetConnection("qa-no-hardware", 0x0577, "BlackShark V3 Pro", true, 64);
        var profile = ProfileDocument.CreateDefault();
        var vm = new BlackSharkHeadsetViewModel(connection, getProfile: () => profile, saveProfile: _ => Task.FromResult(true))
        {
            OpenService = _ => Task.FromResult(new BlackSharkHeadsetService(connection, hardware)),
        };
        panel.DataContext = vm;
        var apply = typeof(BlackSharkHeadsetViewModel).GetMethod("ApplyState", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Action<BlackSharkHeadsetState>>(vm);
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaReadbackStatus");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        var eqButton = new Button { Content = "EQ" };
        AutomationProperties.SetAutomationId(eqButton, "QaReadEq");
        eqButton.Click += async (_, _) =>
        {
            panel.DataContext = vm;
            await vm.LoadAsync();
            status.Text = vm.CanEditSpeakerEq && hardware.Writes.Count == 0 ? "PASS EQ read" : "FAIL EQ read " + vm.ErrorText;
        };
        buttons.Children.Add(eqButton);
        var editButton = new Button { Content = "31 Hz −5 dB" };
        AutomationProperties.SetAutomationId(editButton, "QaEditEq");
        editButton.Click += (_, _) =>
        {
            panel.DataContext = vm;
            var slider = Controls(panel).OfType<Slider>().Single(c => AutomationProperties.GetAutomationId(c) == "EqBand0");
            slider.Value = -5;
            status.Text = vm.SpeakerEqSlotIndex == 1 && vm.SpeakerEqBands[0].Level == -5 && hardware.Writes.Count == 0
                ? "PASS EQ preview" : "FAIL EQ preview";
        };
        buttons.Children.Add(editButton);
        foreach (var (id, label, state) in new (string, string, BlackSharkHeadsetState)[]
        {
            ("Unread", "未读取", new(null, null, null, null, null, null, null)),
            ("Ready", "读取成功", new(77, false, 4, null, BlackSharkAncMode.Anc, 3, 12)),
            ("Partial", "只读到侧音", new(null, null, 8, null, null, null, null)),
        })
        {
            var button = new Button { Content = label };
            AutomationProperties.SetAutomationId(button, "QaReadback" + id);
            button.Click += async (_, _) =>
            {
                try
                {
                    panel.DataContext = vm;
                    apply(state);
                    panel.UpdateLayout();
                    foreach (var control in Controls(panel).Where(c => c.Tag is string))
                    {
                        var property = typeof(BlackSharkHeadsetViewModel).GetProperty((string)control.Tag)!;
                        Require(control.IsEnabled == (bool)property.GetValue(vm)!, "Stale binding: " + control.Tag);
                    }
                    Require(vm.CanEdit && vm.CanEditSidetone == (state.Sidetone is not null) &&
                        vm.CanEditAnc == (state.AncMode is not null) &&
                        vm.CanEditGameChat == (state.GameChatBalance is not null) && !vm.CanEditThx,
                        "Unread controls were editable.");
                    if (state.Sidetone is null)
                    {
                        await vm.SetSidetoneAsync();
                        await vm.SetAncAsync();
                        await vm.SetGameChatAsync();
                        await vm.SetThxAsync();
                        Require(!vm.HasError && vm.BatteryText == "--" && vm.SidetoneText == "--" && vm.GameChatBalanceText == "--",
                            "Unread values or disabled writes reached hardware.");
                    }
                    status.Text = "PASS " + id;
                }
                catch (Exception error) { status.Text = "FAIL " + error; }
            };
            buttons.Children.Add(button);
        }
        var playback = new Button { Content = "播放路由验收" };
        AutomationProperties.SetAutomationId(playback, "QaBlackSharkPlayback");
        playback.Click += async (_, _) =>
        {
            foreach (var button in buttons.Children.OfType<Button>()) button.IsEnabled = false;
            try
            {
                await CheckPlaybackAsync();
                status.Text = "PASS battery=8 / refresh=read-only / THX-only=live 0 / rollback=THX on + error";
            }
            catch (Exception error) { status.Text = "FAIL " + error.Message; }
            finally { foreach (var button in buttons.Children.OfType<Button>()) button.IsEnabled = true; }
        };
        buttons.Children.Add(playback);
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16,
            Background = (Brush)Resources["CanvasBrush"], Children = { buttons, status, panel } };
        panel.Loaded += (_, _) =>
        {
            var button = Controls(panel).OfType<Button>().Single(c => AutomationProperties.GetAutomationId(c) == "BlackSharkEqApply");
            button.Click += async (_, _) =>
            {
                if (!ReferenceEquals(panel.DataContext, vm)) return;
                await vm.ApplySpeakerEqAsync();
                var eq = profile.Devices.GetValueOrDefault(connection.GetProfileDeviceKey(null))?.Headset?.BlackSharkEq;
                status.Text = !vm.HasError && eq?.ActiveSlot == 3 && eq.Curves[3].Levels[0] == -5 &&
                    eq.Curves[3].Custom && hardware.Gains[3][0] == 0x85 && hardware.Orders[3][3] == 1
                    ? "PASS EQ saved" : "FAIL EQ apply " + vm.ErrorText;
            };
        };
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse BlackShark Readback QA", Content = new ScrollViewer { Content = root } };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1000, 1100));
        _settingAutoApplyQaWindow.Activate();
        return true;

        async Task CheckPlaybackAsync()
        {
            var wire = new BlackSharkEqQaTransport { FirmwareEnabled = 0 };
            var native = new BlackSharkEqQaThx();
            var settings = ProfileDocument.CreateDefault();
            var key = connection.GetProfileDeviceKey(null);
            settings.Devices[key] = new() { Headset = new() { ThxEnabled = true, BlackSharkEq = new() { ActiveSlot = 3 } } };
            settings.OnBattery.Headset.BlackSharkEq = new() { ActiveSlot = 8 };
            var rejectSave = false;
            var saves = 0;
            var sawStereoAtSave = false;
            var model = new BlackSharkHeadsetViewModel(connection, getProfile: () => settings, saveProfile: _ =>
            {
                saves++;
                if (rejectSave) sawStereoAtSave = !native.State.SpatialEnabled && !native.State.EqualizerEnabled && wire.FirmwareEnabled == 1;
                return Task.FromResult(!rejectSave);
            }) { OpenService = _ => Task.FromResult(new BlackSharkHeadsetService(connection, wire, speakerThx: native)) };
            panel.DataContext = model;

            await model.ApplyPersistedProfileAsync(PowerSourceKind.FullPowerAdapter);
            Require(!model.HasError && model.SpeakerEqSlotIndex == 1 && Active() == 3 && model.ThxEnabled &&
                native.State.SelectedPresetId == "music", "AC replay did not select slot 3 / Music: " + model.ErrorText);
            await model.ApplyPersistedProfileAsync(PowerSourceKind.Battery);
            Require(!model.HasError && model.CanEditThx && !model.ThxEnabled && model.SpeakerEqSlotIndex == 2 && Active() == 8 &&
                !native.State.SpatialEnabled && !native.State.EqualizerEnabled && wire.FirmwareEnabled == 1,
                "Battery replay did not select slot 8 / firmware EQ: " + model.ErrorText);

            // Emulate a front-panel change while both the on-screen slot and saved default point elsewhere.
            wire.Orders[8][3] = 0;
            wire.Orders[0][3] = 1;
            wire.Gains[0][0] = 5;
            var hidWrites = wire.Writes.Count;
            var nativeWrites = native.Writes.Count;
            await model.LoadAsync();
            Require(!model.HasError && model.SpeakerEqSlotIndex == 0 && model.SpeakerEqBands[0].Level == 5 && !model.ThxEnabled &&
                wire.Writes.Count == hidWrites && native.Writes.Count == nativeWrites && saves == 0,
                "Refresh did not read slot 0 / +5 dB without writes: " + model.ErrorText);

            // The editor can have an unapplied selection. THX-only must use the playing slot, not either draft or profile.
            model.SpeakerEqSlotIndex = 2;
            model.ThxEnabled = true;
            await model.SetThxAsync();
            Require(!model.HasError && model.ThxEnabled && model.SpeakerEqSlotIndex == 0 && Active() == 0 &&
                native.State.SpatialEnabled && native.State.EqualizerEnabled && native.State.SelectedPresetId == "custom" &&
                native.State.EqualizerBands[0].GainDb == 5 && wire.FirmwareEnabled == 0 &&
                wire.Writes.Skip(hidWrites).Select(frame => frame[10]).SequenceEqual(new byte[] { BlackSharkV3ProProtocol.SetSpeakerEqEnabled }) &&
                settings.Devices[key].Headset.BlackSharkEq?.ActiveSlot == 3 && settings.OnBattery.Headset.BlackSharkEq.ActiveSlot == 8 && saves == 1,
                "THX-only did not route the live curve or changed the saved slot: " + model.ErrorText);

            wire.Orders[0][3] = 0;
            await model.LoadAsync();
            Require(model.CanSelectSpeakerEq && !model.CanEditSpeakerEq && model.SpeakerEqSlotIndex == -1 &&
                model.SpeakerEqBands.Count == 0, "An inactive slot was presented as playing.");
            wire.Orders[0][3] = 1;
            model.SpeakerEqSlotIndex = 1;
            rejectSave = true;
            model.ThxEnabled = false;
            await model.SetThxAsync();
            panel.UpdateLayout();
            var toggle = Controls(panel).OfType<ToggleSwitch>().Single();
            var warning = Controls(panel).OfType<InfoBar>().Single();
            Require(saves == 2 && sawStereoAtSave && settings.Devices[key].Headset.ThxEnabled == true &&
                native.State.SpatialEnabled && native.State.EqualizerEnabled && native.State.EqualizerBands[0].GainDb == 5 && wire.FirmwareEnabled == 0 &&
                toggle.IsOn && model.ThxEnabled && model.SpeakerEqSlotIndex == 0 && Active() == 0 && model.SpeakerEqBands[0].Level == 5 &&
                model.HasError && model.ErrorText == AppStrings.Text("RazerHidSettingProfileSaveFailed") &&
                warning.IsOpen && warning.Message == model.ErrorText && model.OperationStatusText.Length == 0,
                "Save rollback did not show the actual toggle, curve and error together: " + model.ErrorText);

            byte Active() => wire.Orders.Single(entry => entry.Value[3] == 1).Key;
        }

        static IEnumerable<Control> Controls(DependencyObject parent)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Control control) yield return control;
                foreach (var descendant in Controls(child)) yield return descendant;
            }
        }
    }
}
#endif
