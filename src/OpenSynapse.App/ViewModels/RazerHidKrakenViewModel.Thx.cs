using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Audio;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Kraken V4 (056B) has no 91-byte audio interface, so the audio page cannot discover it.
/// THX is an APO plus the VSSrv service and needs no HID interface, so its install entry
/// lives on this page instead.
/// </summary>
public sealed partial class RazerHidKrakenViewModel
{
    private ThxHeadsetStatus? _thxStatus;
    private bool _thxBusy;
    private Task _thxRefresh = Task.CompletedTask;
    private string _thxErrorText = string.Empty;

    public DownloadProgressState ThxProgress { get; } = new();

    private ThxHeadsetStatus ThxStatus => _thxStatus ??
        new ThxHeadsetStatus(ThxHeadsetAvailability.UnsupportedDevice, null);

    public Visibility ThxVisibility => ThxHeadsetAdmission.IsSupported(Connection.ProductId)
        ? Visibility.Visible
        : Visibility.Collapsed;

    public string ThxStatusText => _thxErrorText.Length > 0
        ? _thxErrorText
        : ThxStatus.ErrorCode switch
        {
            "ThxServiceMissing" => AppStrings.Text("RazerHeadsetThxServiceMissing"),
            "ThxServiceBroken" => AppStrings.Text("RazerHeadsetThxServiceBroken"),
            "ThxServiceStopped" => AppStrings.Text("RazerHeadsetThxServiceMissing"),
            "ThxNativeMissing" => AppStrings.Text("RazerHeadsetThxNativeMissing"),
            "ThxRebootRequired" => AppStrings.Text("RazerHeadsetThxRebootRequired"),
            "ThxDownloadFailed" or "ThxDownloadVerificationFailed" =>
                AppStrings.Text("RazerHeadsetThxDownloadFailed"),
            "ThxInstallerUnavailable" => AppStrings.Text("RazerHeadsetThxManifestUnavailable"),
            "ThxInstallerTimeout" => AppStrings.Text("RazerHeadsetThxInstallTimeout"),
            _ when ThxStatus.ErrorCode?.StartsWith("ThxInstaller", StringComparison.Ordinal) == true =>
                AppStrings.Text("RazerHeadsetThxDownloadFailed"),
            _ when ThxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive =>
                AppStrings.Text("RazerHeadsetThxRejectedInstalled"),
            _ when ThxStatus.Availability == ThxHeadsetAvailability.Available =>
                AppStrings.Text("RazerHeadsetThxReady"),
            _ => string.Empty,
        };

    public Visibility ThxInstallerVisibility =>
        _thxStatus is not null &&
        (ThxStatus.Availability is not (ThxHeadsetAvailability.Available or
            ThxHeadsetAvailability.InstalledButInactive) ||
            (ThxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive &&
                ThxStatus.ErrorCode == "ThxServiceStopped")) &&
        !ThxStatus.RebootRequired
            ? ThxVisibility
            : Visibility.Collapsed;

    public bool CanInstallThx =>
        !_thxBusy && _thxStatus is not null &&
        (ThxStatus.Availability is not (ThxHeadsetAvailability.Available or
            ThxHeadsetAvailability.InstalledButInactive) ||
            (ThxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive &&
                ThxStatus.ErrorCode == "ThxServiceStopped")) &&
        !ThxStatus.RebootRequired;

    public async Task InstallThxComponentsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanInstallThx)
        {
            return;
        }

        _thxBusy = true;
        _thxErrorText = string.Empty;
        ThxProgress.Reset();
        var progress = new Progress<ThxInstallProgress>(update =>
        {
            if (!_thxBusy) return;
            if (update.Installing)
            {
                ThxProgress.ShowInstalling();
            }
            else
            {
                ThxProgress.Report(
                    update.BytesReceived,
                    update.TotalBytes,
                    update.BytesPerSecond);
            }
        });
        OnPropertyChanged(nameof(CanInstallThx));
        try
        {
            _thxStatus = await ThxHeadsetAdmission.InstallComponentsAsync(
                Connection.ProductId, cancellationToken, progress);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or HttpRequestException or
                InvalidOperationException)
        {
            _thxErrorText = AppStrings.Text("RazerHeadsetThxDownloadFailed");
        }
        finally
        {
            _thxBusy = false;
            ThxProgress.Reset();
            NotifyStateChanged();
        }
    }

    public Task RefreshThxAsync(CancellationToken cancellationToken = default) =>
        _thxBusy ? _thxRefresh : _thxRefresh = RefreshThxCoreAsync(cancellationToken);

    private async Task RefreshThxCoreAsync(CancellationToken cancellationToken)
    {
        _thxBusy = true;
        await Task.Yield(); // Publish _thxRefresh before synchronous notification handlers can re-enter.
        _thxErrorText = string.Empty;
        NotifyStateChanged();
        try
        {
            var status = await Task.Run(async () =>
            {
                if (ThxHeadsetAdmission.Check(Connection.ProductId) is { RebootRequired: true } rebootStatus)
                    return await ThxHeadsetAdmission.TryClearPendingRebootAsync(
                        Connection.ProductId, Connection.ContainerId, diagnostic: null, cancellationToken)
                        .ConfigureAwait(false) ?? rebootStatus;
                return await ThxHeadsetAdmission.CheckAsync(Connection.ProductId, cancellationToken).ConfigureAwait(false);
            }, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _thxStatus = status;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _thxErrorText = error.Message;
            throw;
        }
        finally
        {
            _thxBusy = false;
            NotifyStateChanged();
        }
    }
}
