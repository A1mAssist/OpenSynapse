using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    private bool _restoringDefaults;

    public string RestoreDefaultsHint => AppStrings.Text("RazerMappingRestoreDefaultsHint");

    private ClearedSoftwareTrigger[] DefaultSoftwareTriggersToClear(
        IReadOnlyList<RazerHidMappingRowViewModel> rows)
    {
        var inputs = rows.Select(row => ResolveSoftwareTrigger(row.ButtonId))
            .Where(input => input is not null).ToArray();
        return _localMacros.Concat(_systemMacros).SelectMany(macro => macro.AllTriggers
            .Where(trigger => string.IsNullOrEmpty(trigger.DeviceId) &&
                trigger.Modifiers == MacroModifierKeys.None &&
                trigger.HyperShiftLayer == (LayerIndex == 1) &&
                inputs.Any(input => trigger.Input.Matches(input!)))
            .Select(trigger => new ClearedSoftwareTrigger(macro.Id, trigger.Clone(),
                macro.EffectivePlaybackMode(trigger), macro.EffectiveRepeatCount(trigger),
                (trigger.SoftwareBinding ?? (ReferenceEquals(trigger, macro.Trigger)
                    ? macro.SoftwareBinding : null))?.Clone())))
            .ToArray();
    }

    /// <summary>Restore only this page's loaded rows in the selected layer and active device profile.</summary>
    public async Task RestoreDefaultsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRestoreDefaults) return;
        var defaults = new Dictionary<byte, RazerMappingAssignment>();
        var unavailable = new List<string>();
        foreach (var row in Rows)
        {
            if (IsFixedSideKey(_productId, row.ButtonId)) continue;
            var assignment = UsesLegacyMouseSoftwareMapping &&
                _catalog is RazerLegacyMouseMappingActionCatalog legacy
                ? legacy.DefaultAssignment(row.ButtonId, Mode)
                : RazerMappingDefaults.Get(
                    _productId, _deviceKind == RazerMappingDeviceKind.Keyboard, row.ButtonId, Mode);
            if (!row.IsAssignmentReadable || assignment is null)
                unavailable.Add(row.ButtonName);
            else
                defaults.Add(row.ButtonId, new(assignment.FunctionId, assignment.Data));
        }
        if (unavailable.Count > 0)
        {
            StatusText = string.Empty;
            ErrorText = AppStrings.FormatText("RazerMappingDefaultsUnavailable", string.Join(", ", unavailable));
            return;
        }

        // Hold the selected layer while the transport enters its mapping mode.
        _restoringDefaults = true;
        IsBusy = true;
        try
        {
            await ApplyCoreAsync(cancellationToken, defaults).ConfigureAwait(true);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = string.Empty;
            ErrorText = MappingErrorText(exception);
            _log?.Invoke($"mapping defaults session failed: {exception}");
        }
        finally
        {
            _restoringDefaults = false;
            IsBusy = false;
        }
    }
}
