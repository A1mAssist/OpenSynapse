#if DEBUG
using System.Reflection;
using System.Xml.Linq;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views.DevicePanels;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public partial class App
{
    private bool TryLaunchDeviceReadbackQa()
    {
        var source = Environment.GetEnvironmentVariable("OPENSSYNAPSE_DEVICE_READBACK_QA");
        if (string.IsNullOrWhiteSpace(source)) return false;
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("OPENSSYNAPSE_UI_TEST_INSTANCE")))
            throw new InvalidOperationException("Device readback QA requires an isolated instance.");
        Resources["BoolToVisibilityConverter"] = new BoolToVisibilityConverter();
        var document = XDocument.Load(source);
        var awPanel = ReadbackPanel(document, "AwBleHeadsetPanel");
        var soundbarPanel = ReadbackPanel(document, null, "{Binding Soundbar}");
        var transport = new ReadbackBleTransport();
        var aw = new RazerAwBleHeadsetViewModel(new("qa", "Kitty BLE", 0x0562),
            _ => Task.FromResult<RazerAwBleHeadsetService?>(new(transport, "qa", TimeSpan.Zero)));
        awPanel.DataContext = aw;
        var soundbar = new LeviathanV2XAudioViewModel(new(new RazerFeatureTransport(), "qa-no-hardware", TimeSpan.Zero));
        soundbarPanel.DataContext = soundbar;
        var audio = new RazerHeadsetAudioViewModel(new("qa-no-hardware", 0x0555, "BlackShark V2 Pro", 64,
            HasControlInterface: false, Transport: RazerHeadsetAudioTransport.Mxic64));
        var audioPanel = new HeadsetAudioPanel { DataContext = audio };
        var keyboard = new RazerKeyboardViewModel(new("qa-no-hardware", 0x0249, "Pro Type", 91, false));
        var content = new StackPanel();
        var status = new TextBlock { Text = "READY", TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "QaDeviceReadbackStatus");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var mode in new[] { "Ready", "Partial", "Unread", "Recovered" })
        {
            var button = new Button { Content = mode };
            AutomationProperties.SetAutomationId(button, "QaDeviceReadback" + mode);
            button.Click += async (_, _) =>
            {
                try
                {
                    transport.Mode = mode;
                    await aw.LoadAsync();
                    var ready = mode is "Ready" or "Recovered";
                    Require(aw.CanRefresh && aw.CanEditGameMode == (mode != "Unread") &&
                        aw.CanEditVolume == ready && aw.CanApplyEqPreset == ready && aw.CanApplyCustomEq == ready &&
                        aw.CanApplyChromaEffect == ready && aw.CanApplyMicCustomEq == ready, "BLE stale availability");
                    Require(aw.BatteryText == (ready ? "77%" : "--"), "BLE stale battery");
                    if (!ready)
                    {
                        var exchanges = transport.Exchanges;
                        await aw.ApplyVolumeAsync();
                        await aw.ApplyCustomEqAsync();
                        await aw.ApplyChromaEffectAsync();
                        Require(exchanges == transport.Exchanges, "Disabled BLE control reached transport");
                    }
                    ReadbackMethod<Action<LeviathanV2XAudioState>>(soundbar, "ApplyState")(
                        new(ready ? LeviathanV2XEqPreset.Custom : null,
                            ready ? new byte[LeviathanV2XProtocol.EqBandCount] : null,
                            ready ? 3 : null, mode == "Unread" ? null : LeviathanV2XInputSource.Usb, null, []));
                    Require(soundbar.CanRefresh && soundbar.CanEditBass == ready &&
                        soundbar.CanEditEqPreset == ready && soundbar.CanEditEqBands == ready, "Soundbar stale availability");
                    if (!ready)
                    {
                        await soundbar.ApplyBassAsync();
                        await soundbar.ApplyEqBandsAsync();
                        Require(!soundbar.HasError, "Disabled soundbar control reached hardware");
                    }
                    var state = new RazerHeadsetAudioState(new Version(1, 2), ready ? (byte)77 : null, null,
                        ready ? (byte)0 : null, ready ? new byte[10] : null, null, null, null, null, null, null, null, []);
                    ReadbackMethod<Action>(audio, "ClearCapabilityFlags")();
                    audio.SetAudioPreviewState(state);
                    content.Children.Clear();
                    content.Children.Add(audioPanel);
                    content.UpdateLayout();
                    Require(audio.EqBandsVisibility == (ready ? Visibility.Visible : Visibility.Collapsed) &&
                        ((FrameworkElement)VisualTreeHelper.GetParent((DependencyObject)audioPanel.FindName("EqPresetGroup"))).Visibility == audio.EqPresetVisibility,
                        "Generic headset retained previous controls");
                    var hasAny = typeof(RazerHeadsetAudioViewModel).GetMethod("HasAnyValue", BindingFlags.NonPublic | BindingFlags.Static)!
                        .CreateDelegate<Func<RazerHeadsetAudioState, bool>>();
                    Require(hasAny(new(null, null, null, null, null, null, null, null, null, null, null, null, [])
                    { GipControls = new Dictionary<RazerGipSetting, int> { [RazerGipSetting.MicBoost] = 1 } }),
                        "GIP-only readback marked failed");
                    ReadbackMethod<Action<RazerKeyboardState>>(keyboard, "ApplyState")(
                        new(null, null, null, null, ready ? true : null, ready ? 1000 : null, []));
                    Require(keyboard.GameModeVisibility == (ready ? Visibility.Visible : Visibility.Collapsed) &&
                        keyboard.PollingVisibility == keyboard.GameModeVisibility, "Keyboard retained previous controls");
                    if (!ready)
                    {
                        await keyboard.ApplyGameModeAsync();
                        await keyboard.ApplyPollingAsync();
                        Require(!keyboard.HasError, "Unread keyboard wrote hardware");
                    }
                    if (mode == "Recovered")
                    {
                        transport.Mode = "Unread";
                        await aw.ApplyVolumeAsync();
                        Require(!aw.CanEdit && aw.CanRefresh, "BLE dead session stayed writable");
                        transport.Mode = mode;
                        await aw.LoadAsync();
                        Require(aw.CanEditVolume, "BLE retry did not restore controls");
                        await using var ap = new RazerApBleHeadsetViewModel(new("qa", "Razer BlackShark V3 Pro", 0x0576));
                        typeof(RazerApBleHeadsetViewModel).GetField("_service", BindingFlags.Instance | BindingFlags.NonPublic)!
                            .SetValue(ap, new RazerApBleHeadsetService(transport, TimeSpan.Zero));
                        await ReadbackMethod<Func<Func<RazerApBleHeadsetService, Task>, CancellationToken, Task>>(ap, "WriteAsync")(
                            _ => Task.FromException(new IOException("QA disconnected")), CancellationToken.None);
                        Require(!ap.CanEdit && ap.CanRefresh && ap.HasError, "AP recovery failure kept a writable session");
                    }
                    content.Children.Clear();
                    content.Children.Add(awPanel);
                    content.UpdateLayout();
                    CheckReadbackBindings(awPanel, aw);
                    status.Text = "PASS " + mode;
                }
                catch (Exception error) { status.Text = "FAIL " + error; }
            };
            buttons.Children.Add(button);
        }
        var soundbarButton = new Button { Content = "Soundbar" };
        AutomationProperties.SetAutomationId(soundbarButton, "QaDeviceReadbackSoundbar");
        soundbarButton.Click += (_, _) =>
        {
            try
            {
                content.Children.Clear();
                content.Children.Add(soundbarPanel);
                content.UpdateLayout();
                CheckReadbackBindings(soundbarPanel, soundbar);
                status.Text = "PASS Soundbar";
            }
            catch (Exception error) { status.Text = "FAIL " + error; }
        };
        buttons.Children.Add(soundbarButton);
        var root = new StackPanel { Padding = new Thickness(24), Spacing = 12,
            Background = (Brush)Resources["CanvasBrush"], Children = { buttons, status, content } };
        _settingAutoApplyQaWindow = new Window { Title = "OpenSynapse Device Readback QA", Content = new ScrollViewer { Content = root } };
        _settingAutoApplyQaWindow.AppWindow.Resize(new global::Windows.Graphics.SizeInt32(1000, 1000));
        _settingAutoApplyQaWindow.Activate();
        return true;
    }

    private static T ReadbackMethod<T>(object instance, string name) where T : Delegate =>
        instance.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.CreateDelegate<T>(instance);

    private static StackPanel ReadbackPanel(XDocument document, string? name, string? context = null)
    {
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var element = new XElement(document.Descendants().Single(e => name is null
            ? (string?)e.Attribute("DataContext") == context : (string?)e.Attribute(x + "Name") == name));
        foreach (var attribute in document.Root!.Attributes().Where(a => a.IsNamespaceDeclaration))
            element.SetAttributeValue(attribute.Name, attribute.Value);
        element.SetAttributeValue("Visibility", "Visible");
        element.Attribute("DataContext")!.Remove();
        foreach (var item in element.Descendants())
        {
            item.Attribute("Click")?.Remove();
            if ((string?)item.Attribute("IsEnabled") is { } binding && binding.StartsWith("{Binding Can"))
                item.SetAttributeValue("Tag", binding[9..^1]);
        }
        return (StackPanel)XamlReader.Load(element.ToString());
    }

    private static void CheckReadbackBindings(DependencyObject parent, object vm)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Control { Tag: string property } control)
                Require(control.IsEnabled == (bool)vm.GetType().GetProperty(property)!.GetValue(vm)!, "Stale binding " + property);
            CheckReadbackBindings(child, vm);
        }
    }

    private sealed class ReadbackBleTransport : IRazerBleTransport, IRazerApBleTransport
    {
        public string Mode { get; set; } = "Unread";
        public int Exchanges { get; private set; }
        public Task<byte[]?> ExchangeAsync(ReadOnlyMemory<byte> frame, TimeSpan timeout, CancellationToken cancellationToken)
        {
            Exchanges++;
            var command = frame.Span[0];
            if (Mode == "Unread" || Mode == "Partial" && command != RazerAwBleProtocol.GameModeGetCommand)
                return Task.FromResult<byte[]?>(null);
            byte[] payload = command switch
            {
                0x21 => [77],
                RazerAwBleProtocol.FirmwareGetCommand => [1, 2, 3, 4],
                RazerAwBleProtocol.SerialGetCommand => [81, 65],
                RazerAwBleProtocol.CustomEqBandsGetCommand or RazerAwBleProtocol.MicCustomEqBandsGetCommand => new byte[10],
                RazerAwBleProtocol.VolumeGetCommand or RazerAwBleProtocol.ChromaBrightnessGetCommand => [50],
                RazerAwBleProtocol.ChromaEffectGetCommand => [1],
                _ => [0],
            };
            return Task.FromResult<byte[]?>(new byte[] { command, 2, (byte)payload.Length }.Concat(payload).ToArray());
        }
        public void Dispose() { }
        Task<RazerApBleResponse?> IRazerApBleTransport.ExchangeAsync(ReadOnlyMemory<byte> frame,
            TimeSpan timeout, CancellationToken cancellationToken) =>
            Task.FromException<RazerApBleResponse?>(new OperationCanceledException("QA recovery read cancelled"));
    }
}
#endif
