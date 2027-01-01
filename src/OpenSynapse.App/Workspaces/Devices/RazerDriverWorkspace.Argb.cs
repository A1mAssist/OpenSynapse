using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerDriverWorkspace
{
    private Task<ComponentResult>? _argbInstall;
    public DownloadProgressState ArgbDownload { get; } = new();
    public string ArgbStatusText { get; private set; } = string.Empty;

    internal static async Task<ComponentResult> CheckArgbAsync(CancellationToken token)
    {
        if (RazerDriverRestartState.IsPending(RazerFilterDriverAdmission.ArgbProductId, clearStale: false))
            return new(ComponentStatus.Restart, AppStrings.Text("RazerDriverRestartRequired"));
        return new(await RazerFilterEndpointDiscovery.DiscoverAsync(
            RazerFilterDriverAdmission.ArgbProductId, token) is not null
            ? ComponentStatus.Installed : ComponentStatus.Missing);
    }

    internal Task<ComponentResult> InstallArgbAsync(Func<bool> connected, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!connected()) return Task.FromResult(new ComponentResult(ComponentStatus.Unavailable, AppStrings.Text("ComponentsChanged")));
        if (_argbInstall is not { IsCompleted: false }) _argbInstall = InstallArgbCoreAsync(connected);
        // Leaving either UI only detaches its observer, not the elevated installer owner.
        return _argbInstall.WaitAsync(token);
    }

    private async Task<ComponentResult> InstallArgbCoreAsync(Func<bool> connected)
    {
        await Task.Yield(); // Publish the shared task before progress notifications can re-enter.
        var operation = _argbInstall;
        var downloading = true;
        var commonPhase = false;
        SetArgbStatus(AppStrings.Text("RazerDriverChecking"));
        ArgbDownload.Report(0, 0, 0);
        try
        {
            var before = await CheckArgbAsync(CancellationToken.None);
            if (before.Status != ComponentStatus.Missing) return Finish(before);
            var package = await RazerDriverPackageCatalog.ResolveAsync(RazerFilterDriverAdmission.ArgbProductId)
                ?? throw new InvalidDataException(AppStrings.Text("RazerDriverInstallInvalidPackage"));
            var progress = new Progress<RazerDriverInstallProgress>(update =>
            {
                if (!downloading || !ReferenceEquals(operation, _argbInstall)) return;
                if (update.Stage == RazerDriverInstallStage.Downloading)
                    ArgbDownload.Report(update.BytesReceived, update.TotalBytes, update.BytesPerSecond);
            });
            SetArgbStatus(AppStrings.FormatText("RazerDriverDownloading", package.Name));
            var path = await RazerDriverInstaller.EnsurePackageAsync(package, progress);
            downloading = false;
            if (!connected()) return Finish(new(ComponentStatus.Unavailable, AppStrings.Text("ComponentsChanged")));
            // Keep the checked bytes locked until the service has staged or the UAC installer has finished.
            using var locked = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            RazerDriverInstaller.VerifyPackage(path);
            if (package.Size <= 0 || locked.Length != package.Size)
                throw new InvalidDataException(AppStrings.Text("RazerDriverInstallInvalidPackage"));
            // The PID package creates a child device; RzCommon exposes its RZCONTROL interface.
            var common = await InstallCommonAsync();
            if (common.StopUnconfirmed || common.Failure == RazerDriverInstallFailure.Cancelled)
                return Finish(new(ComponentStatus.Failed, DescribeFailure(common)));
            if (common.RequiresRestart) MarkRestart();
            if (!connected()) return Finish(new(ComponentStatus.Unavailable, AppStrings.Text("ComponentsChanged")));
            ArgbDownload.ShowInstalling();
            SetArgbStatus(AppStrings.FormatText("RazerDriverInstalling", package.Name));
            var result = await OpenSynapseServiceClient.TryInstallRazerDeviceDriverAsync(
                RazerFilterDriverAdmission.ArgbProductId, path, CancellationToken.None)
                ?? await RazerDriverInstaller.InstallAsync(RazerFilterDriverAdmission.ArgbProductId, path);
            if (result.RequiresRestart) MarkRestart();
            if (!result.Success && !RazerDriverInstaller.IsAlreadyInstalledExitCode(result.ExitCode))
                return Finish(new(ComponentStatus.Failed, DescribeFailure(result)));
            if (result.RequiresRestart || common.RequiresRestart) return Finish(RestartRequired());
            ushort[] candidates = [RazerFilterDriverAdmission.ArgbProductId];
            await EnsureDriverServicesStartedAsync(candidates, CancellationToken.None);
            var endpointReady = await WaitForEndpointAsync(candidates, CancellationToken.None);
            if (!endpointReady)
            {
                // A silent vendor install can stage the INF without attaching its filter.
                var bind = await OpenSynapseServiceClient.TryBindRazerFilterAsync(candidates[0], CancellationToken.None)
                    ?? await RazerFilterInfBinder.ApplyAsync(candidates[0], CancellationToken.None);
                if (bind.RequiresRestart) MarkRestart();
                if (!bind.Applied) return Finish(new(ComponentStatus.Failed,
                    AppStrings.FormatText("RazerDriverInstallFailed", bind.Error)));
                if (bind.RequiresRestart) return Finish(RestartRequired());
                await EnsureDriverServicesStartedAsync(candidates, CancellationToken.None);
                endpointReady = await WaitForEndpointAsync(candidates, CancellationToken.None);
                if (!endpointReady)
                {
                    common = await InstallCommonAsync();
                    if (common.RequiresRestart) { MarkRestart(); return Finish(RestartRequired()); }
                    if (!common.Success) return Finish(new(ComponentStatus.Failed, DescribeFailure(common)));
                    endpointReady = await WaitForEndpointAsync(candidates, CancellationToken.None);
                }
            }
            return Finish(endpointReady
                ? new(ComponentStatus.Installed) : new(ComponentStatus.Failed, AppStrings.Text("RazerDriverEndpointPending")));
        }
        catch (OperationCanceledException) { return Finish(new(ComponentStatus.Failed, AppStrings.Text("RazerDriverInstallTimeout"))); }
        catch (DedicatedGpuOperationUncertainException) { return Finish(new(ComponentStatus.Failed, AppStrings.Text("RazerDriverInstallUncertain"))); }
        catch (Exception error) when (RuntimeErrors.IsExpected(error) || error is InvalidDataException or HttpRequestException or System.Text.Json.JsonException)
        {
            return Finish(new(ComponentStatus.Failed, AppStrings.FormatText("RazerDriverInstallFailed", error.Message)));
        }
        finally { downloading = commonPhase = false; ArgbDownload.Reset(); }

        async Task<RazerDriverInstallResult> InstallCommonAsync()
        {
            commonPhase = true;
            SetArgbStatus(AppStrings.Text("RazerDriverCommonInstalling"));
            ArgbDownload.ShowInstalling();
            var progress = new Progress<RazerDriverInstallProgress>(update =>
            {
                if (!commonPhase || !ReferenceEquals(operation, _argbInstall)) return;
                if (update.Stage == RazerDriverInstallStage.DownloadingCommon)
                {
                    ArgbDownload.Reset();
                    ArgbDownload.Report(update.BytesReceived, update.TotalBytes, update.BytesPerSecond);
                    SetArgbStatus(AppStrings.Text("RazerDriverCommonDownloading"));
                }
                else { ArgbDownload.ShowInstalling(); SetArgbStatus(AppStrings.Text("RazerDriverCommonInstalling")); }
            });
            try
            {
                var installed = await OpenSynapseServiceClient.TryInstallRazerCommonWithResultAsync(CancellationToken.None)
                    ?? await RazerCommonDriverInstaller.InstallAsync(progress, CancellationToken.None);
                await RazerCommonDriverInstaller.EnsureStartedAsync(CancellationToken.None);
                return installed;
            }
            finally { commonPhase = false; }
        }

        void MarkRestart()
        {
            if (!RazerDriverRestartState.MarkPending(RazerFilterDriverAdmission.ArgbProductId))
                _diagnosticLog.TryWrite("razer-driver", "Could not persist ARGB restart request.");
        }

        ComponentResult RestartRequired() => new(ComponentStatus.Restart, AppStrings.Text("RazerDriverRestartRequired"));

        ComponentResult Finish(ComponentResult result)
        {
            SetArgbStatus(result.Detail ?? AppStrings.Text("RazerDriverInstalledOnline"));
            return result;
        }
    }

    private void SetArgbStatus(string text)
    {
        ArgbStatusText = text;
        OnPropertyChanged(nameof(ArgbStatusText));
        _diagnosticLog.TryWrite("razer-driver", $"ARGB: {text}");
    }
}
