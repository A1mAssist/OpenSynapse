#if DEBUG
using System.Reflection;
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
            ((ushort)0x053E, "Audio Mixer", RazerHeadsetAudioTransport.Mixer053E, (byte)0),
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
                        "qa-no-hardware", productId, label, 64, HasControlInterface: productId == 0x053E, Transport: transport),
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
                    panel.UpdateLayout();
                    var mixerCard = (Border)panel.FindName("MixerControlsCard");
                    var mixerControls = (StackPanel)panel.FindName("MixerControlsContent");
                    if (vm.Mixer053E is { } mixer)
                    {
                        if (mixerCard.Visibility != Visibility.Visible || mixerControls.Visibility != Visibility.Collapsed)
                            throw new InvalidOperationException("Unread mixer controls must stay hidden.");
                        typeof(RazerMixer053EViewModel).GetMethod("ApplyState", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .Invoke(mixer, [new RazerMixer053EState(true, new Version(1, 2), "QA", 1, 50,
                                new(false, false, false, false, false, false, false, false, false, 10, 20, 30, 40), [])]);
                        panel.UpdateLayout();
                        if (mixerControls.Visibility != Visibility.Visible || mixerControls.DataContext != mixer)
                            throw new InvalidOperationException("Ready mixer controls must be visible and bound to the mixer.");
                        mixerCard.StartBringIntoView();
                        status.Text = "PASS Mixer controls hidden before readback / visible after readback";
                        return;
                    }
                    if (mixerCard.Visibility != Visibility.Collapsed || mixerCard.DataContext != vm)
                        throw new InvalidOperationException("Mixer-only controls appeared on a headset.");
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
