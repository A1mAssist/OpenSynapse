#if DEBUG
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App;

internal static class PackLightingQa
{
    internal static async Task RunAsync(ContentControl host, Func<string, Task> capture)
    {
        var pack = DevicePackArchive.Read(DevicePackImportQa.Sample("spectrum"));
        if (!FixtureMouse.Supports(pack) || FixtureMouse.AdmitsLighting(pack.Lighting! with { Order = "RGB" }))
            throw new InvalidOperationException("Light admission");
        foreach (var (order, expectedBytes) in new[] { ("RGB", "010203"), ("GRB", "020103"), ("BGR", "030201") })
        {
            var layout = pack.Lighting! with { Order = order };
            var frame = layout.Encode(new[] { 1, 4, 7, 10 }, static v => new((byte)v, (byte)(v + 1), (byte)(v + 2)));
            if (frame.Length != 12 || Convert.ToHexString(frame, 0, 3) != expectedBytes || frame[3] != frame[0] + 3)
                throw new InvalidOperationException($"Light encoding {order}");
        }
        var doc = ProfileDocument.CreateDefault();
        var saves = 0;
        var endpoints = FixtureMouse.Endpoints(pack);
        using var session = new PackMouseSession(pack, endpoints[0], 1, _ => { });
        using var editor = new PackMouseEditor(session, new(), () => doc, _ => doc.ActiveProfileName, () => default,
            _ => { saves++; return Task.FromResult(true); });
        using var view = new PackMouseViewModel(editor);
        await editor.RefreshAsync();
        var panel = new PackMousePanel { DataContext = view };
        host.Content = panel;
        await capture("lighting");
        var color = (ColorPicker)panel.FindName("LightColor");
        color.Color = global::Windows.UI.Color.FromArgb(255, 12, 84, 160);
        ((Slider)panel.FindName("Intensity")).Value = 93;
        var peer = FrameworkElementAutomationPeer.CreatePeerForElement((Button)panel.FindName("LightApply"));
        ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
        await capture("lighting-edit");
        var expected = new PackStaticColor(12, 84, 160, 93);
        if (saves != 1 || session.Light?.Preset != expected || PackStaticColor.From(doc.Devices.Values.Single().Lighting) != expected)
            throw new InvalidOperationException("Lighting readback or profile");
        var defaults = new PackStaticColor(1, 2, 3, 4);
        session.Light.Set(defaults);
        var coordinator = new DeviceProfileApplyCoordinator([new PackMouseProfileApplier(session, () => true)]);
        async Task Replay(bool lighting) => await coordinator.ApplyAsync(doc, [session.Device], PowerSourceKind.Battery,
            forceLighting: lighting, mouseDpiReplay: MouseDpiReplayKind.Rule);
        await Replay(false);
        if (session.Light.Preset != defaults || color.Color.R != 1) throw new InvalidOperationException("Non-lighting rule wrote or stale color");
        await Replay(true);
        if (session.Light.Preset != expected || color.Color.R != 12 || saves != 1) throw new InvalidOperationException("Lighting replay");
        var owner = new object();
        var apply = (Button)panel.FindName("LightApply");
        if (!session.Light.Acquire(owner) || color.IsEnabled || apply.IsEnabled || session.Light.Set(defaults))
            throw new InvalidOperationException("Static edit during Studio output");
        await capture("studio-owned");
        await Task.Run(() => session.Light.Release(owner));
        await capture("studio-released");
        if (!color.IsEnabled || !apply.IsEnabled || color.Color.R != 12 || session.Light.Preset != expected || saves != 1)
            throw new InvalidOperationException("Static preset not restored on release");
        await PackStudioQa.RunAsync(host, capture, editor);
    }
}
#endif
