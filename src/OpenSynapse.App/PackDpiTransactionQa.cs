#if DEBUG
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

internal static class PackDpiTransactionQa
{
    internal static async Task RunAsync(ContentControl host, Func<string, Task> capture)
    {
        static void Check(bool ok, string reason) { if (!ok) throw new InvalidOperationException(reason); }
        foreach (var model in new[] { "dual", "xy", "ack" })
        {
            var pack = DevicePackArchive.Read(DevicePackImportQa.Sample(model));
            Check(FixtureMouse.Supports(pack), "DPI model admission: " + model);
            var wire = new DualMouse();
            var endpoint = FixtureMouse.Endpoints(pack).Single() with { Open = () => wire };
            using var session = new PackMouseSession(pack, endpoint, 1, _ => { });
            var doc = ProfileDocument.CreateDefault();
            var saves = 0;
            using var editor = new PackMouseEditor(session, new(), () => doc, _ => doc.ActiveProfileName,
                () => default, _ => { saves++; return Task.FromResult(true); });
            await editor.RefreshAsync();
            using var row = new PackMouseViewModel(editor);
            var panel = new PackMousePanel { DataContext = row };
            host.Content = panel;
            await capture(model);
            var x = (NumberBox)panel.FindName("AxisX");
            var y = (NumberBox)panel.FindName("AxisY");
            Check(x.IsEnabled && (model == "ack" ? double.IsNaN(x.Value) : x.Value == 800) && x.Focus(FocusState.Keyboard), "Axis baseline");
            x.Value = 1250;
            y.Value = 1750;
            ((CheckBox)panel.FindName("RestoreDpi")).IsChecked = model == "xy";
            var peer = FrameworkElementAutomationPeer.CreatePeerForElement((Button)panel.FindName("ApplyAxes"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            await capture(model + "-edited");
            Check(wire.Dpi == (1250, 1750) && saves == 1 && doc.Devices.Values.Single().Viper is
                { DpiX: 1250, DpiY: 1750, DpiStages: null } && !wire.Trace.Any(item => item.StartsWith("table:")),
                "Independent XY write: " + string.Join(',', wire.Trace));
            Check((await session.ApplyAsync(null, null, "qa", () => true, default, (1251, 1750))).Error == "PackIncompatible", "Bad DPI step");
            if (model == "ack")
            {
                await PackMouseReplayQa.CheckAckReplayAsync(pack, doc);
                Check(session.State.CurrentDpi is null && session.Error == "PackAck" &&
                    (await session.ApplyAsync(null, null, "qa", () => true, default, (1300, 1500))).Status == ProfileSettingApplyStatus.AppliedUnverified,
                    "ACK presented as measured DPI");
                wire.Acknowledge = () => throw new TimeoutException();
                Check((await session.ApplyAsync(null, null, "qa", () => true, default, (1300, 1550))).Status == ProfileSettingApplyStatus.Failed &&
                    session.Closed && session.Uncertain, "Unacknowledged timeout");
            }
            if (model == "xy")
            {
                var store = new ProfileStore(Path.Combine(Path.GetTempPath(), $"xy-{Guid.NewGuid():N}.json"));
                try
                {
                    await store.SaveAsync(doc.Clone());
                    doc = await store.LoadAsync();
                }
                finally { File.Delete(store.FilePath); }
                Check(editor.RestoreDpi, "Slot consent did not survive profile storage");
                async Task Resume(MouseDpiReplayKind source, int slot, bool enabled)
                {
                    wire.Trace.Clear();
                    wire.Slot = slot;
                    wire.Dpi = (800, 800);
                    using var fresh = new PackMouseSession(pack, endpoint, 2, _ => { });
                    await fresh.RefreshAsync();
                    var coordinator = new DeviceProfileApplyCoordinator([new PackMouseProfileApplier(fresh, () => true)]);
                    await coordinator.ApplyAsync(doc, [fresh.Device], PowerSourceKind.Battery, mouseDpiReplay: source);
                    Check(wire.Dpi == (enabled ? (1250, 1750) : (800, 800)), "Volatile restore consent");
                    wire.Dpi = (900, 900);
                    wire.Slot = 1;
                    await coordinator.ApplyAsync(doc, [fresh.Device], PowerSourceKind.Battery, mouseDpiReplay: MouseDpiReplayKind.Reconnect);
                    Check(wire.Dpi == (900, 900) && wire.Trace.Count(item => item.StartsWith("dpi:")) == (enabled ? 1 : 0),
                        "Physical change overwritten during ordinary refresh");
                }
                foreach (var source in new[] { MouseDpiReplayKind.Wake, MouseDpiReplayKind.Startup })
                {
                    await Resume(source, 1, true);
                    await Resume(source, 2, false);
                }
                var extras = doc.Devices.Values.Single().Extras;
                extras[PackMouseProfileApplier.RestoreKey] = new() { Kind = "bool", Value = "true" };
                Check(!editor.RestoreDpi, "Legacy consent silently widened");
                await Resume(MouseDpiReplayKind.Reconnect, 1, false);
                Check(await editor.ApplyAsync(editor.BeginEdit(), null, null, dpi: (1250, 1750), restore: true) &&
                    editor.RestoreDpi, "Could not confirm the current slot");
                await Resume(MouseDpiReplayKind.Reconnect, 1, true);
                extras.Clear();
                await Resume(MouseDpiReplayKind.Wake, 1, false);
            }
            if (model != "dual") continue;
            var target = session.State.Stages! with { ActiveStage = 2 };
            wire.Trace.Clear();
            wire.Acknowledge = () => false;
            Check(!await editor.ApplyAsync(editor.BeginEdit(), target, null) && saves == 1 && session.Error == "PackRestored" &&
                session.State is { Stages.ActiveStage: 1, CurrentDpi: (1250, 1750) } &&
                wire.Trace.SequenceEqual(["read", "table:2", "read", "dpi:1200:1600", "read", "table:1", "read"]), "Compensation");
            foreach (var accepted in new[] { false, true })
            {
                wire.Trace.Clear();
                wire.Acknowledge = () => { wire.IgnoreWrites = true; return accepted; };
                var next = accepted ? target with { ActiveStage = 1 } : target;
                Check(!await editor.ApplyAsync(editor.BeginEdit(), next, null) && saves == 1 && session.Uncertain &&
                    session.Error == "PackWriteFailed" && !editor.CanWrite && session.State.Stages!.ActiveStage == next.ActiveStage &&
                    wire.Dpi == (1250, 1750), "Unconfirmed DPI marked restored");
                string[] expected = accepted
                    ? ["read", "table:1", "read", "dpi:800:800", "read"]
                    : ["read", "table:2", "read", "dpi:1200:1600", "read", "table:1", "read"];
                Check(!await editor.ApplyAsync(editor.BeginEdit(), next, null) && saves == 1 && wire.Trace.SequenceEqual(expected),
                    "Blind rollback after ACK or blind retry after failed compensation");
                wire.IgnoreWrites = false;
                await editor.RefreshAsync();
                Check(editor.CanWrite && session.Error is null, "Read did not recover the transaction");
            }
            wire.Acknowledge = null;
            Check(await editor.ApplyAsync(editor.BeginEdit(), target, null) && saves == 2 && wire.Dpi == (1200, 1600), "Second phase");
            wire.Acknowledge = () => { wire.Slot++; return false; };
            wire.Trace.Clear();
            Check(!await editor.ApplyAsync(editor.BeginEdit(), target with { ActiveStage = 1 }, null) && session.Uncertain &&
                saves == 2 && !wire.Trace.Contains("table:2"), "Cross-slot rollback");
        }
    }
}
#endif
