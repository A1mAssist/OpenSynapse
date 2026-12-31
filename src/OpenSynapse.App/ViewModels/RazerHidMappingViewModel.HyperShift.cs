using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    public Visibility HyperShiftSoftwareUnavailableVisibility =>
        LayerIndex == 1 && !_canObserveHyperShiftLayer
            ? Visibility.Visible
            : Visibility.Collapsed;

    private const byte JoroRightAlt = 62;
    private bool IsJoroFn => _productId == 0x02CD && LayerIndex == 1;
    private bool UsesPresetPointer => RazerHidDeviceService.UsesOnboardProfilePointer(_productId) && _transport.SupportsMappingProfileSlots;
    private byte? _editorSlot;
    private readonly HashSet<byte> _editedKeys = [];

    // Reading the other keys (including disabled M keys) must not turn them into pending writes.
    private bool HasDedicatedMacroKeys => _transport is RazerKeyboardMappingTransport { HasDedicatedMacroKeys: true };
    // The Basilisk's factory DPI clutch value does not round-trip through the editor's DPI step.
    private bool TracksEditedRows => IsJoroFn || HasDedicatedMacroKeys || RazerMouseHostMappingSession.IsBasiliskUltimate(_productId);
    private IEnumerable<RazerHidMappingRowViewModel> EditedRows => TracksEditedRows
        ? Rows.Where(row => _editedKeys.Contains(row.ButtonId)) : Rows;

    internal void VerifyPresetSnapshot(int? slot)
    {
        if (UsesPresetPointer && (_editorSlot is not >= 2 || _editorSlot != slot))
            throw new RazerMappingProfileUnconfirmedException();
    }

    private async Task VerifyEditorSlotAsync(CancellationToken token)
    {
        if (!_transport.SupportsMappingProfileSlots || !IsJoroFn && !UsesPresetPointer) return;
        var active = await _transport.GetActiveMappingProfileIdAsync(token);
        VerifyPresetSnapshot(active);
        if (IsJoroFn && (_editorSlot is not > 0 || active != _editorSlot))
            throw new InvalidOperationException(AppStrings.Text("JoroFnProfileChanged"));
    }

    public string HyperShiftSoftwareUnavailableText => !IsJoroFn
        ? AppStrings.Text("RazerMappingHyperShiftSoftwareUnavailable")
        : AppStrings.Text("JoroFnProfileHint") + (_onboardProfileProvider?.Invoke().Count == 1
            ? Environment.NewLine + AppStrings.Text("JoroFnNeedsProfiles") : string.Empty);

    private RazerHidMappingRowViewModel? CycleKey => SelectedRow ?? Rows.FirstOrDefault(row => row.ButtonId == JoroRightAlt);
    public Visibility ProfileCycleVisibility => IsJoroFn && _canWrite && CycleKey is { IsAssignmentReadable: true }
        ? Visibility.Visible : Visibility.Collapsed;
    public string ProfileCycleText => IsJoroFn && CycleKey is { } row
        ? AppStrings.FormatText("JoroFnProfileCycle", row.ButtonName) : string.Empty;

    internal void SelectProfileCycle()
    {
        if (!CanRestoreDefaults || ProfileCycleVisibility != Visibility.Visible || CycleKey is not { } row ||
            RazerMappingDefaults.Get(_productId, true, JoroRightAlt, Mode) is not { } native ||
            RazerHidMappingActions.Decode(native.FunctionId, native.Data) is not { Group: RazerHidMappingGroup.Profile } cycle)
            return;
        SelectedRow = row;
        row.ApplyDecodedMapping(cycle);
        _editedKeys.Add(row.ButtonId);
        OnPropertyChanged(nameof(CanApply));
    }

    private void RefreshProfileCycle()
    {
        OnPropertyChanged(nameof(ProfileCycleVisibility));
        OnPropertyChanged(nameof(ProfileCycleText));
    }
}
