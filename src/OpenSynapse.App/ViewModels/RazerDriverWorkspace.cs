using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Finds connected Razer peripherals whose RZCONTROL filter driver is absent
/// and installs the official per-device package. Playback still falls back to
/// SendInput when a device has no package, but every catalogued peripheral can
/// get the same driver path Synapse uses.
/// </summary>
public sealed partial class RazerDriverWorkspace : INotifyPropertyChanged
{
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly ObservableCollection<RazerDriverRowViewModel> _missing = [];
    private readonly HashSet<ushort> _installedProductIds = [];
    private IReadOnlySet<ushort>? _presentProductIds;
    private IReadOnlySet<string>? _presentInstanceIds;
    private bool _isBusy;
    private string _statusText = string.Empty;
    private bool _downloadPhaseActive;

    public RazerDriverWorkspace(LocalDiagnosticLog diagnosticLog)
    {
        _diagnosticLog = diagnosticLog;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<RazerDriverRowViewModel> Missing => _missing;

    public DownloadProgressState Download { get; } = new();

    public bool HasMissing => _missing.Count > 0;

    public bool CanInstall => !_isBusy && _missing.Any(static row => row.Package is not null && !row.RestartPending);
    public bool HasRestartPending => _missing.Any(static row => row.RestartPending);

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value) return;
            _isBusy = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanInstall));
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value) return;
            _statusText = value;
            OnPropertyChanged();
        }
    }

    public Task RefreshAsync(CancellationToken cancellationToken = default) => RefreshRowsAsync(cancellationToken);

    private async Task<bool> RefreshRowsAsync(CancellationToken cancellationToken, IReadOnlySet<ushort>? selected = null)
    {
        if (_isBusy)
        {
            return false;
        }

        IsBusy = true;
        StatusText = AppStrings.Text("RazerDriverChecking");
        try
        {
            var checks = await Task.Run(() => ScanAsync(cancellationToken, selected: selected), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (selected is null) _missing.Clear();
            else foreach (var old in _missing.Where(r => selected.Contains(r.ProductIdValue)).ToArray()) _missing.Remove(old);
            foreach (var check in checks.OrderBy(static item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                var row = new RazerDriverRowViewModel(check.Name, check.ProductId, check.Package, check.Candidates)
                {
                    IsInstalled = check.Status != FilterStatus.Missing,
                    RestartPending = check.Status == FilterStatus.RestartRequired,
                };
                if (row.IsInstalled)
                    row.StatusText = AppStrings.Text(row.RestartPending ? "RazerDriverRestartRequired" :
                        check.Status == FilterStatus.EndpointPending ? "RazerDriverEndpointPending" : "RazerDriverFilterMissing");
                _missing.Add(row);
            }

            StatusText = _missing.Count == 0
                ? AppStrings.Text("RazerDriverAllReady")
                : _missing.All(static row => row.RestartPending)
                    ? AppStrings.Text("RazerDriverRestartSummary")
                    : _missing.All(static row => row.IsInstalled)
                        ? AppStrings.FormatText("RazerDriverPendingCount", _missing.Count)
                        : AppStrings.FormatText("RazerDriverMissingCount", _missing.Count);
            _diagnosticLog.TryWrite("razer-driver", StatusText);
            OnPropertyChanged(nameof(HasMissing));
            OnPropertyChanged(nameof(CanInstall));
            OnPropertyChanged(nameof(HasRestartPending));
            return true;
        }
        catch (OperationCanceledException)
        {
            StatusText = string.Empty;
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
                UnauthorizedAccessException or System.ComponentModel.Win32Exception or
                System.Text.Json.JsonException)
        {
            StatusText = AppStrings.FormatText("RazerDriverCheckFailed", exception.Message);
            _diagnosticLog.TryWrite("razer-driver", StatusText);
        }
        finally
        {
            IsBusy = false;
        }
        return false;
    }

    private enum FilterStatus { Missing, RestartRequired, EndpointPending, FilterMissing, Ready }
    private sealed record DriverCheck(string Name, ushort ProductId, RazerDriverPackage? Package,
        IReadOnlyList<ushort> Candidates, FilterStatus Status);

    // IsBusy excludes installs while we inspect the catalog, services and HID registry.
    // Only the caller publishes translated, observable rows on the UI thread.
    private async Task<List<DriverCheck>> ScanAsync(CancellationToken cancellationToken, bool passive = false,
        IReadOnlySet<ushort>? selected = null)
    {
        // The user asked for a check, so it must reflect the current topology.
        WindowsHidDiscovery.InvalidateInterfaceCache();
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(0x1532, cancellationToken).ConfigureAwait(false);
        var (products, instances) = PresentInterfaces(interfaces);
        if (!passive && interfaces.Count > 0) (_presentProductIds, _presentInstanceIds) = (products, instances);
        var endpoints = await RazerFilterEndpointDiscovery.DiscoverAllAsync(cancellationToken).ConfigureAwait(false);
        var ready = BuildReadySet(endpoints);

        var rows = new List<DriverCheck>();
        foreach (var group in interfaces.GroupBy(static item => item.ProductId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var productId = group.Key;
            if (selected is not null && !selected.Contains(productId)) continue;
            // Blade models have a separate Fn driver card.
            if (productId == RazerFilterDriverAdmission.ArgbProductId ||
                !RazerFilterDriverAdmission.NeedsFilterDriver(productId) ||
                RazerDeviceRegistry.BuiltIn.Find(0x1532, productId)?.Category == DeviceCategory.Laptop ||
                !RazerDriverPackageCatalog.TryGetEntry(productId, out var entry))
                continue;

            var candidates = RazerDriverPackageCatalog.GetCandidateProductIds(productId, entry);
            var name = group.Select(static item => item.ProductName)
                .FirstOrDefault(static value => !string.IsNullOrWhiteSpace(value)) ?? entry.Name;
            var restartPending = candidates.Any(id => RazerDriverRestartState.IsPending(id, clearStale: !passive)) ||
                group.Any(item => item.RequiresRestart);
            var coveredInterfaces = RazerFilterInfBinder.FindCoveredInterfaces(candidates);
            // The endpoint only proves the package reached the device stack. A mouse
            // endpoint can exist while its keyboard collections still run on kbdhid,
            // and macro injection needs those collections. Keep the row so the page
            // can say "filter missing" and offer the repair path.
            var hasEndpoint = candidates.Any(ready.Contains);
            if (!restartPending && hasEndpoint && RazerFilterInfBinder
                    .InspectAttachment(
                        candidates,
                        presentProductIds: products,
                        coveredInterfaces: coveredInterfaces,
                        presentInstanceIds: instances)
                    .IsAttached)
            {
                if (passive) rows.Add(new(name, productId, null, candidates, FilterStatus.Ready));
                continue;
            }

            var package = passive ? null : await RazerDriverPackageCatalog
                .ResolveAsync(productId, cancellationToken)
                .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var status = restartPending ? FilterStatus.RestartRequired : FilterStatus.Missing;
            if (!restartPending && (hasEndpoint || (!passive && _installedProductIds.Overlaps(candidates)) || IsPackageInstalled(candidates)))
            {
                // The package is installed but the endpoint is still missing. Start
                // the per-device service once, then report whether the filter is
                // actually attached or only staged.
                if (!passive) await EnsureDriverServicesStartedAsync(candidates, cancellationToken).ConfigureAwait(false);
                var attachment = RazerFilterInfBinder.InspectAttachment(
                    candidates,
                    presentProductIds: products,
                    coveredInterfaces: coveredInterfaces,
                    presentInstanceIds: instances);
                if (!passive) _diagnosticLog.TryWrite(
                    "razer-driver",
                    $"Razer filter {productId} refresh attached={attachment.IsAttached}; " +
                    $"dkm={RazerFilterInfBinder.IsDkmAttached(productId)}; " +
                    $"keyboard={attachment.AttachedKeyboardInstances}/{attachment.KeyboardInstances}; " +
                    $"missing: {string.Join(", ", RazerFilterInfBinder.FindUnfilteredKeyboardInstances(candidates, presentProductIds: _presentProductIds, coveredInterfaces: coveredInterfaces, presentInstanceIds: _presentInstanceIds))}");
                status = attachment.IsAttached ? FilterStatus.EndpointPending :
                    RazerFilterInfBinder.IsLowerFilterPendingRestart(candidates)
                        ? FilterStatus.RestartRequired : FilterStatus.FilterMissing;
            }
            rows.Add(new(name, productId, package, candidates, status));
        }
        return rows;
    }

    public Task InstallAsync(CancellationToken cancellationToken = default) => InstallRowsAsync(null, cancellationToken);

    private async Task InstallRowsAsync(IReadOnlySet<ushort>? selected, CancellationToken cancellationToken)
    {
        var installRows = _missing.Where(row => row.Package is not null && !row.RestartPending &&
            (selected is null || selected.Contains(row.ProductIdValue))).ToArray();
        if (IsBusy || installRows.Length == 0) return;
        IsBusy = true;
        Download.Reset();
        var installed = 0;
        var commonMayBindLate = false;
        foreach (var row in installRows) row.InstallFailed = false;
        try
        {
            var commonProgress = new Progress<RazerDriverInstallProgress>(ApplyProgress);
            _downloadPhaseActive = true;
            var commonViaService = await OpenSynapseServiceClient
                .TryInstallRazerCommonWithResultAsync(cancellationToken)
                .ConfigureAwait(true);
            var common = commonViaService ?? await RazerCommonDriverInstaller
                    .InstallAsync(commonProgress, cancellationToken)
                    .ConfigureAwait(true);
            _downloadPhaseActive = false;
            _diagnosticLog.TryWrite("razer-driver",
                $"RzCommon: success={common.Success}, exit={common.ExitCode}, restart={common.RequiresRestart}");
            if (common.Success)
            {
                commonMayBindLate = RazerDriverInstaller.IsAlreadyInstalledExitCode(common.ExitCode);
                if (common.RequiresRestart)
                    foreach (var row in installRows) MarkRestartPending(row);
            }
            else
            {
                var commonMessage = DescribeFailure(common);
                _diagnosticLog.TryWrite(
                    "razer-driver",
                    $"RzCommon: {common.Error ?? commonMessage}");
                commonMayBindLate = true;
                if (common.Failure == RazerDriverInstallFailure.Cancelled)
                {
                    foreach (var row in installRows)
                    {
                        row.StatusText = commonMessage;
                    }

                    StatusText = commonMessage;
                    return;
                }
            }

            if (await RazerCommonDriverInstaller.EnsureStartedAsync(cancellationToken)
                    .ConfigureAwait(true) is { } serviceError)
            {
                _diagnosticLog.TryWrite(
                    "razer-driver",
                    $"RzCommon start failed: {serviceError}");
            }

            var packages = installRows
                .Where(static row => row.Package is not null)
                .Select(static row => row.Package!)
                .DistinctBy(static package => package.Url, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            foreach (var package in packages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (var row in installRows.Where(row =>
                             string.Equals(row.Package?.Url, package.Url, StringComparison.OrdinalIgnoreCase)))
                {
                    row.StatusText = AppStrings.Text("RazerDriverWaiting");
                }

                var progress = new Progress<RazerDriverInstallProgress>(ApplyProgress);
                var rowsForPackage = installRows.Where(row =>
                        string.Equals(row.Package?.Url, package.Url, StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                StatusText = AppStrings.FormatText("RazerDriverDownloading", package.Name);
                string packagePath;
                _downloadPhaseActive = true;
                try
                {
                    // Download in the app so the user's proxy applies and the UI
                    // gets progress; the elevated service only runs the installer.
                    packagePath = await RazerDriverInstaller
                        .EnsurePackageAsync(package, progress, cancellationToken)
                        .ConfigureAwait(true);
                }
                catch (Exception exception) when (
                    exception is HttpRequestException or IOException or
                        InvalidDataException or UnauthorizedAccessException)
                {
                    _downloadPhaseActive = false;
                    var message = AppStrings.Text("RazerDriverDownloadFailed");
                    foreach (var row in rowsForPackage)
                    {
                        row.InstallFailed = true;
                        row.StatusText = message;
                    }
                    StatusText = message;
                    _diagnosticLog.TryWrite(
                        "razer-driver",
                        $"Download {package.Name} failed: {exception.Message}");
                    Download.Reset();
                    continue;
                }

                _downloadPhaseActive = false;
                Download.Reset();
                StatusText = AppStrings.FormatText("RazerDriverInstalling", package.Name);
                var serviceResult = await OpenSynapseServiceClient
                    .TryInstallRazerDeviceDriverAsync(
                        rowsForPackage[0].ProductIdValue, packagePath, cancellationToken)
                    .ConfigureAwait(true);
                var result = serviceResult ??
                    await RazerDriverInstaller.InstallAsync(
                            rowsForPackage[0].ProductIdValue, packagePath, progress, cancellationToken)
                        .ConfigureAwait(true);
                _diagnosticLog.TryWrite("razer-driver",
                    $"{package.Name}: success={result.Success}, exit={result.ExitCode}, restart={result.RequiresRestart}");
                if (result.RequiresRestart)
                    foreach (var row in rowsForPackage) MarkRestartPending(row);
                if (!result.Success &&
                    !RazerDriverInstaller.IsAlreadyInstalledExitCode(result.ExitCode))
                {
                    var message = DescribeFailure(result);
                    foreach (var row in rowsForPackage)
                    {
                        row.InstallFailed = true;
                        row.StatusText = message;
                    }
                }
                else
                {
                    installed++;
                    foreach (var row in rowsForPackage)
                    {
                        row.IsInstalled = true;
                        foreach (var productId in row.CandidateProductIds)
                        {
                            _installedProductIds.Add(productId);
                        }

                        if (row.RestartPending)
                        {
                            row.StatusText = AppStrings.Text("RazerDriverRestartRequired");
                            continue;
                        }

                        // The install re-enumerates the device; re-read the live
                        // instances before judging which ones are present.
                        await RefreshPresentInterfacesAsync(cancellationToken).ConfigureAwait(true);
                        await EnsureDriverServicesStartedAsync(
                            row.CandidateProductIds, cancellationToken).ConfigureAwait(true);
                        row.EndpointVerified = await WaitForEndpointAsync(
                            row.CandidateProductIds, cancellationToken).ConfigureAwait(true);
                        var coveredInterfaces = RazerFilterInfBinder.FindCoveredInterfaces(row.CandidateProductIds);
                        var attachment = RazerFilterInfBinder.InspectAttachment(
                            row.CandidateProductIds,
                            presentProductIds: _presentProductIds,
                            coveredInterfaces: coveredInterfaces,
                            presentInstanceIds: _presentInstanceIds);
                        if (!row.EndpointVerified || !attachment.IsAttached)
                        {
                            // A silent vendor install only stages the filter INF. A staged
                            // INF never reaches the device stack, so bind it explicitly;
                            // a reboot alone cannot do this.
                            var serviceBind = await OpenSynapseServiceClient
                                .TryBindRazerFilterAsync(row.ProductIdValue, cancellationToken)
                                .ConfigureAwait(true);
                            var bind = serviceBind ?? await RazerFilterInfBinder
                                .ApplyAsync(row.ProductIdValue, cancellationToken)
                                .ConfigureAwait(true);
                            _diagnosticLog.TryWrite("razer-driver",
                                $"Razer filter bind {row.ProductId}: status={bind.Status}, restart={bind.RequiresRestart}, error={bind.Error ?? "-"}");
                            if (bind.RequiresRestart)
                            {
                                if (bind.Status == RazerFilterBindStatus.Failed)
                                {
                                    row.InstallFailed = true;
                                    row.StatusText = AppStrings.FormatText("RazerDriverInstallFailed", bind.Error);
                                }
                                MarkRestartPending(row);
                                continue;
                            }
                            if (bind.Status == RazerFilterBindStatus.NoStagedInf)
                            {
                                row.StatusText = AppStrings.Text("RazerDriverNoStagedInf");
                                _diagnosticLog.TryWrite(
                                    "razer-driver",
                                    $"Razer filter bind {row.ProductId}: no staged INF");
                                continue;
                            }

                            if (bind.Status == RazerFilterBindStatus.Failed)
                            {
                                // Another staged INF may still have attached; the
                                // attachment check below decides what to tell the user.
                                _diagnosticLog.TryWrite(
                                    "razer-driver",
                                    $"Razer filter bind {row.ProductId}: {bind.Error ?? "unknown"}");
                            }

                            await EnsureDriverServicesStartedAsync(
                                row.CandidateProductIds, cancellationToken).ConfigureAwait(true);
                            await RefreshPresentInterfacesAsync(cancellationToken).ConfigureAwait(true);
                            attachment = RazerFilterInfBinder.InspectAttachment(
                                row.CandidateProductIds,
                                presentProductIds: _presentProductIds,
                                coveredInterfaces: coveredInterfaces,
                                presentInstanceIds: _presentInstanceIds);
                            _diagnosticLog.TryWrite(
                                "razer-driver",
                                $"Razer filter {row.ProductId} attached={attachment.IsAttached}; " +
                                $"dkm={RazerFilterInfBinder.IsDkmAttached(row.CandidateProductIds[0])}; " +
                                $"keyboard={attachment.AttachedKeyboardInstances}/{attachment.KeyboardInstances}; " +
                                $"instances: {string.Join(", ", RazerFilterInfBinder.FindInstances(row.CandidateProductIds, presentProductIds: _presentProductIds, presentInstanceIds: _presentInstanceIds))}; " +
                                $"missing: {string.Join(", ", RazerFilterInfBinder.FindUnfilteredKeyboardInstances(row.CandidateProductIds, presentProductIds: _presentProductIds, coveredInterfaces: coveredInterfaces, presentInstanceIds: _presentInstanceIds))}");
                            if (!attachment.IsAttached)
                            {
                                row.RestartPending = RazerFilterInfBinder
                                    .IsLowerFilterPendingRestart(row.CandidateProductIds);
                                if (row.RestartPending) MarkRestartPending(row);
                                row.StatusText = row.RestartPending
                                    ? AppStrings.Text("RazerDriverRestartRequired")
                                    : AppStrings.Text("RazerDriverFilterMissing");
                                continue;
                            }

                            row.EndpointVerified = await WaitForEndpointAsync(
                                row.CandidateProductIds, cancellationToken, attempts: 10)
                                .ConfigureAwait(true);
                            if (!row.EndpointVerified && commonMayBindLate)
                            {
                                // The filter has created RAZER\DeviceContol by now, so
                                // RzCommon can finally bind and expose the endpoint.
                                var commonRetry = await RazerCommonDriverInstaller
                                    .InstallAsync(commonProgress, cancellationToken)
                                    .ConfigureAwait(true);
                                commonMayBindLate = false;
                                _diagnosticLog.TryWrite(
                                    "razer-driver",
                                    commonRetry.Success
                                        ? "RzCommon bound after the filter attached."
                                        : $"RzCommon after filter attach: {DescribeFailure(commonRetry)}");
                                if (commonRetry.Success)
                                {
                                    if (commonRetry.RequiresRestart)
                                    {
                                        foreach (var pendingRow in installRows) MarkRestartPending(pendingRow);
                                        break;
                                    }
                                    row.EndpointVerified = await WaitForEndpointAsync(
                                        row.CandidateProductIds, cancellationToken, attempts: 10)
                                        .ConfigureAwait(true);
                                }
                            }

                            if (!row.EndpointVerified)
                            {
                                row.StatusText = AppStrings.Text("RazerDriverEndpointPending");
                                continue;
                            }
                        }

                        row.StatusText = AppStrings.Text("RazerDriverInstalledOnline");
                        _missing.Remove(row);
                    }
                }
            }

            StatusText = _missing.Count == 0
                ? AppStrings.FormatText("RazerDriverInstallSummary", installed)
                : _missing.All(static row => row.RestartPending && !row.InstallFailed)
                    ? AppStrings.Text("RazerDriverRestartSummary")
                    : AppStrings.FormatText("RazerDriverInstallSummaryPartial", installed, _missing.Count);
            OnPropertyChanged(nameof(HasMissing));
            OnPropertyChanged(nameof(CanInstall));
            OnPropertyChanged(nameof(HasRestartPending));
            _diagnosticLog.TryWrite("razer-driver", StatusText);
        }
        catch (OperationCanceledException)
        {
            StatusText = AppStrings.Text("RazerDriverInstallCancelled");
        }
        catch (DedicatedGpuOperationUncertainException)
        {
            StatusText = AppStrings.Text("RazerDriverInstallUncertain");
            _diagnosticLog.TryWrite("razer-driver", StatusText);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidOperationException or
                UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            StatusText = AppStrings.FormatText("RazerDriverInstallFailed", exception.Message);
            _diagnosticLog.TryWrite("razer-driver", StatusText);
        }
        finally
        {
            _downloadPhaseActive = false;
            Download.Reset();
            IsBusy = false;
        }
    }

    private void ApplyProgress(RazerDriverInstallProgress update)
    {
        if (update.Stage is RazerDriverInstallStage.Downloading or
            RazerDriverInstallStage.DownloadingCommon)
        {
            if (!_downloadPhaseActive) return;
            Download.Report(update.BytesReceived, update.TotalBytes, update.BytesPerSecond);
        }
        else
        {
            Download.Reset();
        }

        StatusText = update.Stage switch
        {
            RazerDriverInstallStage.Downloading =>
                AppStrings.FormatText("RazerDriverDownloading", update.PackageName),
            RazerDriverInstallStage.DownloadingCommon =>
                AppStrings.Text("RazerDriverCommonDownloading"),
            RazerDriverInstallStage.InstallingCommon =>
                AppStrings.Text("RazerDriverCommonInstalling"),
            _ => AppStrings.FormatText("RazerDriverInstalling", update.PackageName),
        };
    }

    internal static string DescribeFailure(RazerDriverInstallResult result)
    {
        var message = result.Failure switch
        {
            RazerDriverInstallFailure.Cancelled =>
                AppStrings.Text("RazerDriverInstallCancelled"),
            RazerDriverInstallFailure.Timeout =>
                AppStrings.Text("RazerDriverInstallTimeout"),
            RazerDriverInstallFailure.ExitCode =>
                result.Error is { Length: > 0 } error
                    ? AppStrings.FormatText("RazerDriverInstallFailed", error)
                    : AppStrings.FormatText("RazerDriverInstallExitCode", $"0x{result.ExitCode:X8}"),
            RazerDriverInstallFailure.InvalidPackage when IsCommonCabFailure(result.Error) =>
                AppStrings.Text("RazerDriverCommonOffline"),
            RazerDriverInstallFailure.DownloadFailed when IsCommonCabFailure(result.Error) =>
                AppStrings.Text("RazerDriverCommonOffline"),
            RazerDriverInstallFailure.InvalidPackage =>
                AppStrings.Text("RazerDriverInstallInvalidPackage"),
            RazerDriverInstallFailure.DownloadFailed =>
                AppStrings.Text("RazerDriverDownloadFailed"),
            RazerDriverInstallFailure.StartFailed =>
                AppStrings.Text("RazerDriverInstallStartFailed"),
            _ => AppStrings.FormatText("RazerDriverInstallFailed", result.Error ?? string.Empty),
        };
        return result.Error is { Length: > 0 } detail && !IsCommonCabFailure(detail) &&
            result.Failure is (RazerDriverInstallFailure.InvalidPackage or
                RazerDriverInstallFailure.DownloadFailed or RazerDriverInstallFailure.StartFailed)
            ? message + Environment.NewLine + detail
            : message;
    }

    private static bool IsCommonCabFailure(string? error) =>
        error is not null &&
        (error.StartsWith(RazerCommonDriverInstaller.CabNotFound, StringComparison.Ordinal) ||
            error.StartsWith(RazerCommonDriverInstaller.CabNetwork, StringComparison.Ordinal) ||
            error.StartsWith(RazerCommonDriverInstaller.CabVerification, StringComparison.Ordinal));

    /// <summary>
    /// The vendor package keeps its uninstaller under this per-product folder,
    /// which is the only durable trace of an install whose endpoint is still
    /// pending a restart. Synapse 3 writes ProgramData; the old per-user folder
    /// stays as a compatibility fallback.
    /// </summary>
    private static bool IsPackageInstalled(IReadOnlyList<ushort> candidates) =>
        RazerDriverIdentity.IsPackageInstalled(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            candidates);

    private static HashSet<ushort> BuildReadySet(IEnumerable<string> endpoints) =>
        RazerDriverIdentity.ExpandReady(
            endpoints
                .Select(RazerDriverIdentity.TryParseEndpointProductId)
                .Where(static id => id is not null)
                .Select(static id => id!.Value));

    private static (HashSet<ushort>, HashSet<string>) PresentInterfaces(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces)
    {
        return (interfaces.Select(static item => item.ProductId).ToHashSet(), interfaces
            .Select(static item => RazerFilterInfBinder.TryGetHidRegistryInstanceId(item.DevicePath))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    private async Task RefreshPresentInterfacesAsync(CancellationToken cancellationToken)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
            0x1532,
            cancellationToken).ConfigureAwait(true);
        // Re-enumerating a device can briefly leave the bus empty.
        if (interfaces.Count > 0) (_presentProductIds, _presentInstanceIds) = PresentInterfaces(interfaces);
    }

    private static async Task EnsureDriverServicesStartedAsync(
        IReadOnlyList<ushort> candidates,
        CancellationToken cancellationToken)
    {
        foreach (var productId in candidates)
        {
            var serviceName = $"RzDev_{productId:X4}";
            try
            {
                if (await OpenSynapseServiceClient
                        .TryStartDriverServiceAsync(serviceName, cancellationToken)
                        .ConfigureAwait(true))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                // The service did not answer in time; try the in-process start.
            }

            if (WindowsServiceControl.TryStart(serviceName, out _))
            {
                return;
            }
        }
    }

    private static async Task<bool> WaitForEndpointAsync(
        IReadOnlyList<ushort> candidates,
        CancellationToken cancellationToken,
        int attempts = 6)
    {
        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var endpoints = await RazerFilterEndpointDiscovery
                .DiscoverAllAsync(cancellationToken).ConfigureAwait(false);
            if (endpoints.Any(path => candidates.Any(productId =>
                    RazerFilterEndpointDiscovery.MatchesProduct(path, productId))))
            {
                return true;
            }

            if (attempt < attempts - 1)
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
        }

        return false;
    }

    private void MarkRestartPending(RazerDriverRowViewModel row)
    {
        row.RestartPending = true;
        if (!row.InstallFailed) row.StatusText = AppStrings.Text("RazerDriverRestartRequired");
        if (!_missing.Contains(row)) _missing.Add(row);
        if (!RazerDriverRestartState.MarkPending(row.ProductIdValue))
            _diagnosticLog.TryWrite("razer-driver", $"Could not persist restart request for {row.ProductId}.");
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(HasRestartPending));
        OnPropertyChanged(nameof(CanInstall));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class RazerDriverRowViewModel : INotifyPropertyChanged
{
    private string _statusText = AppStrings.Text("RazerDriverMissingStatus");

    internal RazerDriverRowViewModel(
        string name,
        ushort productId,
        RazerDriverPackage? package,
        IReadOnlyList<ushort> candidateProductIds)
    {
        Name = name;
        ProductId = productId.ToString("X4");
        ProductIdValue = productId;
        Package = package;
        CandidateProductIds = candidateProductIds;
        Detail = package is null
            ? AppStrings.FormatText("RazerDriverUnavailableDetail", ProductId)
            : AppStrings.FormatText("RazerDriverDetail", ProductId, package.Version);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }
    public string ProductId { get; }
    public string Detail { get; }
    internal ushort ProductIdValue { get; }
    internal RazerDriverPackage? Package { get; }
    internal IReadOnlyList<ushort> CandidateProductIds { get; }
    internal bool IsInstalled { get; set; }
    internal bool InstallFailed { get; set; }
    internal bool EndpointVerified { get; set; }
    internal bool RestartPending { get; set; }

    public string StatusText
    {
        get => _statusText;
        internal set
        {
            if (_statusText == value) return;
            _statusText = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
        }
    }
}
