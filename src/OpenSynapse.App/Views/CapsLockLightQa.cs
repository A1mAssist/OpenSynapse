#if DEBUG
using OpenSynapse.App.ViewModels;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Views;

internal static class CapsLockLightQa
{
    internal static async Task VerifyAsync(RazerHidDeviceConnection target, MachineSettingsStore store)
    {
        var settings = new MachineSettings();
        var overlay = new CapsLockOverlay();
        var fail = false;
        using var lights = new CapsLockLightSettings(overlay, () => settings, async token =>
        {
            if (fail) return false;
            await store.SaveAsync(settings, token);
            return true;
        });
        var original = new RazerHidColor(10, 20, 30);
        var frame = Enumerable.Repeat(original, 132).ToArray();
        const int caps = 67;
        var solid = new CapsLockLight(CapsLockLightMode.Solid, 255, 0, 0);
        if (!await lights.SaveAsync(target.InstanceId, solid, default) ||
            (await store.LoadAsync()).CapsLockLights[target.InstanceId] != solid)
            throw new InvalidOperationException("Indicator setting lost.");
        lights.UpdateLock(true);
        overlay.Apply(target, frame, 80);
        if (frame[caps] != new RazerHidColor(80, 0, 0) || frame.Count(c => c != original) != 1)
            throw new InvalidOperationException("Wrong LED or brightness.");
        lights.UpdateLock(false);
        Array.Fill(frame, original);
        overlay.Apply(target, frame);
        if (frame.Any(c => c != original)) throw new InvalidOperationException("Unlock did not restore layer.");
        RazerPeripheralFirmwareMaintenance.RegisterEndpoint(0x02D1, "qa-mini", "qa-mini-physical");
        var mini = StudioKeyboardCatalog.CreateConnection(new("qa-mini", 0x02D1, "Mini", 91, false))!;
        var sdk = Enumerable.Repeat(new RazerRgb(12, 34, 56), 75).ToArray();
        lights.UpdateLock(true);
        overlay.Apply(mini, sdk);
        if (sdk.Any(c => c != new RazerRgb(12, 34, 56))) throw new InvalidOperationException("Wrong keyboard.");
        await lights.SaveAsync(mini.InstanceId, new(CapsLockLightMode.Dark), default);
        fail = true;
        if (await lights.SaveAsync(mini.InstanceId, solid, default)) throw new InvalidOperationException("Save succeeded.");
        lights.UpdateLock(true);
        overlay.Apply(mini, sdk);
        if (sdk[30] != default || sdk.Count(c => c == default) != 1)
            throw new InvalidOperationException("Mini dark LED or rollback failed.");

        var fn = new MacroInput { Kind = MacroInputKind.RazerKey, DeviceId = 0x02D1,
            InstanceId = "qa-mini-physical", RazerKeyCode = 1 };
        var repaints = new List<string>();
        lights.Repaint = id => { repaints.Add(id); return Task.CompletedTask; };
        lights.ObserveFn(fn, true);
        lights.UpdateLock(false);
        lights.UpdateLock(true);
        sdk[30] = new(255, 255, 255);
        overlay.Apply(mini, sdk);
        if (!overlay.FnHeld(mini.InstanceId) || overlay.FnHeld(target.InstanceId) ||
            repaints.Contains(mini.InstanceId) || sdk[30] != new RazerRgb(255, 255, 255))
            throw new InvalidOperationException("Fn shortcut display was overridden.");
        lights.ObserveFn(fn, false);
        overlay.Apply(mini, sdk);
        if (overlay.FnHeld(mini.InstanceId) || repaints.Count(id => id == mini.InstanceId) != 1 || sdk[30] != default)
            throw new InvalidOperationException("Caps Lock indicator did not resume after Fn.");
    }
}
#endif
