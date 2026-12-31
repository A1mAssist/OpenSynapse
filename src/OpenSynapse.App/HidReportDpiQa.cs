#if DEBUG
using System.Buffers.Binary;
using Microsoft.UI.Xaml;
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

internal static class HidReportDpiQa
{
    internal const string Sample = "logitech-g502-hid-report";

    internal static async Task RunAsync(ContentControl host, Func<string, Task> capture)
    {
        static void Check(bool valid, string label) { if (!valid) throw new InvalidOperationException("Declarative DPI: " + label); }
        var pack = DevicePackArchive.Read(DevicePackImportQa.Sample(Sample));
        Check(pack.IsOfflineProtocol && pack.Capabilities is { EncodeCurrentDpi: true, WriteDpi: null } &&
            !FixtureMouse.Supports(pack) && !UsbPackMouse.Supports(pack, pack.Matches.Single()), "physical admission");
        DevicePackImportQa.RejectProtocol(Sample, "\"input\": { \"offset\": 5", "\"input\": { \"offset\": 1", "overlap");
        DevicePackImportQa.RejectProtocol(Sample, "\"input\": { \"offset\": 5", "\"input\": { \"offset\": 6", "integer-range");
        DevicePackImportQa.RejectProtocol(Sample, "\"input\":", "\"unused\":", "unknown-field");
        DevicePackImportQa.RejectProtocol(Sample, "\"current-dpi.set\":", "\"unused\":", "unknown-field");
        var codec = (DeclarativeHidProtocol)pack.OfflineProtocol!;
        Check(pack.Fixtures.Any(f => f.Id == "set-rate") && pack.Fixtures.Any(f => f.State?.PollingRate == 1000), "polling wire fixtures");
        DevicePackImportQa.RejectProtocol(Sample, "\"value\":250,\"code\":4", "\"value\":251,\"code\":4", "unsupported-or-duplicate");
        byte[] Unexpected(byte[] _) => throw new InvalidOperationException("Invalid DPI sent a report");
        OfflineMouseQa.Reject(() => codec.ReplayDpiWrite(Unexpected, 1251, 1251), "x");
        OfflineMouseQa.Reject(() => codec.ReplayDpiWrite(Unexpected, 1250, 1200), "x");

        var a = new Wire();
        var b = new Wire();
        var endpoint = ReportReplayMouse.Endpoint(pack, "report-A", a.Exchange);
        using var sibling = new PackMouseSession(pack, ReportReplayMouse.Endpoint(pack, "report-B", b.Exchange), 1, _ => { });
        await sibling.RefreshAsync();
        var doc = ProfileDocument.CreateDefault();
        var store = new ProfileStore(Path.Combine(Path.GetTempPath(), $"hid-dpi-{Guid.NewGuid():N}.json"));
        var saves = 0;
        PackMouseEditor Open(long generation) => new(new(pack, endpoint, generation, _ => { }), new(), () => doc,
            _ => doc.ActiveProfileName, () => PowerSourceKind.Battery, async _ => { await store.SaveAsync(doc.Clone()); saves++; return true; });

        try
        {
            using var editor = Open(1);
            var key = ProfileResolver.GetDeviceKey(editor.Device);
            await editor.RefreshAsync();
            using var vm = new PackMouseViewModel(editor);
            var panel = new PackMousePanel { DataContext = vm };
            host.Content = panel;
            var x = (NumberBox)panel.FindName("AxisX");
            var y = (NumberBox)panel.FindName("AxisY");
            await capture("hid-dpi-before");
            Check(x.IsEnabled && x.Value == 1600 && y.Visibility == Visibility.Collapsed && x.Focus(FocusState.Keyboard), "native scalar editor");
            x.Value = 1250;
            var restore = (CheckBox)panel.FindName("RestoreDpi");
            restore.IsChecked = true;
            var apply = FrameworkElementAutomationPeer.CreatePeerForElement((Button)panel.FindName("ApplyAxes"));
            ((IInvokeProvider)apply.GetPattern(PatternInterface.Invoke)).Invoke();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (vm.IsEditing) await Task.Delay(10, deadline.Token);
            await capture("hid-dpi-saved");
            Check(saves == 1 && a.Dpi == 1250 && editor.State.CurrentDpi == (1250, 1250) && editor.RestoreDpi && restore.IsChecked == true &&
                editor.State.PollingRate == 1000 && a.Trace.TakeLast(6).SequenceEqual(
                    ["10FF0008220100", "10FF12390004E2", "10FF0008220100", "10FF1229000000", "10FF000A806000", "10FF131B000000"]),
                "encoded write then confirmed read and save");
            a.IgnoreWrites = true;
            Check(!await editor.ApplyAsync(editor.BeginEdit(), null, null, dpi: (1500, 1500)) &&
                editor.Session.Uncertain && editor.Session.Error == "PackWriteFailed" && saves == 1 &&
                editor.State.CurrentDpi == (1250, 1250), "ACK followed by stale read must not save");
            a.IgnoreWrites = false;
            var staleEdit = editor.BeginEdit();
            editor.Session.Dispose();
            var count = a.Trace.Count;
            Check(!await editor.ApplyAsync(staleEdit, null, null, dpi: (1400, 1400)) && a.Trace.Count == count, "closed generation wrote");

            doc = await store.LoadAsync();
            Check(doc.Devices[key].Viper is { DpiX: 1250, DpiY: 1250 }, "profile serialized the ACK rather than the confirmed result");
            a.Dpi = 800;
            a.Index = 0x0a;
            using var resumed = Open(2);
            var coordinator = new DeviceProfileApplyCoordinator([new PackMouseProfileApplier(resumed.Session, () => true),
                new PackMouseProfileApplier(sibling, () => true)]);
            var replay = await coordinator.ApplyAsync(doc, [resumed.Device, sibling.Device], PowerSourceKind.Battery,
                mouseDpiReplay: MouseDpiReplayKind.Reconnect);
            Check(replay.Succeeded && resumed.State.CurrentDpi == (1250, 1250) && a.Trace.Contains("10FF0A390004E2") &&
                b.Dpi == 1600 && b.Trace.All(frame => frame is "10FF0008220100" or "10FF1229000000" or "10FF000A806000" or "10FF131B000000") && saves == 1,
                "reconnect did not resolve a fresh index or touched a sibling");
            a.Dpi = 900;
            count = a.Trace.Count;
            await coordinator.ApplyAsync(doc, [resumed.Device], PowerSourceKind.Battery, mouseDpiReplay: MouseDpiReplayKind.Reconnect);
            Check(a.Dpi == 900 && a.Trace.Skip(count).SequenceEqual(
                ["10FF0008220100", "10FF0A29000000", "10FF000A806000", "10FF131B000000"]), "repeated restore");
        }
        finally { File.Delete(store.FilePath); }
    }

    private sealed class Wire
    {
        internal ushort Dpi = 1600;
        internal byte Index = 0x12;
        internal bool IgnoreWrites;
        internal readonly List<string> Trace = [];

        internal byte[] Exchange(byte[] request)
        {
            Trace.Add(Convert.ToHexString(request));
            var response = new byte[20];
            response[0] = 0x11;
            if (request is [0x10, 0xff, 0, 8, 0x22, 1, 0])
            {
                response[4] = Index;
                response[6] = 2;
            }
            else if (request is [0x10, 0xff, 0, 0x0a, 0x80, 0x60, 0]) response[4] = 0x13;
            else if (request is [0x10, 0xff, 0x13, 0x1b, 0, 0, 0]) response[4] = 1;
            else if (request is [0x10, 0xff, var index, 0x29, 0, 0, 0] && index == Index)
                BinaryPrimitives.WriteUInt16BigEndian(response.AsSpan(5), Dpi);
            else if (request is [0x10, 0xff, var feature, 0x39, 0, _, _] && feature == Index)
            {
                if (!IgnoreWrites) Dpi = BinaryPrimitives.ReadUInt16BigEndian(request.AsSpan(5));
                request.AsSpan(5, 2).CopyTo(response.AsSpan(5));
            }
            else throw new InvalidOperationException("Unexpected request: " + Trace[^1]);
            request.AsSpan(1, 3).CopyTo(response.AsSpan(1));
            return response;
        }
    }
}
#endif
