using OpenSynapse.Core.Diagnostics;

namespace OpenSynapse.App.Views;

// One draft per write operation. A brightness edit must not replace an effect edit.
internal sealed class PresetLightingEdit<T>(
    SettingApplyQueue queue,
    Func<T?> selected,
    Func<T, Task> apply,
    Func<T, Task>? prepare = null,
    Func<T, object>? scope = null) where T : class
{
    private int _revision;

    internal Func<bool> CaptureTarget(T? expected = null)
    {
        var device = selected();
        if (device is null || expected is not null && !ReferenceEquals(expected, device)) return () => false;
        var context = scope?.Invoke(device);
        return () => ReferenceEquals(selected(), device) && Equals(context, scope?.Invoke(device));
    }

    internal async Task CommitAsync(Func<bool>? unchanged = null)
    {
        if (selected() is not { } device) return;
        var current = CaptureTarget(device);
        var revision = ++_revision;
        bool IsCurrent() => revision == _revision && (unchanged?.Invoke() ?? true) && current();

        await Task.Delay(100);
        if (!IsCurrent()) return;
        queue.Enqueue(this, async () =>
        {
            if (!IsCurrent()) return;
            try
            {
                if (prepare is not null) await prepare(device);
                if (IsCurrent()) await apply(device);
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                // Device operations normally surface their own errors; don't strand the shared queue.
                LocalDiagnosticLog.Default.TryWrite("lighting-preset", error.ToString());
            }
        });
    }
}
