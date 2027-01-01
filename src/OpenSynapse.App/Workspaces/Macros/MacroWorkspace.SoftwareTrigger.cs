using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    /// <summary>
    /// Built-in actions with their saved bindings. Not part of <see cref="Items"/>:
    /// the macro editor only ever shows the user's own library.
    /// </summary>
    public IReadOnlyList<MacroDefinition> SystemShortcuts =>
        SystemMacroCatalog.Bindings(_getActiveProfile().SystemMacros);

    /// <summary>
    /// Binds device-owned inputs through the device workspace, which validates
    /// input readiness and owns assignment backup, writes and rollback.
    /// </summary>
    public Func<string, MacroInput, MacroTriggerMode, MacroPlaybackMode, int, bool,
        MacroSoftwareBinding?, CancellationToken, Task<string?>>? SoftwareTriggerBinder { get; set; }

    public event EventHandler? TriggerChanged;

    private void NotifyTriggerChanged()
    {
        // A subscriber cannot undo an already persisted binding. In particular,
        // never turn a keypad commit into a failed device transaction.
        try { TriggerChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite("macro", $"Mapping invalidation failed: {exception}");
        }
    }
}
