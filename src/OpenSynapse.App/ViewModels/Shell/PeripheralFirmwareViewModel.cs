using System.ComponentModel;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public enum PeripheralFirmwarePhase
{
    Idle, Checking, Downloading, WaitingForDevice, UpdaterStarted, Detecting,
    Complete, Unchanged, TargetNotReached, NotReconnected, Uncomparable, Cancelled, Failed,
}

public sealed class PeripheralFirmwareViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly ushort _productId;
    private readonly Func<CancellationToken, Task<RazerPeripheralFirmwareQuery>> _query;
    private readonly Func<string, IProgress<int>, CancellationToken, Task<RazerFirmwareDownloadResult>> _download;
    private readonly Func<string, RazerFirmwareInstallResult> _launch;
    private readonly Func<CancellationToken, Task<string?>> _readVersion;
    private readonly Func<CancellationToken, Task<RazerPeripheralFirmwareMaintenance.Session>> _beginMaintenance;
    private readonly Func<RazerPeripheralFirmwareMaintenance.Session?> _findMaintenance;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;
    private CancellationTokenSource? _operation;
    private RazerPeripheralFirmwareCheck? _check;
    private string? _currentVersion;
    private string? _initialVersion;
    private string? _targetVersion;
    private bool _canCompareUpgradeVersion = true;
    private string _error = string.Empty;
    private bool _cached;
    private bool _checked;
    private bool _disposed;
    private int _progress;

    public PeripheralFirmwareViewModel(
        ushort productId, string instanceId, string name, string? currentVersion,
        Func<CancellationToken, Task<string?>> readVersion,
        Func<CancellationToken, Task<RazerPeripheralFirmwareQuery>>? query = null,
        Func<string, IProgress<int>, CancellationToken, Task<RazerFirmwareDownloadResult>>? download = null,
        Func<string, RazerFirmwareInstallResult>? launch = null,
        Func<CancellationToken, Task<RazerPeripheralFirmwareMaintenance.Session>>? beginMaintenance = null)
    {
        DeviceName = name;
        _productId = productId;
        _currentVersion = KnownVersion(currentVersion);
        _readVersion = readVersion;
        _query = query ?? (token => RazerPeripheralFirmwareClient.CheckWithCacheAsync(
            productId, _currentVersion, name, token, instanceId + ":device"));
        _download = download ?? ((url, progress, token) =>
            RazerPeripheralFirmwareClient.DownloadUpdaterAsync(url, progress, token));
        _launch = launch ?? RazerPeripheralFirmwareClient.LaunchVerifiedUpdater;
        _beginMaintenance = beginMaintenance ?? (token =>
            RazerPeripheralFirmwareMaintenance.BeginAsync(productId, instanceId, token));
        _findMaintenance = () => RazerPeripheralFirmwareMaintenance.Find(productId, instanceId);
        if (_findMaintenance() is { } session)
        {
            _initialVersion = session.InitialVersion;
            _targetVersion = session.TargetVersion;
            _canCompareUpgradeVersion = session.CanCompareDeviceVersion;
            Phase = PeripheralFirmwarePhase.UpdaterStarted;
        }
        RazerPeripheralFirmwareMaintenance.Changed += MaintenanceChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public string DeviceName { get; }
    public PeripheralFirmwarePhase Phase { get; private set; }
    public RazerPeripheralFirmwareCheck? Check => _check;
    public string CurrentVersionText => _currentVersion ?? AppStrings.Text("PeripheralFirmwareUnknown");
    public string TargetVersionText => _check?.LatestVersion ?? _targetVersion ?? "—";
    public string ReleaseDateText => _check?.ReleaseDate ?? string.Empty;
    public string FileSizeText => _check?.FileSize ?? string.Empty;
    public string NotesText => string.Join("\n\n", _check?.ReleaseNotes ?? []);
    public string StepsText => string.Join("\n\n", _check?.InstallationSteps ?? []);
    public string RequirementsText => string.Join("\n", _check?.ConnectionRequirements ?? []);
    public string ComponentsText => string.Join("\n", _check?.Components.Select(c => $"{c.Name}: {c.Version}") ?? []);
    public string SourceText => _check?.SourceUrl ?? string.Empty;
    public string CheckedAtText => _check?.CheckedAt is { } time
        ? AppStrings.FormatText("PeripheralFirmwareCheckedAt", time.ToLocalTime().ToString("g")) : string.Empty;
    public string CacheText => _cached ? AppStrings.Text("PeripheralFirmwareCached") : string.Empty;
    public string ErrorText => _error;
    public bool HasError => !string.IsNullOrWhiteSpace(_error);
    public bool HasCache => _cached;
    public bool HasReleaseDate => !string.IsNullOrWhiteSpace(ReleaseDateText);
    public bool HasFileSize => !string.IsNullOrWhiteSpace(FileSizeText);
    public bool HasNotes => !string.IsNullOrWhiteSpace(NotesText);
    public bool HasSteps => !string.IsNullOrWhiteSpace(StepsText);
    public bool HasRequirements => !string.IsNullOrWhiteSpace(RequirementsText);
    public bool HasComponents => !string.IsNullOrWhiteSpace(ComponentsText);
    public bool HasSource => !string.IsNullOrWhiteSpace(SourceText);
    public bool HasCheckedAt => _check?.CheckedAt is not null;
    public bool IsMaintained => _findMaintenance() is not null;
    public bool IsBusy => Phase is PeripheralFirmwarePhase.Checking or PeripheralFirmwarePhase.Downloading
        or PeripheralFirmwarePhase.WaitingForDevice or PeripheralFirmwarePhase.Detecting;
    public bool IsDownloading => Phase == PeripheralFirmwarePhase.Downloading;
    public bool CanCheck => !_disposed && !IsBusy && !IsMaintained;
    public bool HasUpdater => _check?.TargetUrl is not null;
    public bool ShowDownload => HasUpdater && _check?.Comparison is null or > 0;
    public bool CanDownload => CanCheck && ShowDownload;
    public bool CanCancel => _operation is not null && Phase is
        PeripheralFirmwarePhase.Downloading or PeripheralFirmwarePhase.WaitingForDevice;
    public bool CanDetect => !_disposed && !IsBusy && (IsMaintained || _targetVersion is not null);
    public bool ShowDetect => IsMaintained || _targetVersion is not null;
    public int DownloadPercent => _progress;
    public string PackageText => _check is not null && !HasUpdater
        ? AppStrings.Text("PeripheralFirmwareNoPackage") : string.Empty;
    public string StatusText => AppStrings.Text(Phase switch
    {
        PeripheralFirmwarePhase.Checking => "FirmwareUpdateChecking",
        PeripheralFirmwarePhase.Downloading => "FirmwareUpdateDownloading",
        PeripheralFirmwarePhase.WaitingForDevice => "PeripheralFirmwareDraining",
        PeripheralFirmwarePhase.UpdaterStarted => "PeripheralFirmwareStarted",
        PeripheralFirmwarePhase.Detecting => "PeripheralFirmwareDetecting",
        PeripheralFirmwarePhase.Complete => "PeripheralFirmwareComplete",
        PeripheralFirmwarePhase.Unchanged => "PeripheralFirmwareUnchanged",
        PeripheralFirmwarePhase.TargetNotReached => "PeripheralFirmwareTargetNotReached",
        PeripheralFirmwarePhase.NotReconnected => "PeripheralFirmwareDisconnected",
        PeripheralFirmwarePhase.Uncomparable => "PeripheralFirmwareCannotCompare",
        PeripheralFirmwarePhase.Cancelled => "FirmwareUpdateCancelled",
        PeripheralFirmwarePhase.Failed => "PeripheralFirmwareFailed",
        _ when _cached => "PeripheralFirmwareCachedStatus",
        _ when _check?.Comparison > 0 => "PeripheralFirmwareAvailable",
        _ when _check is not null && _check.Comparison is null => "PeripheralFirmwareCannotCompare",
        _ when _check is not null => "FirmwareUpdateCurrent",
        _ when _checked => "PeripheralFirmwareNoMetadata",
        _ => "PeripheralFirmwareNotChecked",
    });

    public void RefreshCurrentVersion(string? version)
    {
        _currentVersion = KnownVersion(version);
        if (_check is { } check) _check = check with
        {
            CurrentVersion = _currentVersion,
            Comparison = check.CanCompareDeviceVersion
                ? RazerPeripheralFirmwareClient.CompareVersions(_productId, _currentVersion, check.LatestVersion) : null,
        };
        Notify();
    }

    public void RefreshLocalization() => Notify();

    public Task EnsureCheckedAsync(CancellationToken token = default) =>
        !_checked && CanCheck ? CheckAsync(token) : Task.CompletedTask;

    public async Task CheckAsync(CancellationToken token = default)
    {
        if (!CanCheck) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _operation = operation;
        _error = string.Empty;
        SetPhase(PeripheralFirmwarePhase.Checking);
        try
        {
            var result = await _query(operation.Token);
            _check = result.Check;
            _cached = result.IsCached;
            _error = result.Error ?? result.Check?.MetadataError ?? string.Empty;
            _checked = true;
            RefreshCurrentVersion(_currentVersion);
            SetPhase(result.Check is null && HasError ? PeripheralFirmwarePhase.Failed : PeripheralFirmwarePhase.Idle);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { SetPhase(PeripheralFirmwarePhase.Cancelled); }
        catch (Exception error) when (Expected(error)) { Fail(error.Message); }
        finally { _operation = null; Notify(); }
    }

    public void CancelDownload() => _operation?.Cancel();

    public async Task DownloadAndStartAsync(CancellationToken token = default)
    {
        if (!CanDownload || _check is not { TargetUrl: { } url } check) return;
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token);
        _operation = operation;
        _error = string.Empty;
        _progress = 0;
        SetPhase(PeripheralFirmwarePhase.Downloading);
        RazerPeripheralFirmwareMaintenance.Session? session = null;
        var started = false;
        try
        {
            var download = await _download(url, new Progress<int>(value =>
            {
                if (Phase != PeripheralFirmwarePhase.Downloading) return;
                _progress = Math.Clamp(value, 0, 100);
                Notify();
            }), operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            if (!download.Success || string.IsNullOrWhiteSpace(download.Path))
            {
                SetFailure(download.Failure, download.Error);
                return;
            }
            SetPhase(PeripheralFirmwarePhase.WaitingForDevice);
            session = await _beginMaintenance(operation.Token);
            operation.Token.ThrowIfCancellationRequested();
            session.InitialVersion = _initialVersion = _currentVersion;
            session.TargetVersion = _targetVersion = check.LatestVersion;
            session.CanCompareDeviceVersion = _canCompareUpgradeVersion = check.CanCompareDeviceVersion;
            var result = _launch(download.Path);
            if (!result.Success)
            {
                session.Dispose();
                _targetVersion = _initialVersion = null;
                SetFailure(result.Failure, result.Error);
                return;
            }
            session = null; // The official tool owns its lifetime until the user ends maintenance.
            started = true;
            SetPhase(PeripheralFirmwarePhase.UpdaterStarted);
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        { SetPhase(PeripheralFirmwarePhase.Cancelled); }
        catch (Exception error) when (Expected(error)) { Fail(error.Message); }
        finally
        {
            session?.Dispose();
            if (!started) _targetVersion = _initialVersion = null;
            _operation = null;
            Notify();
        }
    }

    public async Task EndMaintenanceAndDetectAsync(CancellationToken token = default)
    {
        if (!CanDetect) return;
        if (_findMaintenance() is { } session)
        {
            _initialVersion = session.InitialVersion;
            _targetVersion = session.TargetVersion;
            _canCompareUpgradeVersion = session.CanCompareDeviceVersion;
            session.Dispose();
        }
        _error = string.Empty;
        SetPhase(PeripheralFirmwarePhase.Detecting);
        try
        {
            var version = KnownVersion(await _readVersion(token));
            RefreshCurrentVersion(version);
            var comparison = _canCompareUpgradeVersion
                ? RazerPeripheralFirmwareClient.CompareVersions(_productId, version, _targetVersion) : null;
            SetPhase(version is null ? PeripheralFirmwarePhase.NotReconnected
                : comparison <= 0 ? PeripheralFirmwarePhase.Complete
                : comparison is null ? PeripheralFirmwarePhase.Uncomparable
                : version == _initialVersion ? PeripheralFirmwarePhase.Unchanged
                : comparison > 0 ? PeripheralFirmwarePhase.TargetNotReached
                : PeripheralFirmwarePhase.Uncomparable);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { SetPhase(PeripheralFirmwarePhase.Cancelled); }
        catch (Exception error) when (Expected(error)) { Fail(error.Message); }
    }

    private void SetFailure(RazerFirmwareInstallFailure failure, string? message)
    {
        if (failure == RazerFirmwareInstallFailure.Cancelled)
            SetPhase(PeripheralFirmwarePhase.Cancelled);
        else Fail(failure == RazerFirmwareInstallFailure.InvalidPackage
            ? AppStrings.Text("FirmwareUpdateSignatureFailed") : message ?? AppStrings.Text("PeripheralFirmwareFailed"));
    }

    private void Fail(string message) { _error = message; SetPhase(PeripheralFirmwarePhase.Failed); }
    private void SetPhase(PeripheralFirmwarePhase phase) { Phase = phase; Notify(); }
    private void Notify() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    private void MaintenanceChanged(object? sender, EventArgs args)
    {
        if (_disposed) return;
        if (_context is not null && SynchronizationContext.Current != _context)
            _context.Post(_ => { if (!_disposed) Notify(); }, null);
        else Notify();
    }
    private static string? KnownVersion(string? version) => version?.Trim() is null or "" or "--" or "—"
        ? null : version.Trim();
    private static bool Expected(Exception error) => error is HttpRequestException or IOException or
        InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception
        or UriFormatException or System.Text.Json.JsonException or OperationCanceledException or TimeoutException;
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _operation?.Cancel();
        RazerPeripheralFirmwareMaintenance.Changed -= MaintenanceChanged;
    }
}
