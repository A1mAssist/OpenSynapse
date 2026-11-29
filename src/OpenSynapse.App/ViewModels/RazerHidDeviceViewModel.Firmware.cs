using System.Net;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private string _firmwareUpdateStatus = string.Empty;
    private string _firmwareUpdateUrl = string.Empty;
    private string _firmwareUpdateGuideUrl = string.Empty;
    private bool _isFirmwareUpdateBusy;

    public string FirmwareUpdateStatusText
    {
        get => _firmwareUpdateStatus;
        private set => SetField(ref _firmwareUpdateStatus, value);
    }

    public string FirmwareUpdateUrl
    {
        get => _firmwareUpdateUrl;
        private set
        {
            if (SetField(ref _firmwareUpdateUrl, value))
            {
                OnPropertyChanged(nameof(FirmwareUpdateDownloadVisibility));
            }
        }
    }

    public Visibility FirmwareUpdateDownloadVisibility =>
        string.IsNullOrWhiteSpace(FirmwareUpdateUrl) ? Visibility.Collapsed : Visibility.Visible;

    public string FirmwareUpdateGuideUrl
    {
        get => _firmwareUpdateGuideUrl;
        private set
        {
            if (SetField(ref _firmwareUpdateGuideUrl, value))
            {
                OnPropertyChanged(nameof(FirmwareUpdateGuideVisibility));
            }
        }
    }

    public Visibility FirmwareUpdateGuideVisibility =>
        string.IsNullOrWhiteSpace(FirmwareUpdateGuideUrl) ? Visibility.Collapsed : Visibility.Visible;

    public bool CanCheckFirmwareUpdate =>
        !_isFirmwareUpdateBusy && FirmwareText is not (null or "" or "--");

    public async Task CheckFirmwareUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (!CanCheckFirmwareUpdate)
        {
            return;
        }

        _isFirmwareUpdateBusy = true;
        FirmwareUpdateUrl = string.Empty;
        FirmwareUpdateGuideUrl = string.Empty;
        OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        FirmwareUpdateStatusText = AppStrings.Text("FirmwareUpdateChecking");
        try
        {
            var check = await RazerPeripheralFirmwareClient.CheckAsync(
                Connection.Definition.ProductId, FirmwareText, Name, cancellationToken);
            if (check is null)
            {
                FirmwareUpdateGuideUrl = RazerPeripheralFirmwareClient.SupportSearchUrl(Name);
                FirmwareUpdateStatusText = AppStrings.Text("FirmwareUpdateSupportPageUnavailable");
            }
            else if (check.HasUpdate)
            {
                FirmwareUpdateStatusText =
                    AppStrings.FormatText("FirmwareUpdateAvailable", $"v{check.LatestVersion}");
                FirmwareUpdateUrl = check.TargetUrl ?? string.Empty;
            }
            else
            {
                FirmwareUpdateStatusText = AppStrings.Text("FirmwareUpdateCurrent");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (HttpRequestException exception) when (
            exception.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            FirmwareUpdateGuideUrl = RazerPeripheralFirmwareClient.SupportSearchUrl(Name);
            FirmwareUpdateStatusText = AppStrings.Text("FirmwareUpdateSupportPageUnavailable");
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or InvalidOperationException or
            TaskCanceledException or UriFormatException)
        {
            FirmwareUpdateGuideUrl = RazerPeripheralFirmwareClient.SupportSearchUrl(Name);
            FirmwareUpdateStatusText = AppStrings.FormatText("FirmwareUpdateFailed", exception.Message);
        }
        finally
        {
            _isFirmwareUpdateBusy = false;
            OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        }
    }

    public async Task InstallFirmwareUpdateAsync(CancellationToken cancellationToken = default)
    {
        if (_isFirmwareUpdateBusy || string.IsNullOrWhiteSpace(FirmwareUpdateUrl))
        {
            return;
        }

        _isFirmwareUpdateBusy = true;
        OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        FirmwareUpdateStatusText = AppStrings.Text("FirmwareUpdateDownloading");
        try
        {
            var progress = new Progress<int>(percent =>
                FirmwareUpdateStatusText =
                    $"{AppStrings.Text("FirmwareUpdateDownloading")} {percent}%");
            var result = await RazerPeripheralFirmwareClient.DownloadAndLaunchConfirmedAsync(
                FirmwareUpdateUrl, progress, cancellationToken);
            FirmwareUpdateStatusText = result.Failure switch
            {
                RazerFirmwareInstallFailure.None =>
                    AppStrings.Text("FirmwareUpdateInstallerStarted"),
                RazerFirmwareInstallFailure.InvalidPackage =>
                    AppStrings.Text("FirmwareUpdateSignatureFailed"),
                RazerFirmwareInstallFailure.Cancelled =>
                    AppStrings.Text("FirmwareUpdateCancelled"),
                _ => AppStrings.FormatText("FirmwareUpdateLaunchFailed", result.Error ?? string.Empty),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or InvalidOperationException or
            TaskCanceledException or UriFormatException)
        {
            FirmwareUpdateStatusText = AppStrings.FormatText("FirmwareUpdateLaunchFailed", exception.Message);
        }
        finally
        {
            _isFirmwareUpdateBusy = false;
            OnPropertyChanged(nameof(CanCheckFirmwareUpdate));
        }
    }
}
