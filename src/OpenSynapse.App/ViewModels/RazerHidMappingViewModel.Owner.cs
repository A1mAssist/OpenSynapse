using Microsoft.UI.Xaml;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidMappingViewModel
{
    /// <summary>
    /// Says who currently owns this mouse's buttons: the firmware's onboard table,
    /// or this app because a private-key macro put the device into driver mode.
    /// </summary>
    public Visibility MappingOwnerVisibility =>
        _isHostMapped is null ? Visibility.Collapsed : Visibility.Visible;

    public string MappingOwnerText =>
        _isHostMapped is null
            ? string.Empty
            : AppStrings.Text(_hostMapped ? "RazerMappingOwnerHost" : "RazerMappingOwnerFirmware");

    public Visibility OnboardIgnoredVisibility =>
        _hostMapped ? Visibility.Visible : Visibility.Collapsed;

    public bool CanRestoreNormalMode => _hostMapped && _restoreNormalMode is not null && !IsBusy;

    internal void RefreshMappingOwner()
    {
        if (_isHostMapped is null) return;
        var host = _isHostMapped();
        if (host == _hostMapped) return;
        _hostMapped = host;
        OnPropertyChanged(nameof(MappingOwnerText));
        OnPropertyChanged(nameof(OnboardIgnoredVisibility));
        OnPropertyChanged(nameof(CanRestoreNormalMode));
    }

    /// <summary>
    /// Writes normal mode back so the firmware resumes the onboard table. A
    /// private-key macro that is still enabled re-arms on the next sync; the
    /// user sees the owner line flip back at that point.
    /// </summary>
    public async Task RestoreNormalModeAsync(CancellationToken cancellationToken = default)
    {
        if (!CanRestoreNormalMode) return;
        IsBusy = true;
        ErrorText = string.Empty;
        try
        {
            var restored = await _restoreNormalMode!(cancellationToken).ConfigureAwait(true);
            StatusText = AppStrings.Text(
                restored ? "RazerMappingRestoreNormalModeSucceeded" : "RazerMappingRestoreNormalModeFailed");
            if (!restored)
            {
                ErrorText = StatusText;
                StatusText = string.Empty;
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            RefreshMappingOwner();
            OnPropertyChanged(nameof(CanRestoreNormalMode));
        }
    }
}
