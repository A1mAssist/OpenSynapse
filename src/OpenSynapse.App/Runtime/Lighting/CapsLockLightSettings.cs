using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;
using Windows.System;
using Windows.UI.Core;

namespace OpenSynapse.App.ViewModels;

internal sealed class CapsLockLightSettings(CapsLockOverlay? overlay, Func<MachineSettings> settings,
    Func<CancellationToken, Task<bool>> save) : IDisposable
{
    private DispatcherTimer? _timer;
    private bool _disposed;
    internal bool IsSaving { get; private set; }
    private volatile bool _locked;
    private volatile Dictionary<string, CapsLockLight> _saved = new(StringComparer.OrdinalIgnoreCase);
    internal Func<string, Task>? Repaint { get; set; }

    internal CapsLockLight Get(string id) => _saved.GetValueOrDefault(id) is { } value && Enum.IsDefined(value.Mode)
        ? value : new();

    internal void Initialize()
    {
        _saved = settings().CapsLockLights;
        if (_disposed || overlay is null) return;
        if (!_saved.Values.Any(light => light.Mode is CapsLockLightMode.Solid or CapsLockLightMode.Dark))
        {
            _timer?.Stop();
            overlay.ActiveColor = null;
            return;
        }
        if (_timer is null)
        {
            RazerPrivateKeyInput.Observed += ObserveFn;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _timer.Tick += (_, _) => UpdateLock(IsLocked());
        }
        if (!_timer.IsEnabled) { _locked = IsLocked(); _timer.Start(); }
        overlay.ActiveColor = ActiveColor;
    }

    // Some firmware keeps Fn entirely local. Only yield on a reported keyboard Fn edge,
    // never infer it from Caps Lock, a mouse HyperShift binding or the frame's colors.
    internal void ObserveFn(MacroInput input, bool down)
    {
        if (overlay is null || input is not { Kind: MacroInputKind.RazerKey, RazerKeyCode: 1,
            InstanceId: { Length: > 0 } physical, DeviceId: > 0 and <= ushort.MaxValue } ||
            !CapsLockOverlay.Supports((ushort)input.DeviceId)) return;
        foreach (var (id, light) in _saved)
        {
            if (down && light.Mode is not (CapsLockLightMode.Dark or CapsLockLightMode.Solid)) continue;
            // Studio-only keyboards keep their HID path as the settings key.
            var instance = RazerPeripheralFirmwareMaintenance.GetInstanceId((ushort)input.DeviceId, id);
            if (!StringComparer.OrdinalIgnoreCase.Equals(instance, physical)) continue;
            if (overlay.SetFnHeld(id, down) && !down) _ = Repaint?.Invoke(id);
        }
    }

    // Read the OS toggle on the UI message thread, not raw key edges or a render worker.
    private static bool IsLocked() =>
        (InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.CapitalLock) & CoreVirtualKeyStates.Locked) != 0;

    internal void UpdateLock(bool locked)
    {
        if (locked == _locked) return;
        _locked = locked;
        foreach (var (id, light) in _saved)
            if (light.Mode is CapsLockLightMode.Solid or CapsLockLightMode.Dark && overlay?.FnHeld(id) != true)
                _ = Repaint?.Invoke(id);
    }

    private RazerHidColor? ActiveColor(string id)
    {
        if (!_locked || !_saved.TryGetValue(id, out var light)) return null;
        return light.Mode switch
        {
            CapsLockLightMode.Dark => new RazerHidColor(),
            CapsLockLightMode.Solid => new RazerHidColor(light.Red, light.Green, light.Blue),
            _ => null,
        };
    }

    internal async Task<bool> SaveAsync(string id, CapsLockLight draft, CancellationToken token)
    {
        if (_disposed) return false;
        var machine = settings();
        var previous = machine.CapsLockLights;
        machine.CapsLockLights = new(previous, StringComparer.OrdinalIgnoreCase) { [id] = draft };
        var saved = false;
        IsSaving = true;
        try { saved = await save(token); }
        finally
        {
            IsSaving = false;
            if (!saved) machine.CapsLockLights = previous;
        }
        if (!saved) return false;
        Initialize();
        if (overlay?.FnHeld(id) != true) _ = Repaint?.Invoke(id);
        return true;
    }

    public void Dispose()
    {
        _disposed = true;
        RazerPrivateKeyInput.Observed -= ObserveFn;
        _timer?.Stop();
        if (overlay is not null)
        {
            overlay.ActiveColor = null;
            foreach (var id in _saved.Keys) overlay.SetFnHeld(id, false);
        }
        Repaint = null;
    }
}
