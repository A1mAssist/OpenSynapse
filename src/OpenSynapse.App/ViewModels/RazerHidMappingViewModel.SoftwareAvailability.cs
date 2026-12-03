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
    private bool UsesHostMappingTransaction =>
        RazerKeypadInputCatalog.UsesHostMapping(_productId) || UsesLegacyMouseSoftwareMapping;

    public Visibility SoftwareMappingAvailabilityVisibility =>
        UsesNagaSoftwareMapping || IsLegacyMappingMouse ? Visibility.Visible : Visibility.Collapsed;

    public string SoftwareMappingAvailabilityText => _softwareMappingAvailabilityError.Length > 0
        ? _softwareMappingAvailabilityError
        : RazerLegacyMouseMappingCatalog.Find(_productId) is { } product
            ? AppStrings.FormatText("LegacyMouseMappingHint", product.Name)
        : AppStrings.Text(RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(_productId)
            ? "RazerMappingSoftwareDeviceScopedHint" : "RazerMappingSoftwareConnectionUnavailable");

    private async Task RefreshSoftwareMappingAvailabilityAsync(CancellationToken cancellationToken)
    {
        if (!UsesNagaSoftwareMapping && !UsesLegacyMouseSoftwareMapping) return;
        try
        {
            if (!UsesLegacyMouseSoftwareMapping && !RazerNagaSideButtonResolver.SupportsDeviceScopedKeyboardInput(_productId))
                throw new NotSupportedException(AppStrings.Text("RazerMappingSoftwareConnectionUnavailable"));
            if (_softwareMappingPreflightAsync is null || _mappingCompletedAsync is null)
                throw new InvalidOperationException(AppStrings.Text("RazerMappingSoftwareRuntimeUnavailable"));
            await _softwareMappingPreflightAsync(cancellationToken).ConfigureAwait(true);
            _softwareMappingAvailabilityError = string.Empty;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _softwareMappingAvailabilityError = MappingErrorText(exception);
        }
        OnPropertyChanged(nameof(SoftwareMappingAvailabilityText));
    }

    private async Task EnsureSoftwareMappingReadyAsync(MacroInput input, CancellationToken cancellationToken)
    {
        if (input.Kind != MacroInputKind.NagaSideButton && !UsesLegacyMouseSoftwareMapping) return;
        await RefreshSoftwareMappingAvailabilityAsync(cancellationToken).ConfigureAwait(true);
        if (_softwareMappingAvailabilityError.Length > 0)
            throw new InvalidOperationException(_softwareMappingAvailabilityError);
    }
}
