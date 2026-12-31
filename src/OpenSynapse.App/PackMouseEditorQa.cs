#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App;

internal static class PackMouseEditorQa
{
    internal static async Task RunAsync(Func<PackMouseEditor, Task> retry)
    {
        var pack = DevicePackImportQa.ReadSixStage();
        var document = ProfileDocument.CreateDefault();
        var manual = document.ActiveProfileName;
        document.Profiles["game"] = new();
        var selected = "game";
        var power = PowerSourceKind.Battery;
        var mouse = new FixtureMouse("A");
        var endpoint = FixtureMouse.Endpoint(pack.Name, "A") with { Open = () => mouse };
        var session = new PackMouseSession(pack, endpoint, 1, _ => { });
        var saves = 0;
        using var editor = new PackMouseEditor(session, new(), () => document, _ => selected, () => power,
            _ => Task.FromResult(++saves > 1));
        await editor.RefreshAsync();
        var key = ProfileResolver.GetDeviceKey(editor.Device);
        var game = document.Profiles[selected];
        var edit = editor.BeginEdit();
        selected = manual;
        if (await editor.ApplyAsync(edit, null, 250)) throw new InvalidOperationException("Stale profile");
        selected = "game";
        edit = editor.BeginEdit();
        power = PowerSourceKind.FullPowerAdapter;
        if (await editor.ApplyAsync(edit, null, 250)) throw new InvalidOperationException("Stale power");
        edit = editor.BeginEdit();
        editor.InvalidateEdit();
        if (await editor.ApplyAsync(edit, null, 250) || !mouse.Trace.SequenceEqual(["read:3:500"]) || saves != 0)
            throw new InvalidOperationException("Unexpected I/O before explicit user edit");
        if (await editor.ApplyAsync(editor.BeginEdit(), null, 250) || !editor.CanRetrySave ||
            game.Devices[key].Viper.PollingRateHertz != 250 || document.Devices.Count != 0 || document.ActiveProfileName != manual)
            throw new InvalidOperationException("Save failure or rule scope lost");
        await retry(editor);
        if (editor.CanRetrySave || saves != 2 || !mouse.Trace.SequenceEqual(["read:3:500", "rate:250", "read:3:250"]))
            throw new InvalidOperationException("Save-only retry rewrote the mouse");
        ProfileDeviceBindings.Exclude(game, key);
        if (editor.CanWrite || await editor.ApplyAsync(editor.BeginEdit(), null, 500) || mouse.Trace.Count != 3 || saves != 2)
            throw new InvalidOperationException("Excluded mouse was re-added");
    }
}
#endif
