namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private bool _macroRefreshPending;
    private bool _macroRefreshQueued;

    internal void InvalidateMacroBindings()
    {
        // A mapping save owns its rows through the final write or rollback. Its
        // individual clear/bind callbacks must never read back a half-written table.
        if (_mapping is not { IsMappingOperationActive: false } mapping ||
            (!mapping.IsLoaded && !mapping.IsBusy)) return;

        _macroRefreshPending = true;
        ScheduleMacroRefresh(mapping);
    }

    private void OnMacroMappingStateChanged(RazerHidMappingViewModel mapping, string? property)
    {
        // A same-layer ReadAsync can return without starting while the old HID
        // session is exiting. Consume the request only when a new read begins.
        if (property == nameof(mapping.IsBusy) && mapping.IsBusy && !mapping.IsMappingOperationActive)
            _macroRefreshPending = false;
        else if (property == nameof(mapping.CanRestoreDefaults))
            ScheduleMacroRefresh(mapping);
    }

    private void ScheduleMacroRefresh(RazerHidMappingViewModel mapping)
    {
        if (_macroRefreshQueued || mapping.IsBusy || mapping.IsMappingOperationActive) return;
        _macroRefreshQueued = true;
        if (_dispatcherQueue is null) Refresh();
        else if (!_dispatcherQueue.TryEnqueue(Refresh)) _macroRefreshQueued = false;

        void Refresh()
        {
            _macroRefreshQueued = false;
            if (!_macroRefreshPending || _disposed != 0 || !ReferenceEquals(_mapping, mapping)) return;
            if (mapping.IsBusy || mapping.IsMappingOperationActive) return;
            if (mapping.IsLoaded) InvalidateMapping();
            else _macroRefreshPending = false;
        }
    }
}
