using OpenSynapse.Windows.Audio;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    public async Task InstallThxComponentsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanInstallThx || !BeginOperation()) return;
        _diagnostic?.Invoke($"thx install requested pid={_connection.ProductId:X4}");

        // Progress<T> posts to the UI context. Stop accepting updates once the
        // command has finished so a queued 100% callback cannot overwrite the
        // final state with the "downloading" text.
        var finished = false;
        var progress = new Progress<ThxInstallProgress>(update =>
        {
            if (finished || !IsBusy) return;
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
            var percent = (int)Math.Round(update.Fraction * 100d);
            OperationStatusText = update.Installing
                ? AppStrings.Text("RazerHeadsetThxDownloading")
                : $"{AppStrings.Text("RazerHeadsetThxDownloading")} {percent}%";
        });
        ThxProgress.Reset();
        try
        {
            await InstallThxAsync(
                () => ThxHeadsetAdmission.InstallComponentsAsync(
                    _connection.ProductId,
                    cancellationToken,
                    progress,
                    _diagnostic),
                cancellationToken);
        }
        finally
        {
            finished = true;
            ThxProgress.Reset();
        }
    }

    private async Task InstallThxAsync(
        Func<Task<ThxHeadsetStatus>> install,
        CancellationToken cancellationToken)
    {
        try
        {
            OperationStatusText = AppStrings.Text("RazerHeadsetThxDownloading");
            if (_thxController is { } controller)
            {
                _thxController = null;
                await controller.DisposeAsync();
            }
            _thxState = null;
            _thxStatus = await install();
            _diagnostic?.Invoke(
                $"thx install availability={_thxStatus.Availability} " +
                $"error={_thxStatus.ErrorCode ?? "-"} reboot={_thxStatus.RebootRequired}");
            if (_thxStatus.Availability == ThxHeadsetAvailability.Available || _thxStatus.RebootRequired)
            {
                // Endpoint re-enumeration can outlast the installer; retry only native startup.
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    await RefreshThxAsync(cancellationToken);
                    if (_thxState is not null || _thxStatus.ErrorCode != "ThxNativeFailure" || attempt == 2) break;
                    await Task.Delay(350, cancellationToken);
                }
            }
            ErrorText = _thxStatus.RebootRequired
                ? AppStrings.Text("RazerHeadsetThxRebootRequired")
                : _thxStatus.ErrorCode switch
                {
                    "ThxInstallerUnavailable" =>
                        AppStrings.Text("RazerHeadsetThxManifestUnavailable"),
                    "ThxInstallerCancelled" =>
                        AppStrings.Text("RazerHeadsetThxInstallCancelled"),
                    "ThxInstallerBusy" =>
                        AppStrings.Text("RazerHeadsetThxInstallBusy"),
                    "ThxInstallerTimeout" =>
                        AppStrings.Text("RazerHeadsetThxInstallTimeout"),
                    "ThxAudioEndpointRefreshFailed" =>
                        AppStrings.Text("RazerHeadsetThxEndpointRefreshFailed"),
                    "ThxDownloadFailed" or "ThxDownloadVerificationFailed" =>
                        AppStrings.Text("RazerHeadsetThxDownloadFailed"),
                    var code when code?.StartsWith(
                        "ThxInstallerExit",
                        StringComparison.Ordinal) == true =>
                        AppStrings.FormatText(
                            "RazerHeadsetThxInstallerExited",
                            code["ThxInstallerExit".Length..]),
                    var code when code?.StartsWith(
                        "ThxInstaller",
                        StringComparison.Ordinal) == true =>
                        AppStrings.Text("RazerHeadsetThxDownloadFailed"),
                    _ => string.Empty,
                };
            // A silent installer that exits 0 without starting the service used to look
            // like a no-op: say what is still missing instead of resetting the card.
            if (_thxStatus.Availability != ThxHeadsetAvailability.Available &&
                string.IsNullOrEmpty(ErrorText))
            {
                ErrorText = AppStrings.Text("RazerHeadsetThxIncomplete");
            }
            OperationStatusText = _thxStatus.Availability == ThxHeadsetAvailability.Available && _thxState is not null
                ? AppStrings.Text("RazerHeadsetThxReady")
                : string.Empty;
            NotifyThxStatus();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            OperationStatusText = string.Empty;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke(
                $"thx install failed: {exception.GetType().Name}: {exception.Message}");
            ErrorText = AppStrings.Text("RazerHeadsetThxDownloadFailed");
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

}
