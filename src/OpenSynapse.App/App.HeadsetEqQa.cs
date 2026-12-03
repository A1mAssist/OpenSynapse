#if DEBUG
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views.DevicePanels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchHeadsetEqQa()
    {
        if (TryLaunchBlackSharkReadbackQa()) return true;
        if (TryLaunchDeviceReadbackQa()) return true;
        if (Environment.GetEnvironmentVariable("OPENSSYNAPSE_HEADSET_EQ_QA") != "1") return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Headset EQ QA requires an isolated instance.");
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 16,
            Background = (Brush)Resources["CanvasBrush"] };
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaEqResult");
        var panel = new HeadsetAudioPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var (productId, label, transport, selected) in new[]
        {
            ((ushort)0x0555, "BlackShark V2 Pro 2023", RazerHeadsetAudioTransport.Mxic64, (byte)250),
            ((ushort)0x05B6, "Kraken Kitty V3", RazerHeadsetAudioTransport.ValkyrieT3Feature64, (byte)31),
            ((ushort)0x0574, "Barracuda X Chroma", RazerHeadsetAudioTransport.Billie64, (byte)0),
        })
        {
            var button = new Button { Content = label, Style = (Style)Resources["SecondaryButtonStyle"] };
            AutomationProperties.SetAutomationId(button, $"QaEq{productId:X4}");
            button.Click += async (_, _) =>
            {
                try
                {
                    var profile = ProfileDocument.CreateDefault();
                    var vm = new RazerHeadsetAudioViewModel(new RazerHeadsetAudioConnection(
                        "qa-no-hardware", productId, label, 64, HasControlInterface: false, Transport: transport),
                        lighting: productId == 0x0574 ? new RazerHidKrakenViewModel(
                            new RazerHidSpecialLightingService((_, _, _) =>
                                throw new InvalidOperationException("Lighting preview must not write hardware.")),
                            new RazerHidSpecialLightingConnection(0x0574, label,
                                RazerHidSpecialLightingKind.KrakenV4, "qa-barracuda", "qa-no-hardware",
                                null, null, new HashSet<RazerHidLightingEffect>
                                {
                                    RazerHidLightingEffect.Off, RazerHidLightingEffect.Static,
                                    RazerHidLightingEffect.BreathingSingle, RazerHidLightingEffect.Spectrum,
                                    RazerHidLightingEffect.Wave, RazerHidLightingEffect.Custom,
                                }, true, true, null, outputReportLength: 64)) : null,
                        getActiveProfile: () => profile, saveProfileAsync: _ => Task.FromResult(true));
                    vm.SetAudioPreviewState(new RazerHeadsetAudioState(null, null, null, selected,
                        new byte[10],
                        null, null, null, null, null, null, null, []));
                    if (productId == 0x0555) await vm.CheckOnboardEqQaAsync();
                    panel.DataContext = vm;
                    var combo = ((StackPanel)panel.FindName("EqPresetGroup")).Children.OfType<ComboBox>().Single();
                    AutomationProperties.SetAutomationId(combo, "QaEqPresets");
                    panel.UpdateLayout();
                    combo.StartBringIntoView();
                    status.Text = productId == 0x0555 ? "PASS queued bank / signed dB / profile rollback / replay / hardware readback" : "PASS Kitty Custom 31";
                    if (productId == 0x0574)
                    {
                        if (vm.LightingVisibility != Visibility.Visible || vm.Lighting?.Effects.Count != 6)
                            throw new InvalidOperationException("Barracuda lighting card is missing.");
                        status.Text = "PASS Barracuda lighting";
                    }
                }
                catch (Exception error) { status.Text = "FAIL " + error; }
            };
            buttons.Children.Add(button);
        }
        root.Children.Add(buttons);
        root.Children.Add(status);
        root.Children.Add(panel);
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Headset EQ QA", Content = new ScrollViewer { Content = root } };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1000, 900));
        _settingAutoApplyQaWindow.Activate();
        return true;
    }
}
#endif
