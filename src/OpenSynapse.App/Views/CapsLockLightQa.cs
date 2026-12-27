#if DEBUG
using OpenSynapse.App.ViewModels;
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
    }
}
#endif
