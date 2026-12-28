using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Lifecycle;
using static OpenSynapse.App.ViewModels.DeviceUiCatalog;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The profiles page: the saved profile catalog, the active profile, the application
/// bindings, and the startup settings that live beside them. The profile document and its
/// save path stay in the shell because the device pages write through them too.
/// </summary>
public sealed partial class ProfilesWorkspace : INotifyPropertyChanged
{
    private readonly ProfileStore _profileStore;
    private readonly Func<ProfileDocument> _getProfile;
    private readonly Action<ProfileDocument> _setProfile;
    private readonly Func<ProfileDefinition> _getActiveProfile;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly MacroWorkspace _macros;
    private readonly Action<HashSet<BladePerformanceMode>, IReadOnlyList<int>?> _applyProfileShortcuts;
    private readonly Func<IReadOnlyList<BladePerformanceMode>> _bladePerformanceModes;
    private readonly Func<BladePerformanceMode?> _bladePerformanceMode;
    private readonly Func<IReadOnlyList<int>> _displayRefreshRates;
    private readonly Func<IReadOnlyList<BladePerformanceMode>?> _legacyPerformanceCycleModes;
    private readonly Func<IReadOnlyList<int>?> _legacyRefreshRateCycleHertz;
    private readonly WindowsStartupManager? _startupManager;
    private readonly string? _executablePath;
    private readonly DeviceOperationGate _deviceOperationGate;
    private readonly Action<bool> _setBusy;
    private readonly Action<string> _setDeviceOperationError;
    private readonly Action<string> _reportApplicationError;
    private readonly Action _requestProfileApply;
    private readonly Func<string, string, CancellationToken, Task> _renameProfileReferences;
    private readonly Func<string, int> _countProfileReferences;
    private readonly Func<IEnumerable<string>, int> _countMissingProfileReferences;
    private readonly Action<bool, bool>? _persistStartup;
    private readonly Func<IReadOnlySet<string>>? _connectedDeviceKeys;
    private readonly bool _liteMode;
    private string _profileStatusText = AppStrings.Text("Text_A9AE645B");
    private string _activeProfileName = ProfileCatalog.DefaultProfileName;
    private string _profileNameInput = string.Empty;
    private bool _isStartupEnabled;
    private bool _isSilentStartupEnabled;

    internal ProfilesWorkspace(
        ProfileStore profileStore,
        Func<ProfileDocument> getProfile,
        Action<ProfileDocument> setProfile,
        Func<ProfileDefinition> getActiveProfile,
        Func<CancellationToken, Task<bool>> saveProfileAsync,
        MacroWorkspace macros,
        Action<HashSet<BladePerformanceMode>, IReadOnlyList<int>?> applyProfileShortcuts,
        Func<IReadOnlyList<BladePerformanceMode>> bladePerformanceModes,
        Func<BladePerformanceMode?> bladePerformanceMode,
        Func<IReadOnlyList<int>> displayRefreshRates,
        Func<IReadOnlyList<BladePerformanceMode>?> legacyPerformanceCycleModes,
        Func<IReadOnlyList<int>?> legacyRefreshRateCycleHertz,
        WindowsStartupManager? startupManager,
        string? executablePath,
        DeviceOperationGate deviceOperationGate,
        Action<bool> setBusy,
        Action<string> setDeviceOperationError,
        Action<string> reportApplicationError,
        Action requestProfileApply,
        Func<string, string, CancellationToken, Task>? renameProfileReferences = null,
        Action<bool, bool>? persistStartup = null,
        Func<string, int>? countProfileReferences = null,
        Func<IEnumerable<string>, int>? countMissingProfileReferences = null,
        bool liteMode = false,
        Func<IReadOnlySet<string>>? connectedDeviceKeys = null)
    {
        _profileStore = profileStore;
        _getProfile = getProfile;
        _setProfile = setProfile;
        _getActiveProfile = getActiveProfile;
        _saveProfileAsync = saveProfileAsync;
        _macros = macros;
        _applyProfileShortcuts = applyProfileShortcuts;
        _bladePerformanceModes = bladePerformanceModes;
        _bladePerformanceMode = bladePerformanceMode;
        _displayRefreshRates = displayRefreshRates;
        _legacyPerformanceCycleModes = legacyPerformanceCycleModes;
        _legacyRefreshRateCycleHertz = legacyRefreshRateCycleHertz;
        _startupManager = startupManager;
        _executablePath = executablePath;
        _deviceOperationGate = deviceOperationGate;
        _setBusy = setBusy;
        _setDeviceOperationError = setDeviceOperationError;
        _reportApplicationError = reportApplicationError;
        _requestProfileApply = requestProfileApply;
        _renameProfileReferences = renameProfileReferences ?? ((_, _, _) => Task.CompletedTask);
        _countProfileReferences = countProfileReferences ?? (_ => 0);
        _countMissingProfileReferences = countMissingProfileReferences ?? (_ => 0);
        _persistStartup = persistStartup;
        _connectedDeviceKeys = connectedDeviceKeys;
        _liteMode = liteMode;
        CpuPowerEditor = new CpuPowerLimitProfileEditor(
            () => _getProfile().Profiles.TryGetValue(BrowsedProfileName, out var profile)
                ? profile.Global.Blade
                : null,
            () => BrowsedIsCurrent,
            BrowsedHasCpuPowerOverrideAboveGlobal,
            _bladePerformanceMode,
            _saveProfileAsync,
            RefreshLibrary);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action<string>? ProfileDeleted;
    internal Func<ProfileDocument, Func<Task>, Func<Task>, CancellationToken, Task>? ApplyMappingTransitionAsync { get; set; }

    public ObservableCollection<string> ProfileNames { get; } = new();
    public ObservableCollection<ApplicationBindingRowViewModel> ApplicationBindings { get; } = new();
    public CpuPowerLimitProfileEditor CpuPowerEditor { get; }
    public Microsoft.UI.Xaml.Visibility CpuPowerVisibility => _liteMode
        ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    internal void AttachCpuPower(CpuPowerLimitWorkspace cpuPower) => CpuPowerEditor.AttachDevice(cpuPower);

    public string ProfileStatusText
    {
        get => _profileStatusText;
        internal set
        {
            if (SetField(ref _profileStatusText, value)) OnPropertyChanged(nameof(HasProfileStatus));
        }
    }
    public bool HasProfileStatus => !string.IsNullOrWhiteSpace(ProfileStatusText);

    public string ActiveProfileName { get => _activeProfileName; private set => SetField(ref _activeProfileName, value); }
    public string ProfileNameInput { get => _profileNameInput; set => SetField(ref _profileNameInput, value); }
    public bool CanDeleteProfile => ProfileNames.Count > 1;

    public bool IsStartupEnabled
    {
        get => _isStartupEnabled;
        private set
        {
            if (SetField(ref _isStartupEnabled, value))
            {
                OnPropertyChanged(nameof(CanSetSilentStartup));
            }
        }
    }

    public bool IsSilentStartupEnabled { get => _isSilentStartupEnabled; private set => SetField(ref _isSilentStartupEnabled, value); }
    public bool CanSetStartup => _startupManager is not null && !string.IsNullOrWhiteSpace(_executablePath);
    public bool CanSetSilentStartup => CanSetStartup && IsStartupEnabled;

    public async Task SelectProfileAsync(string? name, CancellationToken cancellationToken = default)
    {
        if (IsRefreshingProfiles || string.IsNullOrWhiteSpace(name) ||
            StringComparer.OrdinalIgnoreCase.Equals(name, ActiveProfileName))
        {
            return;
        }

        if (!await _macros.CommitMacroEditsBeforeProfileSwitchAsync(cancellationToken))
        {
            return;
        }

        await RunProfileOperationAsync(AppStrings.FormatText("SwitchProfile", name), () =>
        {
            ProfileCatalog.Select(_getProfile(), name);
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken, switchMappings: true);
    }

    /// <summary>
    /// Executes a built-in profile switch request. Navigation follows the same
    /// ordered list the profiles page displays; cycle actions wrap, while
    /// Next/Previous stop at the ends. The actual switch uses the normal
    /// SelectProfileAsync path so saving, mapping apply and rollback stay shared.
    /// </summary>
    public async Task SelectProfileAsync(
        ProfileSwitchRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Kind == ProfileSwitchKind.Specific)
        {
            await SelectProfileAsync(request.TargetName, cancellationToken);
            return;
        }

        if (IsRefreshingProfiles) return;
        var document = _getProfile();
        var target = ProfileCatalog.Navigate(document, request.Kind);
        if (target is null) return;
        await SelectProfileAsync(target, cancellationToken);
    }

    public async Task CreateProfileAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ProfileNameInput))
        {
            return;
        }

        var name = ProfileNameInput;
        if (!await _macros.CommitMacroEditsBeforeProfileSwitchAsync(cancellationToken))
        {
            return;
        }

        await RunProfileOperationAsync(AppStrings.FormatText("CreateProfile", name), () =>
        {
            ProfileCatalog.Create(_getProfile(), name);
            ProfileCatalog.Select(_getProfile(), name);
            ProfileNameInput = string.Empty;
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken, switchMappings: true);
    }

    public async Task DeleteActiveProfileAsync(CancellationToken cancellationToken = default)
        => await DeleteProfileAsync(ActiveProfileName, cancellationToken);

    internal async Task DeleteProfileAsync(string name, CancellationToken cancellationToken = default)
    {
        if (!CanDeleteProfile)
        {
            return;
        }

        if (!await _macros.CommitMacroEditsBeforeProfileSwitchAsync(cancellationToken)) return;

        var label = AppStrings.FormatText("DeleteProfile", name);
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }

        var previous = _getProfile().Clone();
        string? switchTarget = null;
        _setBusy(true);
        _setDeviceOperationError(string.Empty);
        try
        {
            // Check inside the operation so a rule added after the UI check
            // cannot slip between the count and the delete.
            var references = _countProfileReferences(name);
            if (references > 0)
            {
                var blocked = AppStrings.FormatText(
                    "ProfileInUseByDeviceRules", name, references);
                _setDeviceOperationError(blocked);
                ProfileStatusText = blocked;
                return;
            }

            Task DeleteAsync()
            {
                ProfileCatalog.Delete(_getProfile(), name);
                RefreshProfileState();
                if (!StringComparer.OrdinalIgnoreCase.Equals(previous.ActiveProfileName, ActiveProfileName))
                    switchTarget = ActiveProfileName;
                return Task.CompletedTask;
            }
            if (StringComparer.OrdinalIgnoreCase.Equals(previous.ActiveProfileName, name) && ApplyMappingTransitionAsync is { } transition)
                await transition(previous, DeleteAsync,
                    () => _profileStore.SaveAsync(_getProfile(), cancellationToken), cancellationToken);
            else
            {
                await DeleteAsync();
                await _profileStore.SaveAsync(_getProfile(), cancellationToken);
            }
            if (StringComparer.OrdinalIgnoreCase.Equals(previous.ActiveProfileName, name))
            {
                QueueSwitchNotification(previous.ActiveProfileName);
                _requestProfileApply();
            }
            ProfileStatusText = AppStrings.FormatText("ProfileOperationSaved", label);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _setProfile(previous);
            RefreshProfileState();
            if (switchTarget is not null)
                NotifySwitchResult(switchTarget, [AppStrings.FormatText("ProfileApplyInterrupted", switchTarget)]);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _setDeviceOperationError(AppStrings.FormatText("LabeledError", label, exception.Message));
            ProfileStatusText = AppStrings.FormatText("ProfileOperationFailed", label, exception.Message);
            _setProfile(previous);
            RefreshProfileState();
            if (switchTarget is not null) NotifySwitchResult(switchTarget, [exception.Message]);
        }
        finally
        {
            _setBusy(false);
            _deviceOperationGate.Release();
        }

        if (!_getProfile().Profiles.ContainsKey(name)) ProfileDeleted?.Invoke(name);
    }

    public async Task CloneActiveProfileAsync(CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ProfileNameInput))
        {
            return;
        }

        var name = ProfileNameInput;
        await RunProfileOperationAsync(AppStrings.FormatText("CloneProfile", name), () =>
        {
            ProfileCatalog.Clone(_getProfile(), ActiveProfileName, name);
            ProfileCatalog.Select(_getProfile(), name);
            ProfileNameInput = string.Empty;
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken, switchMappings: true);
    }

    public async Task RenameActiveProfileAsync(CancellationToken cancellationToken = default)
        => await RenameProfileAsync(ActiveProfileName, ProfileNameInput, cancellationToken);

    internal async Task RenameProfileAsync(string previousName, string requestedName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(requestedName))
        {
            return;
        }

        var label = AppStrings.FormatText("RenameProfile", requestedName);
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }

        var previous = _getProfile().Clone();
        _setBusy(true);
        _setDeviceOperationError(string.Empty);
        try
        {
            ProfileCatalog.Rename(_getProfile(), previousName, requestedName);
            var newName = requestedName.Trim();
            if (StringComparer.OrdinalIgnoreCase.Equals(_browsedProfileName, previousName)) _browsedProfileName = newName;
            RefreshProfileState();

            // The profile file is the first half of the rename. If the rules
            // file cannot follow, restore the profile instead of leaving the
            // two documents pointing at different names.
            await _profileStore.SaveAsync(_getProfile(), cancellationToken);

            try
            {
                await _renameProfileReferences(previousName, newName, cancellationToken);
            }
            catch (OperationCanceledException cancellation) when (cancellationToken.IsCancellationRequested)
            {
                if (await RestoreProfileAsync(previous) is { } rollbackError)
                {
                    var rollback = AppStrings.FormatText(
                        "ProfileRenameRollbackFailed", cancellation.Message, rollbackError);
                    _setDeviceOperationError(rollback);
                    ProfileStatusText = rollback;
                }
                return;
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                if (await RestoreProfileAsync(previous) is { } rollbackError)
                {
                    var rollback = AppStrings.FormatText(
                        "ProfileRenameRollbackFailed", exception.Message, rollbackError);
                    _setDeviceOperationError(rollback);
                    ProfileStatusText = rollback;
                    return;
                }

                _setDeviceOperationError(
                    AppStrings.FormatText("LabeledError", label, exception.Message));
                ProfileStatusText = AppStrings.FormatText(
                    "ProfileOperationFailed", label, exception.Message);
                return;
            }

            ProfileNameInput = string.Empty;
            ProfileStatusText = AppStrings.FormatText("ProfileOperationSaved", label);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _setProfile(previous);
            RefreshProfileState();
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _setDeviceOperationError(AppStrings.FormatText("LabeledError", label, exception.Message));
            ProfileStatusText = AppStrings.FormatText("ProfileOperationFailed", label, exception.Message);
            _setProfile(previous);
            RefreshProfileState();
        }
        finally
        {
            _setBusy(false);
            _deviceOperationGate.Release();
        }
    }

    public Task BindApplicationAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunProfileOperationAsync(AppStrings.FormatText("BindApplication", Path.GetFileName(executablePath)), () =>
        {
            ApplicationProfileBinding.Bind(_getProfile(), executablePath, ActiveProfileName);
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken);

    public Task UnbindApplicationAsync(string executablePath, CancellationToken cancellationToken = default) =>
        RunProfileOperationAsync(AppStrings.FormatText("UnbindApplication", Path.GetFileName(executablePath)), () =>
        {
            ApplicationProfileBinding.Unbind(_getProfile(), executablePath);
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken);

    public async Task ImportProfilesAsync(string filePath, CancellationToken cancellationToken = default)
    {
        ProfileDocument imported;
        try
        {
            imported = await ProfileStore.ImportAsync(filePath, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _setDeviceOperationError(AppStrings.FormatText("ProfileImportError", exception.Message));
            ProfileStatusText = AppStrings.FormatText("ProfileImportFailed", exception.Message);
            return;
        }

        await RunProfileOperationAsync(AppStrings.Text("Text_2A08EC21"), () =>
        {
            _setProfile(imported);
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken, switchMappings: true);

        if (!ReferenceEquals(_getProfile(), imported))
        {
            return;
        }

        var missing = _countMissingProfileReferences(_getProfile().Profiles.Keys);
        if (missing > 0)
        {
            ProfileStatusText += " · " + AppStrings.FormatText(
                "ProfileImportMissingReferences", missing);
        }
    }

    public async Task ExportProfilesAsync(string filePath, CancellationToken cancellationToken = default)
    {
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }
        _setBusy(true);
        try
        {
            await ProfileStore.ExportAsync(_getProfile().Clone(), filePath, cancellationToken);
            ProfileStatusText = AppStrings.FormatText("ProfileExported", Path.GetFileName(filePath));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _setDeviceOperationError(AppStrings.FormatText("ProfileExportError", exception.Message));
            ProfileStatusText = AppStrings.FormatText("ProfileExportFailed", exception.Message);
        }
        finally
        {
            _setBusy(false);
            _deviceOperationGate.Release();
        }
    }

    public async Task SetStartupEnabledAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (!CanSetStartup || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }
        _setBusy(true);
        try
        {
            _startupManager!.SetEnabled(enabled, _executablePath!, IsSilentStartupEnabled);
            IsStartupEnabled = enabled;
            if (!enabled)
            {
                IsSilentStartupEnabled = false;
            }
            _persistStartup?.Invoke(IsStartupEnabled, IsSilentStartupEnabled);
            ProfileStatusText = enabled ? AppStrings.Text("Text_62E1155B") : AppStrings.Text("Text_8FAB6EC0");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            _setDeviceOperationError(AppStrings.FormatText("StartupError", exception.Message));
            ProfileStatusText = AppStrings.FormatText("StartupSettingFailed", exception.Message);
            RefreshStartupState();
        }
        finally
        {
            _setBusy(false);
            _deviceOperationGate.Release();
        }
    }

    public async Task SetSilentStartupEnabledAsync(
        bool enabled,
        CancellationToken cancellationToken = default)
    {
        if (!CanSetSilentStartup || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }
        _setBusy(true);
        try
        {
            _startupManager!.SetEnabled(true, _executablePath!, enabled);
            IsSilentStartupEnabled = enabled;
            _persistStartup?.Invoke(IsStartupEnabled, IsSilentStartupEnabled);
            ProfileStatusText = AppStrings.Text(
                enabled ? "SilentStartupEnabled" : "SilentStartupDisabled");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            _setDeviceOperationError(AppStrings.FormatText("StartupError", exception.Message));
            ProfileStatusText = AppStrings.FormatText("StartupSettingFailed", exception.Message);
            RefreshStartupState();
        }
        finally
        {
            _setBusy(false);
            _deviceOperationGate.Release();
        }
    }

    /// <summary>Rebuilds the profile-derived UI and hands the shortcut settings to the shell.</summary>
    internal bool IsRefreshingProfiles { get; private set; }

    internal void RefreshProfileState()
    {
        EnsureActiveProfileExtensions();
        var profile = _getProfile();
        IsRefreshingProfiles = true;
        try
        {
            var names = ProfileCatalog.GetNames(profile).ToArray();
            if (!ProfileNames.SequenceEqual(names))
            {
                ProfileNames.Clear();
                foreach (var name in names) ProfileNames.Add(name);
            }
            if (!StringComparer.Ordinal.Equals(ActiveProfileName, profile.ActiveProfileName))
            {
                _applicationStatus = string.Empty;
                _applicationSeverity = Microsoft.UI.Xaml.Controls.InfoBarSeverity.Informational;
                _applicationPending = false;
                NotifyApplicationStatus();
            }
            ActiveProfileName = profile.ActiveProfileName;
            OnPropertyChanged(nameof(ActiveProfileName));
        }
        finally { IsRefreshingProfiles = false; }
        var shortcuts = _getActiveProfile().Shortcuts;
        var cycleModes = (shortcuts.PerformanceCycleModes ?? [])
            .Where(_bladePerformanceModes().Contains)
            .ToHashSet();
        if (cycleModes.Count == 0)
        {
            cycleModes = [.. _bladePerformanceModes()];
        }
        _applyProfileShortcuts(cycleModes, shortcuts.RefreshRateCycleHertz);
        ApplicationBindings.Clear();
        foreach (var binding in profile.ApplicationBindings.OrderBy(binding => binding.Key, StringComparer.OrdinalIgnoreCase))
        {
            ApplicationBindings.Add(new ApplicationBindingRowViewModel(binding.Key, binding.Value));
        }
        OnPropertyChanged(nameof(CanDeleteProfile));
        RefreshLibrary();
    }

    /// <summary>
    /// Restores the previous profile and writes it back. Returns the rollback
    /// error when that write also fails; the caller must report both errors.
    /// </summary>
    private async Task<string?> RestoreProfileAsync(ProfileDocument previous)
    {
        _setProfile(previous);
        RefreshProfileState();
        try
        {
            await _profileStore.SaveAsync(_getProfile(), CancellationToken.None);
            return null;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return exception.Message;
        }
    }

    private async Task RunProfileOperationAsync(
        string label,
        Func<Task> operation,
        CancellationToken cancellationToken,
        bool apply = true,
        bool switchMappings = false)
    {
        if (!await TryEnterOperationAsync(cancellationToken))
        {
            return;
        }
        var previous = _getProfile().Clone();
        string? switchTarget = null;
        async Task ChangeAsync()
        {
            await operation();
            if (apply && !StringComparer.OrdinalIgnoreCase.Equals(previous.ActiveProfileName, ActiveProfileName))
                switchTarget = ActiveProfileName;
        }
        _setBusy(true);
        try
        {
            if (switchMappings && ApplyMappingTransitionAsync is { } transition)
                await transition(previous, ChangeAsync,
                    () => _profileStore.SaveAsync(_getProfile(), cancellationToken), cancellationToken);
            else
            {
                await ChangeAsync();
                await _profileStore.SaveAsync(_getProfile(), cancellationToken);
            }
            if (apply)
            {
                QueueSwitchNotification(previous.ActiveProfileName);
                _requestProfileApply();
            }
            ProfileStatusText = AppStrings.FormatText("ProfileOperationSaved", label);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _setProfile(previous);
            RefreshProfileState();
            if (switchTarget is not null)
                NotifySwitchResult(switchTarget, [AppStrings.FormatText("ProfileApplyInterrupted", switchTarget)]);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or KeyNotFoundException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _setDeviceOperationError(AppStrings.FormatText("LabeledError", label, exception.Message));
            ProfileStatusText = AppStrings.FormatText("ProfileOperationFailed", label, exception.Message);
            _setProfile(previous);
            RefreshProfileState();
            if (switchTarget is not null) NotifySwitchResult(switchTarget, [exception.Message]);
        }
        finally
        {
            _setBusy(false);
            _deviceOperationGate.Release();
        }
    }

    private bool EnsureActiveProfileExtensions()
    {
        if (_liteMode) return false;
        var profile = _getActiveProfile();
        var changed = false;
        if (profile.Shortcuts.PerformanceCycleModes is null)
        {
            profile.Shortcuts.PerformanceCycleModes = (_legacyPerformanceCycleModes() is { Count: > 0 } legacy
                    ? legacy
                    : BladePerformanceModes)
                .Distinct()
                .ToList();
            changed = true;
        }
        if (profile.Shortcuts.RefreshRateCycleHertz is null)
        {
            var defaults = _legacyRefreshRateCycleHertz() is { Count: > 0 } legacy
                ? legacy
                : _displayRefreshRates();
            if (defaults.Count > 0)
            {
                profile.Shortcuts.RefreshRateCycleHertz = defaults
                    .Where(hertz => hertz > 0)
                    .Distinct()
                    .Order()
                    .ToList();
                changed = true;
            }
        }
        if (profile.Global.Blade.MappingPreset is null)
        {
            profile.Global.Blade.MappingPreset = BladeProfileSettings.Product710DefaultMappingPreset;
            changed = true;
        }
        if (profile.Global.Blade.SnapTapEnabled is null)
        {
            profile.Global.Blade.SnapTapEnabled = false;
            changed = true;
        }
        return changed;
    }

    private void RefreshStartupState()
    {
        try
        {
            IsStartupEnabled = _startupManager is not null &&
                !string.IsNullOrWhiteSpace(_executablePath) &&
                _startupManager.IsEnabled(_executablePath);
            IsSilentStartupEnabled = IsStartupEnabled &&
                _startupManager!.IsSilentEnabled(_executablePath!);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            IsStartupEnabled = false;
            IsSilentStartupEnabled = false;
            _setDeviceOperationError(AppStrings.FormatText("StartupError", exception.Message));
        }
        OnPropertyChanged(nameof(CanSetStartup));
    }

    private DeviceOperationGate.TryAwaiter TryEnterOperationAsync(CancellationToken cancellationToken) =>
        _deviceOperationGate.TryEnterAsync(cancellationToken);

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
