using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    private static IEnumerable<MacroSoftwareBinding> SoftwareBindings(
        MacroDefinition macro, IEnumerable<MacroTrigger> triggers) =>
        triggers.Select(trigger => trigger.SoftwareBinding ??
                (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null))
            .OfType<MacroSoftwareBinding>();

    private static bool RequiresHostTransaction(MacroSoftwareBinding binding) =>
        binding.HostKeyboard || RazerKeypadInputCatalog.UsesHostMapping(binding.ProductId) ||
        RazerKeyboardExtraKeyCatalog.KeyTableMacroIds(binding.ProductId).Contains(binding.ButtonId) ||
        RazerLegacyMouseMappingCatalog.Find(binding.ProductId) is not null;

    private (List<MacroSoftwareBinding> Transactional, List<MacroSoftwareBinding> Direct)
        DeleteBindings(MacroDefinition macro)
    {
        var transactional = new List<MacroSoftwareBinding>();
        var direct = new List<MacroSoftwareBinding>();
        foreach (var binding in SoftwareBindings(macro, macro.AllTriggers))
        {
            // Only deletion releases ordinary mouse assignments. Mapping edits own
            // their own clear/write/rollback cycle. Keep callback-only hosts working.
            if (RequiresHostTransaction(binding) || SoftwareBindingRestoreTransactionFactory is not null &&
                (RazerNagaSideButtonResolver.IsNagaProduct(binding.ProductId, null) ||
                 RazerHidDeviceCatalog.BuiltIn.Find(RazerHidDeviceDefinition.VendorId, binding.ProductId)
                     ?.Category == DeviceCategory.Mouse))
                transactional.Add(binding.Clone());
            else
                direct.Add(binding);
        }
        return (transactional, direct);
    }

    private static MacroSoftwareBinding[] KeypadSoftwareBindings(
        MacroDefinition macro, IReadOnlyList<MacroTrigger> triggers) =>
        SoftwareBindings(macro, triggers).Where(RequiresHostTransaction)
            .Select(binding => binding.Clone()).ToArray();

    private async Task<SoftwareBindingRestoreTransaction?> BeginBindingRestoreAsync(
        IReadOnlyList<MacroSoftwareBinding> bindings, CancellationToken cancellationToken)
    {
        if (bindings.Count == 0 || SoftwareBindingRestoreTransactionFactory is null) return null;
        try
        {
            return await SoftwareBindingRestoreTransactionFactory(bindings, cancellationToken).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _diagnosticLog.TryWrite("macro", $"software binding restore failed: {exception.Message}");
            return null;
        }
    }

    private async Task<bool> RestoreSoftwareBindingAsync(
        MacroSoftwareBinding binding,
        CancellationToken cancellationToken)
    {
        if (SoftwareBindingRestorer is null)
        {
            return false;
        }

        try
        {
            return await SoftwareBindingRestorer(binding, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnosticLog.TryWrite(
                "macro",
                $"software binding restore failed: {exception.Message}");
            return false;
        }
    }
}
