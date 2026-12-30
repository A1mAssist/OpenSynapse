using Microsoft.UI.Xaml;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    private string _softwareMappingAvailabilityError = string.Empty;
    private bool UsesNagaSoftwareMapping =>
        RazerNagaSideButtonResolver.IsNagaProduct(_productId, null);
    private bool IsLegacyMappingMouse => RazerLegacyMouseMappingCatalog.Find(_productId) is not null;
    private bool UsesLegacyMouseSoftwareMapping => IsLegacyMappingMouse;
    private bool UsesHostKeyboard => _transport is RazerHostKeyboardTransport;
    private bool IsReservedKeyboardKey(byte id, byte mode) => UsesHostKeyboard &&
        !RazerHostKeyboardCatalog.CanAssign(_productId, id, mode);
    private bool UsesHostMappingTransaction =>
        UsesHostKeyboard || RazerKeypadInputCatalog.UsesHostMapping(_productId) || UsesLegacyMouseSoftwareMapping;

    public Visibility SoftwareMappingAvailabilityVisibility =>
        UsesHostKeyboard || UsesNagaSoftwareMapping || IsLegacyMappingMouse ? Visibility.Visible : Visibility.Collapsed;

    public string SoftwareMappingAvailabilityText => _softwareMappingAvailabilityError.Length > 0
        ? _softwareMappingAvailabilityError
        : UsesHostKeyboard ? AppStrings.Text("KeyboardSoftwareMappingHint")
        : RazerLegacyMouseMappingCatalog.Find(_productId) is { } product
            ? AppStrings.FormatText("LegacyMouseMappingHint", product.Name)
        : AppStrings.Text(RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(_productId)
            ? "RazerMappingSoftwareDeviceScopedHint" : "RazerMappingSoftwareConnectionUnavailable");

    private async Task RefreshSoftwareMappingAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (!UsesHostKeyboard && !UsesNagaSoftwareMapping && !UsesLegacyMouseSoftwareMapping) return;
        try
        {
            if (!UsesHostKeyboard && !UsesLegacyMouseSoftwareMapping && !RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(_productId))
                throw new NotSupportedException(AppStrings.Text("RazerMappingSoftwareConnectionUnavailable"));
            if (_softwareMappingPreflightAsync is null || !UsesHostKeyboard && _mappingCompletedAsync is null)
                throw new InvalidOperationException(AppStrings.Text("RazerMappingSoftwareRuntimeUnavailable"));
            await _softwareMappingPreflightAsync(cancellationToken).ConfigureAwait(true);
            _softwareMappingAvailabilityError = string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _softwareMappingAvailabilityError = MappingErrorText(exception);
        }
        OnPropertyChanged(nameof(SoftwareMappingAvailabilityText));
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(CanRestoreDefaults));
    }

    private bool NeedsSoftwarePreflight(MacroInput input) =>
        UsesHostKeyboard || UsesLegacyMouseSoftwareMapping || input.Kind == MacroInputKind.NagaSideButton ||
        HasDedicatedMacroKeys && input.Kind == MacroInputKind.RazerKey ||
        RazerMouseHostMappingSession.RequiresTiltHost(_productId, input);

    private async Task EnsureSoftwareMappingReadyAsync(MacroInput input, CancellationToken cancellationToken)
    {
        if (!NeedsSoftwarePreflight(input)) return;
        // Do not replace a working firmware assignment before checking its input channel.
        if (RazerMouseHostMappingSession.RequiresTiltHost(_productId, input) ||
            HasDedicatedMacroKeys && input.Kind == MacroInputKind.RazerKey)
        {
            if (input.Kind == MacroInputKind.MouseWheel && _mappingCompletedAsync is null)
                throw new InvalidOperationException(AppStrings.Text("RazerMappingSoftwareRuntimeUnavailable"));
            if (_softwareMappingPreflightAsync is null)
                throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroSoftwareUnavailable"));
            await _softwareMappingPreflightAsync(cancellationToken).ConfigureAwait(true);
            return;
        }
        await RefreshSoftwareMappingAvailabilityAsync(cancellationToken).ConfigureAwait(true);
        if (_softwareMappingAvailabilityError.Length > 0)
            throw new InvalidOperationException(_softwareMappingAvailabilityError);
    }
}
