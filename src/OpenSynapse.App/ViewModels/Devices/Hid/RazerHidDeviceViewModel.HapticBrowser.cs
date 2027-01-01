using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed class HapticBrowserApplicationRowViewModel(string path)
{
    public string Path { get; } = path;
    public string FileName => System.IO.Path.GetFileName(Path);
    public string Detail => Path;
}

public sealed partial class RazerHidDeviceViewModel
{
    private bool _isHapticBrowserBusy;
    private bool _hapticBrowserEnabled;
    private bool _hapticBrowserHighResolution;
    private string _hapticBrowserStatus = string.Empty;
    private string _hapticBrowserDeviceMode = "--";
    private ProfileDefinition? _hapticBrowserLoadedProfile;
    private bool _hapticBrowserLoaded;

    internal Func<string?>? HapticBrowserForegroundCandidateProvider { get; set; }
    internal Func<CancellationToken, Task>? HapticBrowserRuntimeRefresh { get; set; }

    public ObservableCollection<HapticBrowserApplicationRowViewModel> HapticBrowserApplications { get; } = [];
    public Visibility HapticBrowserVisibility => VisibleWhen(
        RazerHidDeviceService.SupportsHapticCurve(Connection.Definition.ProductId) &&
        HasAny(RazerHidBackendCapability.HapticBrowserModeRead, RazerHidBackendCapability.HapticBrowserModeWrite));
    public Visibility HapticBrowserNoApplicationsVisibility =>
        VisibleWhen(HapticBrowserApplications.Count == 0);
    public bool IsHapticBrowserBusy
    {
        get => _isHapticBrowserBusy;
        private set => SetBusy(ref _isHapticBrowserBusy, value,
            nameof(CanEditHapticBrowser), nameof(CanApplyHapticBrowser), nameof(CanAddHapticBrowserApplication));
    }
    public bool CanApplyHapticBrowser =>
        CanUse(RazerHidBackendCapability.HapticBrowserModeWrite) && !IsHapticBrowserBusy &&
        CardReady(RazerHidBackendCapability.HapticBrowserModeRead);
    public bool CanEditHapticBrowser => CanApplyHapticBrowser;
    public bool CanAddHapticBrowserApplication =>
        CanEditHapticBrowser && HapticBrowserApplications.Count < MouseHapticBrowserModeProfile.MaximumApplications;
    public bool HapticBrowserEnabled
    {
        get => _hapticBrowserEnabled;
        set => SetField(ref _hapticBrowserEnabled, value);
    }
    public bool HapticBrowserHighResolution
    {
        get => _hapticBrowserHighResolution;
        set => SetField(ref _hapticBrowserHighResolution, value);
    }
    public string HapticBrowserStatus
    {
        get => _hapticBrowserStatus;
        private set => SetField(ref _hapticBrowserStatus, value);
    }
    public string HapticBrowserDeviceMode
    {
        get => _hapticBrowserDeviceMode;
        private set => SetField(ref _hapticBrowserDeviceMode, value);
    }

    public async Task LoadHapticBrowserSettingsAsync(CancellationToken cancellationToken = default)
    {
        if (!CanUse(RazerHidBackendCapability.HapticBrowserModeRead) || IsHapticBrowserBusy)
        {
            return;
        }
        var profile = _getActiveProfile?.Invoke();
        if (_hapticBrowserLoaded && ReferenceEquals(profile, _hapticBrowserLoadedProfile))
        {
            return;
        }

        IsHapticBrowserBusy = true;
        try
        {
            var saved = ReadProfile(settings => settings.Viper.HapticBrowserMode)?.Clone()
                ?? new MouseHapticBrowserModeProfile();
            HapticBrowserEnabled = saved.Enabled;
            HapticBrowserHighResolution = saved.HighResolutionScrolling;
            HapticBrowserApplications.Clear();
            foreach (var path in saved.ApplicationPaths)
            {
                HapticBrowserApplications.Add(new(path));
            }
            OnPropertyChanged(nameof(HapticBrowserNoApplicationsVisibility));
            OnPropertyChanged(nameof(CanAddHapticBrowserApplication));
            var state = await _service.GetHapticScrollBrowserModeAsync(Connection, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (_disposed != 0) return;
            HapticBrowserDeviceMode = state.Enabled
                ? AppStrings.Text("RazerHidHapticBrowserModeOn")
                : AppStrings.Text("RazerHidHapticBrowserModeOff");
            HapticBrowserStatus = string.Empty;
            _hapticBrowserLoadedProfile = profile;
            _hapticBrowserLoaded = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            HapticBrowserStatus = exception.Message;
        }
        finally
        {
            IsHapticBrowserBusy = false;
        }
    }

    [ProfileSetting("mouse.haptic-browser", DeviceCategory.Mouse)]
    public async Task ApplyHapticBrowserSettingsAsync(CancellationToken cancellationToken = default)
    {
        HapticBrowserStatus = string.Empty;
        await RunWriteAsync(RazerHidBackendCapability.HapticBrowserModeWrite,
            () => IsHapticBrowserBusy, value => IsHapticBrowserBusy = value,
            async () =>
            {
                var draft = CaptureHapticBrowserProfile();
                draft.Validate();
                var previous = ReadProfile(settings => settings.Viper.HapticBrowserMode);
                var previousEnabled = HapticBrowserEnabled;
                var previousHighResolution = HapticBrowserHighResolution;
                var previousPaths = HapticBrowserApplications.Select(row => row.Path).ToArray();
                var profile = _getActiveProfile?.Invoke();
                await SaveProfileAsync(
                    settings => settings.Viper.HapticBrowserMode = draft.Clone(),
                    settings => settings.Viper.HapticBrowserMode = previous,
                    () =>
                    {
                        HapticBrowserEnabled = previousEnabled;
                        HapticBrowserHighResolution = previousHighResolution;
                        HapticBrowserApplications.Clear();
                        foreach (var path in previousPaths)
                        {
                            HapticBrowserApplications.Add(new(path));
                        }
                        OnPropertyChanged(nameof(HapticBrowserNoApplicationsVisibility));
                        OnPropertyChanged(nameof(CanAddHapticBrowserApplication));
                    },
                    revertHardware: null,
                    cancellationToken);
                _hapticBrowserLoadedProfile = profile;
                _hapticBrowserLoaded = true;
                if (HapticBrowserRuntimeRefresh is { } refresh)
                {
                    await refresh(cancellationToken);
                }
                var state = await _service.GetHapticScrollBrowserModeAsync(Connection, cancellationToken);
                HapticBrowserDeviceMode = state.Enabled
                    ? AppStrings.Text("RazerHidHapticBrowserModeOn")
                    : AppStrings.Text("RazerHidHapticBrowserModeOff");
                HapticBrowserStatus = string.Empty;
            }, cancellationToken);
        if (!string.IsNullOrWhiteSpace(ErrorText))
        {
            HapticBrowserStatus = ErrorText;
        }
    }

    public async Task AddPreviousHapticBrowserApplicationAsync(CancellationToken cancellationToken = default)
    {
        if (!CanAddHapticBrowserApplication)
        {
            return;
        }
        var candidate = HapticBrowserForegroundCandidateProvider?.Invoke();
        var normalized = MouseApplicationIdentity.Normalize(candidate);
        if (normalized.Length == 0 || !Path.IsPathFullyQualified(normalized) ||
            HapticBrowserApplications.Any(row =>
                StringComparer.OrdinalIgnoreCase.Equals(
                    MouseApplicationIdentity.Normalize(row.Path), normalized)))
        {
            HapticBrowserStatus = AppStrings.Text("RazerHidHapticBrowserNoForeground");
            return;
        }

        HapticBrowserApplications.Add(new(candidate!.Trim().Trim('"')));
        OnPropertyChanged(nameof(HapticBrowserNoApplicationsVisibility));
        OnPropertyChanged(nameof(CanAddHapticBrowserApplication));
        await ApplyHapticBrowserSettingsAsync(cancellationToken);
    }

    public async Task RemoveHapticBrowserApplicationAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        if (!CanEditHapticBrowser)
        {
            return;
        }
        var row = HapticBrowserApplications.FirstOrDefault(item =>
            StringComparer.OrdinalIgnoreCase.Equals(item.Path, path));
        if (row is null)
        {
            return;
        }
        HapticBrowserApplications.Remove(row);
        OnPropertyChanged(nameof(HapticBrowserNoApplicationsVisibility));
        OnPropertyChanged(nameof(CanAddHapticBrowserApplication));
        await ApplyHapticBrowserSettingsAsync(cancellationToken);
    }

    private MouseHapticBrowserModeProfile CaptureHapticBrowserProfile() => new()
    {
        Enabled = HapticBrowserEnabled,
        HighResolutionScrolling = HapticBrowserHighResolution,
        ApplicationPaths = HapticBrowserApplications.Select(row => row.Path).ToList(),
    };
}
