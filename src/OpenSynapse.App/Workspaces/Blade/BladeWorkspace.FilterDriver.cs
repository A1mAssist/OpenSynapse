using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.ViewModels;

public sealed partial class BladeWorkspace
{
    private bool _filterDriverInstalling;
    private ushort _filterDriverStatusProductId;
    private string _filterDriverStatusText = string.Empty;
    private readonly Dictionary<ushort, bool> _filterDriverRestartPending = [];

    private bool FilterDriverRestartPending
    {
        get
        {
            var productId = _blade._bladeProductId;
            if (!_filterDriverRestartPending.TryGetValue(productId, out var pending))
                _filterDriverRestartPending[productId] = pending = productId != 0 && RazerDriverRestartState.IsPending(productId);
            return pending;
        }
    }

    public DownloadProgressState FilterDriverProgress { get; } = new();
    public bool CanInstallFilterDriver => !_filterDriverInstalling && !IsDisposed &&
        !string.IsNullOrWhiteSpace(FilterDriverDownloadUri) &&
        !FilterDriverRestartPending;
    public string FilterDriverStatusText => _filterDriverStatusProductId == _blade._bladeProductId &&
        !string.IsNullOrEmpty(_filterDriverStatusText) ? _filterDriverStatusText
        : FilterDriverRestartPending
            ? AppStrings.Text("RazerDriverRestartRequired") : string.Empty;
    public Visibility FilterDriverStatusVisibility => string.IsNullOrEmpty(FilterDriverStatusText)
        ? Visibility.Collapsed : Visibility.Visible;

    public Task InstallFilterDriverAsync(CancellationToken cancellationToken = default) =>
        InstallFilterDriverWithResultAsync(cancellationToken);

    internal async Task<RazerDriverInstallResult?> InstallFilterDriverWithResultAsync(CancellationToken cancellationToken)
    {
        if (!CanInstallFilterDriver) return null;
        var productId = _blade._bladeProductId;
        var deviceId = BladeDescriptor?.Id;
        _filterDriverStatusProductId = productId;
        _filterDriverInstalling = true;
        FilterDriverProgress.Report(0, 0, 0);
        SetFilterDriverStatus(AppStrings.Text("RazerDriverChecking"));
        NotifyFilterDriverState();
        try
        {
            var package = await RazerDriverPackageCatalog.ResolveAsync(productId, cancellationToken)
                ?? throw new InvalidDataException(AppStrings.Text("RazerDriverInstallInvalidPackage"));
            var progress = new Progress<RazerDriverInstallProgress>(update =>
            {
                if (_filterDriverInstalling && update.Stage == RazerDriverInstallStage.Downloading)
                    FilterDriverProgress.Report(update.BytesReceived, update.TotalBytes, update.BytesPerSecond);
            });
            SetFilterDriverStatus(AppStrings.FormatText("RazerDriverDownloading", package.Name));
            var path = await RazerDriverInstaller.EnsurePackageAsync(package, progress, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDisposed || productId != _blade._bladeProductId ||
                !StringComparer.OrdinalIgnoreCase.Equals(deviceId, BladeDescriptor?.Id))
            {
                SetFilterDriverStatus(AppStrings.Text("RazerDriverInstallCancelled"));
                return null;
            }
            FilterDriverProgress.ShowInstalling();
            SetFilterDriverStatus(AppStrings.FormatText("RazerDriverInstalling", package.Name));
            var result = await OpenSynapseServiceClient.TryInstallRazerDeviceDriverAsync(productId, path, cancellationToken)
                ?? await RazerDriverInstaller.InstallAsync(productId, path, progress, cancellationToken);
            _diagnosticLog.TryWrite("razer-driver",
                $"Blade {productId:X4}: success={result.Success}, exit={result.ExitCode}, restart={result.RequiresRestart}, error={result.Error ?? "-"}");
            if (result.RequiresRestart)
            {
                _filterDriverRestartPending[productId] = true;
                if (!RazerDriverRestartState.MarkPending(productId))
                    _diagnosticLog.TryWrite("razer-driver", $"Could not persist restart request for Blade {productId:X4}.");
            }
            SetFilterDriverStatus(result.Success
                ? AppStrings.Text(result.RequiresRestart ? "RazerDriverRestartRequired" : "RazerDriverEndpointPending")
                : RazerDriverWorkspace.DescribeFailure(result) + (result.RequiresRestart
                    ? Environment.NewLine + AppStrings.Text("RazerDriverRestartRequired") : string.Empty));
            if (result.Success) RequestDeviceRefresh();
            return result;
        }
        catch (OperationCanceledException)
        {
            SetFilterDriverStatus(AppStrings.Text(cancellationToken.IsCancellationRequested
                ? "RazerDriverInstallCancelled" : "RazerDriverInstallTimeout"));
        }
        catch (DedicatedGpuOperationUncertainException)
        {
            SetFilterDriverStatus(AppStrings.Text("RazerDriverInstallUncertain"));
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception) || exception is InvalidDataException or HttpRequestException or System.Text.Json.JsonException)
        {
            SetFilterDriverStatus(AppStrings.FormatText("RazerDriverInstallFailed", exception.Message));
        }
        finally
        {
            _filterDriverInstalling = false;
            FilterDriverProgress.Reset();
            NotifyFilterDriverState();
        }
        return null;
    }

    private void SetFilterDriverStatus(string text)
    {
        _filterDriverStatusText = text;
        OnPropertyChanged(nameof(FilterDriverStatusText));
        OnPropertyChanged(nameof(FilterDriverStatusVisibility));
        _diagnosticLog.TryWrite("razer-driver", $"Blade {_filterDriverStatusProductId:X4}: {text}");
    }

    private void NotifyFilterDriverState()
    {
        OnPropertyChanged(nameof(FilterDriverVisibility));
        OnPropertyChanged(nameof(CanInstallFilterDriver));
        OnPropertyChanged(nameof(FilterDriverStatusText));
        OnPropertyChanged(nameof(FilterDriverStatusVisibility));
    }
}
