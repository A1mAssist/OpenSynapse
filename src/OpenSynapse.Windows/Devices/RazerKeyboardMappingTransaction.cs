using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// One keyboard can have writes in two slots: releasing the old macro and
// applying the incoming table. Keep both backups until the caller has saved.
internal sealed class RazerKeyboardMappingTransaction(
    RazerHidDeviceService service, RazerHidDeviceConnection device, byte original) : IAsyncDisposable
{
    private readonly List<(byte Slot, RazerHidButtonAssignment Backup, bool Action)> _undo = [];
    private bool _selectionAttempted;
    private readonly KeyboardProfileSettings? _originalHost = service.AnalogHosts.Active(device);
    private bool _hostChanged;
    private byte _slot = original;
    private readonly long _generation = service.GetCalibrationConnectionGeneration(device);
    private bool IsCurrent => !device.IsDisconnected && !service.IsCalibrationLinkDown(device) &&
        _generation == service.GetCalibrationConnectionGeneration(device);

    internal byte Original { get; } = original;

    internal Task ApplyAsync(byte destination, Func<CancellationToken, Task> write, CancellationToken token) =>
        service.RunExclusiveAsync(device, async ct =>
        {
            if (destination != _slot)
            {
                if (await service.GetActiveOnboardProfileIdAsync(device, ct) != _slot)
                    throw new InvalidOperationException("The active keyboard profile changed during the switch.");
                // Selection can reach the keyboard even when its acknowledgement is lost.
                _selectionAttempted = true;
                await SelectAsync(destination, ct);
                _slot = destination;
            }
            await service.RunInKeyboardMappingSlotAsync(device, destination, write, ct);
        }, token);

    private async Task SelectAsync(byte slot, CancellationToken token)
    {
        if (service.AnalogHosts.Active(device) is not null)
            await ApplyHostAsync(null, token);
        await service.SelectOnboardSlotAsync(device, slot, token);
    }

    internal Task ApplyHostAsync(KeyboardProfileSettings? keyboard, CancellationToken token)
    {
        if (device.Definition.ProductId != RazerAnalogHostOptions.ProductId) return Task.CompletedTask;
        _hostChanged = true;
        return service.AnalogHosts.ApplyAsync(device, keyboard, token);
    }

    internal static void ValidateBackup(RazerHidDeviceConnection device, byte button, byte mode,
        RazerHidButtonAssignment current)
    {
        var expected = RazerKeyboardExtraKeyCatalog.TryGetDialProtocolId(
            device.Definition.ProductId, button, out var dial) ? dial : button;
        if (current.ButtonId != expected || current.Mode != mode)
            throw new InvalidDataException("The keyboard returned a different key or layer to back up.");
    }

    internal void Record(byte button, byte mode, RazerHidButtonAssignment current,
        bool action = true, RazerAnalogActuation? actuation = null)
    {
        ValidateBackup(device, button, mode, current);
        _undo.Add((_slot, current with { ButtonId = button, Actuation = actuation }, action));
    }

    internal void Commit()
    {
        _undo.Clear();
        _selectionAttempted = false;
        _hostChanged = false;
    }

    public async ValueTask DisposeAsync()
    {
        if (!IsCurrent) { Commit(); return; }
        if (!_selectionAttempted && _undo.Count == 0 && !_hostChanged) return;
        var failures = new List<Exception>();
        await service.RunExclusiveAsync(device, async token =>
        {
            // Restore the destination while it is still selected, then the original
            // slot. A failed destination recovery must not prevent the latter.
            foreach (var group in _undo.AsEnumerable().Reverse().GroupBy(entry => entry.Slot))
            {
                if (!IsCurrent) return;
                try
                {
                    await RestoreSelectionAsync(group.Key, token);
                    await service.RunInKeyboardMappingSlotAsync(device, group.Key, async _ =>
                    {
                        foreach (var (_, backup, action) in group)
                        {
                            if (!IsCurrent) return;
                            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                            if (action)
                                try
                                {
                                    await service.SetButtonAssignmentAsync(device, backup.ButtonId, backup.Mode,
                                        backup.FunctionId, backup.Data, timeout.Token);
                                }
                                catch (Exception error) { failures.Add(error); }
                            if (backup.Actuation is { } band)
                                try
                                {
                                    if (!IsCurrent) return;
                                    await service.SetMappingActuationAsync(device, backup.ButtonId, backup.Mode,
                                        band, timeout.Token);
                                }
                                catch (Exception error) { failures.Add(error); }
                        }
                    }, token);
                }
                catch (Exception error) { failures.Add(error); }
            }
            try { await RestoreSelectionAsync(Original, token); }
            catch (Exception error) { failures.Add(error); }
            if (_hostChanged)
            {
                try { await service.AnalogHosts.ApplyAsync(device, _originalHost, token, restoring: true); }
                catch (Exception error) { failures.Add(error); }
            }
        }, CancellationToken.None);
        Commit();
        if (failures.Count != 0)
            throw new IOException("Could not restore the keyboard profile and mappings.", new AggregateException(failures));
    }

    private async Task RestoreSelectionAsync(byte slot, CancellationToken token)
    {
        if (!IsCurrent) return;
        if (await service.GetActiveOnboardProfileIdAsync(device, token) == slot) return;
        if (!IsCurrent) return;
        await SelectAsync(slot, token);
        if (await service.GetActiveOnboardProfileIdAsync(device, token) != slot)
            throw new IOException($"Could not restore keyboard profile {slot}.");
    }
}
