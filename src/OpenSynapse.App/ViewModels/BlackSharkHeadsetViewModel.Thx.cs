using Microsoft.UI.Xaml;
using OpenSynapse.Core.Audio;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BlackSharkHeadsetViewModel
{
    private ThxHeadsetStatus? _thxStatus;
    private bool _thxBusy;
    private string _thxErrorText = string.Empty;

    public DownloadProgressState ThxProgress { get; } = new();

    private ThxHeadsetStatus ThxStatus => _thxStatus ??=
        ThxHeadsetAdmission.IsSupported(_connection.ProductId)
            ? ThxHeadsetAdmission.Check(_connection.ProductId)
            : new ThxHeadsetStatus(ThxHeadsetAvailability.UnsupportedDevice, null);

    public Visibility ThxVisibility => ThxHeadsetAdmission.IsSupported(_connection.ProductId)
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
            "ThxInstallerCancelled" => AppStrings.Text("RazerHeadsetThxInstallCancelled"),
            "ThxInstallerBusy" => AppStrings.Text("RazerHeadsetThxInstallBusy"),
            "ThxInstallerTimeout" => AppStrings.Text("RazerHeadsetThxInstallTimeout"),
            var code when code?.StartsWith("ThxInstallerExit", StringComparison.Ordinal) == true =>
                AppStrings.FormatText(
                    "RazerHeadsetThxInstallerExited",
                    code["ThxInstallerExit".Length..]),
            var code when code?.StartsWith("ThxInstaller", StringComparison.Ordinal) == true =>
                AppStrings.Text("RazerHeadsetThxDownloadFailed"),
            _ when ThxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive =>
                AppStrings.Text("RazerHeadsetThxRejectedInstalled"),
            _ when ThxStatus.Availability == ThxHeadsetAvailability.Available =>
                AppStrings.Text("RazerHeadsetThxReady"),
            _ => string.Empty,
        };

    private bool NeedsThxInstall =>
        ThxStatus.Availability is not (ThxHeadsetAvailability.Available or
            ThxHeadsetAvailability.InstalledButInactive) ||
        (ThxStatus.Availability == ThxHeadsetAvailability.InstalledButInactive &&
            ThxStatus.ErrorCode == "ThxServiceStopped");

    public Visibility ThxInstallerVisibility =>
        NeedsThxInstall && !ThxStatus.RebootRequired
            ? ThxVisibility
            : Visibility.Collapsed;

    public bool CanInstallThx =>
        !_thxBusy && NeedsThxInstall &&
        !ThxStatus.RebootRequired;

    public async Task InstallThxComponentsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanInstallThx) return;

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
        NotifyThxStatus();
        try
        {
            _thxStatus = await ThxHeadsetAdmission.InstallComponentsAsync(
                _connection.ProductId, cancellationToken, progress);
            if (_thxStatus.Availability != ThxHeadsetAvailability.Available &&
                string.IsNullOrEmpty(_thxStatus.ErrorCode))
            {
                _thxErrorText = AppStrings.Text("RazerHeadsetThxIncomplete");
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception) || exception is HttpRequestException)
        {
            _thxErrorText = AppStrings.Text("RazerHeadsetThxDownloadFailed");
        }
        finally
        {
            _thxBusy = false;
            ThxProgress.Reset();
            NotifyThxStatus();
        }
    }

    public async Task RefreshThxAsync(CancellationToken cancellationToken = default)
    {
        await _operations.WaitAsync(cancellationToken);
        IsBusy = true;
        try
        {
            await using var service = await OpenService(cancellationToken);
            var status = await service.ReadThxAsync(cancellationToken);
            if (status.Error == "ThxRebootRequired" && await ThxHeadsetAdmission.TryClearPendingRebootAsync(
                _connection.ProductId, _connection.ContainerId, _diagnostic, cancellationToken) is { Availability: ThxHeadsetAvailability.Available })
            {
                status = await service.ReadThxAsync(cancellationToken);
            }
            ShowThxPlayback(status);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ShowThxPlayback(null);
            _thxErrorText = exception.Message;
            OnPropertyChanged(nameof(ThxStatusText));
        }
        finally { EndOperation(); }
    }

    private void ShowThxPlayback(ThxAudioStatus? status)
    {
        _hasThx = status?.State is not null;
        ThxEnabled = status?.State?.SpatialEnabled == true;
        _thxErrorText = status is { State: null } && status.Availability != ThxAudioAvailability.ComponentsUnavailable
            ? status.Error ?? AppStrings.Text("RazerHeadsetThxIncomplete") : string.Empty;
        _thxStatus = status switch
        {
            { State: not null } => new(ThxHeadsetAvailability.Available, null),
            { Error: "ThxRebootRequired" } => new(ThxHeadsetAvailability.ServiceMissing, status.Error, RebootRequired: true),
            { Error: "ThxNativeMissing" } => new(ThxHeadsetAvailability.NativeMissing, status.Error),
            { Error: "ThxServiceStopped" } => new(ThxHeadsetAvailability.InstalledButInactive, status.Error),
            { Error: "ThxServiceMissing" or "ThxServiceBroken" } => new(ThxHeadsetAvailability.ServiceMissing, status.Error),
            _ => null,
        };
        NotifyThxStatus();
        OnPropertyChanged(nameof(ProtocolAvailableCount));
        OnPropertyChanged(nameof(CapabilityText));
    }

    private void NotifyThxStatus()
    {
        OnPropertyChanged(nameof(ThxStatusText));
        OnPropertyChanged(nameof(ThxInstallerVisibility));
        OnPropertyChanged(nameof(CanInstallThx));
        OnPropertyChanged(nameof(CanEditThx));
    }
}
