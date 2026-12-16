using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.ViewModels;

internal sealed record MonitorStandMacroOption(string Id, string Name, bool Enabled);

public sealed partial class MacroWorkspace
{
    internal IReadOnlyList<MonitorStandMacroOption> GetMonitorStandMacroOptions() =>
        Items.Select(row => new MonitorStandMacroOption(row.Id, row.Name, row.Enabled)).ToArray();

    internal async Task<bool> PlayMonitorStandMacroAsync(
        string macroId,
        CancellationToken cancellationToken = default)
    {
        var row = Items.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Id, macroId));
        if (row is null || !row.Enabled || row.Definition.Steps.Count == 0)
        {
            return false;
        }
        if (IsMacroRecording || IsMacroCountdown || _macroRuntime.IsPlaying)
        {
            return false;
        }

        await _macroRuntime.PlayAsync(row.Definition, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal void SetAccessoryButtonInputHandler(Func<MacroInput, bool, bool, bool>? handler) =>
        _macroRuntime.AccessoryButtonInputHandler = handler;
}
