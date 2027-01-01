using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed record ProfileLibraryRow(string Name, string Summary, string Rules, bool IsCurrent)
{
    public override string ToString() => Name;
    public Visibility CurrentVisibility => IsCurrent ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RulesVisibility => string.IsNullOrWhiteSpace(Rules) ? Visibility.Collapsed : Visibility.Visible;
}
public sealed record ProfileDetailGroup(
    string Title,
    IReadOnlyList<string> Items,
    string? DeviceKey = null,
    bool IsIncluded = false)
{
    public Visibility RemoveVisibility => DeviceKey is null ? Visibility.Collapsed : Visibility.Visible;
    public Visibility IncludeVisibility => DeviceKey is null ? Visibility.Collapsed : Visibility.Visible;
}

public sealed partial class ProfilesWorkspace
{
    private string? _browsedProfileName;
    private string _applicationStatus = string.Empty;
    private InfoBarSeverity _applicationSeverity;
    private bool _applicationPending;
    internal bool IsApplicationPending => _applicationPending;
    internal Func<string, string> RuleSummary { get; set; } = _ => string.Empty;
    internal Func<string, string?>? ConnectedDeviceName { get; init; }
    public IReadOnlyList<ProfileLibraryRow> Library => _getProfile().Profiles.Select(pair =>
    {
        var deviceCount = ProfileDeviceBindings.VisibleDeviceKeys(pair.Value)
            .Count(key => !ProfileDeviceBindings.IsExcluded(pair.Value, key));
        return new ProfileLibraryRow(pair.Key,
            deviceCount == 0
                ? AppStrings.FormatText("ProfileLibraryGeneral", pair.Value.Macros.Count(m => m.AllTriggers.Any()))
                : AppStrings.FormatText("ProfileLibraryCounts", deviceCount, pair.Value.Macros.Count(m => m.AllTriggers.Any())),
            RuleSummary(pair.Key), StringComparer.OrdinalIgnoreCase.Equals(pair.Key, ActiveProfileName));
    })
        .OrderByDescending(row => row.IsCurrent).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    public string BrowsedProfileName => _browsedProfileName ?? ActiveProfileName;
    public string SaveContext => AppStrings.FormatText("ProfileSaveContext", ActiveProfileName);
    public bool BrowsedIsCurrent => StringComparer.OrdinalIgnoreCase.Equals(BrowsedProfileName, ActiveProfileName);
    public bool CanActivateBrowsed => !BrowsedIsCurrent;
    public string ApplicationStatus => string.IsNullOrEmpty(_applicationStatus)
        ? AppStrings.FormatText("ProfileDefaultContext", ActiveProfileName) : _applicationStatus;
    public InfoBarSeverity ApplicationSeverity => _applicationSeverity;
    public bool CanRetryApplication => _applicationSeverity == InfoBarSeverity.Warning || _applicationSeverity == InfoBarSeverity.Error;
    public Visibility RetryVisibility => CanRetryApplication ? Visibility.Visible : Visibility.Collapsed;
    public IReadOnlyList<ProfileDetailGroup> Details
    {
        get
        {
            var document = _getProfile();
            if (!document.Profiles.TryGetValue(BrowsedProfileName, out var profile)) return [];
            var general = new ProfileDefinition { Global = profile.Global, PluggedIn = profile.PluggedIn,
                LowPowerAdapter = profile.LowPowerAdapter, OnBattery = profile.OnBattery };
            var groups = ProfileSummaryBuilder.Build(document, general, includeLaptopSettings: !_liteMode).Select(group => new ProfileDetailGroup(
                AppStrings.Text(group.TitleKey), group.Items.Select(DescribeSetting).ToArray())).ToList();
            var connectedKeys = _connectedDeviceKeys?.Invoke() ??
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var deviceGroups = new List<(string Key, string Name, string[] Items, bool Included)>();
            foreach (var key in ProfileDeviceBindings.CandidateDeviceKeys(profile, connectedKeys))
            {
                var included = !ProfileDeviceBindings.IsExcluded(profile, key);
                profile.Devices.TryGetValue(key, out var settings);
                string[] items;
                if (included && settings is not null)
                {
                    var device = new ProfileDefinition { Devices = new(StringComparer.OrdinalIgnoreCase) { [key] = settings } };
                    items = ProfileSummaryBuilder.Build(document, device, includeLaptopSettings: !_liteMode)
                        .SelectMany(group => group.Items).Select(DescribeSetting).ToArray();
                }
                else items = [];
                if (items.Length == 0)
                {
                    items = [AppStrings.Text(included ? "ProfileDeviceNotConfigured" : "ProfileDeviceNotIncluded")];
                }
                deviceGroups.Add((key, DeviceDisplayName(key), items, included));
            }

            var duplicateNames = deviceGroups
                .GroupBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var deviceTitles = deviceGroups.Select(entry => (
                entry.Key,
                entry.Items,
                entry.Included,
                Title: duplicateNames.Contains(entry.Name)
                    ? $"{entry.Name} · {AppStrings.Text(connectedKeys.Contains(entry.Key) ? "ProfileDeviceConnected" : "ProfileDeviceNotConnected")}"
                    : entry.Name)).ToArray();
            var repeatedTitles = deviceTitles
                .GroupBy(entry => entry.Title, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .Select(group => group.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var titleOrdinals = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var deviceGroup in deviceTitles)
            {
                var title = deviceGroup.Title;
                if (repeatedTitles.Contains(title))
                {
                    var ordinal = titleOrdinals.GetValueOrDefault(title) + 1;
                    titleOrdinals[title] = ordinal;
                    title += $" ({ordinal})";
                }
                groups.Add(new ProfileDetailGroup(title, deviceGroup.Items, deviceGroup.Key, deviceGroup.Included));
            }
            var macros = profile.Macros.Where(macro => macro.AllTriggers.Any()).Select(macro => macro.Name).ToArray();
            if (macros.Length > 0) groups.Add(new ProfileDetailGroup(AppStrings.Text("ProfileMacrosGroup"), macros));
            return groups;
        }
    }

    private string DeviceDisplayName(string key)
    {
        var parts = key.Split(':', 3);
        if (parts.Length >= 2 &&
            ushort.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out var vid) &&
            ushort.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out var pid))
        {
            return OpenSynapse.Windows.Devices.RazerHidDeviceCatalog.BuiltIn.Find(vid, pid)?.DisplayName
                ?? (vid == 0x1532 ? OpenSynapse.Windows.Devices.RazerHeadsetAudioService.Products.GetValueOrDefault(pid) : null)
                ?? (vid == 0x1532 ? OpenSynapse.Windows.Devices.RazerKeyboardService.Products.GetValueOrDefault(pid) : null)
                ?? ConnectedDeviceName?.Invoke(key)
                ?? key;
        }

        return key;
    }

    internal Func<CancellationToken, Task<ProfileStudioLighting?>>? CaptureStudioLightingAsync { get; set; }
    internal Action? StudioLightingChanged { get; set; }
    private ProfileStudioLighting? BrowsedStudioLighting =>
        _getProfile().Profiles.GetValueOrDefault(BrowsedProfileName)?.StudioLighting;
    public bool BrowseStudioLightingEnabled => BrowsedStudioLighting?.Enabled == true;
    public string StudioLightingTitle => BrowsedStudioLighting?.Title ?? string.Empty;
    public Visibility StudioLightingTitleVisibility => string.IsNullOrWhiteSpace(StudioLightingTitle)
        ? Visibility.Collapsed : Visibility.Visible;

    public Task SaveBrowseStudioLightingAsync(CancellationToken token) =>
        UpdateStudioLightingAsync(true, capture: true, token);

    public Task SetBrowseStudioLightingEnabledAsync(bool enabled, CancellationToken token) =>
        UpdateStudioLightingAsync(enabled, capture: false, token);

    private async Task UpdateStudioLightingAsync(bool enabled, bool capture, CancellationToken token)
    {
        var name = BrowsedProfileName;
        await RunProfileOperationAsync(AppStrings.Text("ProfileStudioLighting"), async () =>
        {
            var profile = _getProfile().Profiles[name];
            var lighting = profile.StudioLighting ?? new ProfileStudioLighting(false);
            if (enabled && (capture || string.IsNullOrWhiteSpace(lighting.ProjectJson)))
            {
                if (CaptureStudioLightingAsync is not { } read || await read(token) is not { } snapshot)
                    throw new InvalidOperationException(AppStrings.Text("LightingStudioStatusNoSave"));
                lighting = snapshot;
            }
            profile.StudioLighting = lighting with { Enabled = enabled };
        }, token, apply: false);
        RefreshSelection();
        StudioLightingChanged?.Invoke();
    }

    private static string DescribeSetting(ProfileSummaryItem item)
    {
        var label = AppStrings.FormatText(item.LabelKey, item.Arguments.ToArray());
        if (item.Scope == ProfileSummaryScope.Device && item.LabelKey == "ProfileSummary_Item_DeviceLighting")
            label = AppStrings.Text("ProfileSummary_Item_Lighting");
        var value = item.Value switch
        {
            bool on => AppStrings.Text(on ? "ProfileValueOn" : "ProfileValueOff"),
            MouseDynamicSensitivityProfile sensitivity => AppStrings.Text(!sensitivity.Enabled ? "ProfileValueOff"
                : sensitivity.Mode switch { 0 => "DynamicSensitivityClassic", 1 => "DynamicSensitivityNatural",
                    2 => "DynamicSensitivityJump", _ => "DynamicSensitivityCustom" }),
            ViperDpiStagesProfile stages => string.Join(" / ", stages.Stages.Select(stage =>
                stage.X == stage.Y ? stage.X.ToString() : $"{stage.X} × {stage.Y}")),
            LightingProfile lighting => Enum.TryParse<OpenSynapse.Windows.Protocols.RazerHidLightingEffect>(
                lighting.Effect, true, out var effect) ? AppStrings.Text("RazerHidEffect" + effect) : lighting.Effect,
            string text => text,
            ValueType number => number.ToString(),
            _ => null,
        };
        if (value is not null) value += item.LabelKey switch
        {
            "ProfileSummary_Item_PollingRate" or "ProfileSummary_Item_RefreshRate" => " Hz",
            "ProfileSummary_Item_IdleTimeout" or "ProfileSummary_Item_AutoSleep" or "ProfileSummary_Item_TimeToDim" => " s",
            "ProfileSummary_Item_ChargeLimit" or "ProfileSummary_Item_DisplayBrightness" => "%",
            _ => "",
        };
        return AppStrings.FormatText("ProfileSummaryLine", AppStrings.Text("ProfileScope_" + item.Scope),
            value is null ? label : $"{label}  {value}");
    }

    private bool BrowsedHasCpuPowerOverrideAboveGlobal()
    {
        if (!_getProfile().Profiles.TryGetValue(BrowsedProfileName, out var profile))
        {
            return false;
        }

        return HasCpuPower(profile.PluggedIn.Blade) ||
            HasCpuPower(profile.LowPowerAdapter.Blade) ||
            HasCpuPower(profile.OnBattery.Blade) ||
            profile.Devices.Values.Any(settings => HasCpuPower(settings.Blade));

        static bool HasCpuPower(BladeProfileSettings? settings) =>
            settings is not null && CpuPowerLimitProfile.Read(settings) is not null;
    }
    public Visibility EmptyDetailsVisibility => Details.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    internal ProfileDocument Snapshot() => _getProfile().Clone();

    public void Browse(string name)
    {
        if (!_getProfile().Profiles.ContainsKey(name)) return;
        _browsedProfileName = name;
        RefreshSelection();
    }

    internal void RefreshLibrary()
    {
        OnPropertyChanged(nameof(Library));
        RefreshSelection();
    }

    internal void RefreshDeviceDetails()
    {
        OnPropertyChanged(nameof(Details));
        OnPropertyChanged(nameof(EmptyDetailsVisibility));
    }

    public async Task RemoveBrowsedDeviceAsync(string deviceKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return;
        var profileName = BrowsedProfileName;
        if (!_getProfile().Profiles.TryGetValue(profileName, out var profile) ||
            !profile.Devices.ContainsKey(deviceKey)) return;

        await RunProfileOperationAsync(AppStrings.Text("ProfileRemoveDeviceSettings"), () =>
        {
            if (_getProfile().Profiles.TryGetValue(profileName, out var current))
                ProfileDeviceBindings.Exclude(current, deviceKey);
            RefreshProfileState();
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public async Task SetBrowsedDeviceIncludedAsync(
        string deviceKey, bool included, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(deviceKey)) return;
        var profileName = BrowsedProfileName;
        if (!_getProfile().Profiles.TryGetValue(profileName, out var profile)) return;
        if (!included && !profile.Devices.ContainsKey(deviceKey) &&
            ProfileDeviceBindings.IsExcluded(profile, deviceKey)) return;

        await RunProfileOperationAsync(
            AppStrings.Text(included ? "ProfileDeviceIncludeAction" : "ProfileDeviceExcludeAction"),
            () =>
            {
                if (_getProfile().Profiles.TryGetValue(profileName, out var current))
                {
                    if (included) ProfileDeviceBindings.Include(current, deviceKey);
                    else ProfileDeviceBindings.Exclude(current, deviceKey);
                }
                RefreshProfileState();
                return Task.CompletedTask;
            }, cancellationToken, apply: false);
    }

    private void RefreshSelection()
    {
        if (_browsedProfileName is not null && !_getProfile().Profiles.ContainsKey(_browsedProfileName))
            _browsedProfileName = null;
        foreach (var property in new[] { nameof(BrowsedProfileName), nameof(BrowsedIsCurrent),
            nameof(CanActivateBrowsed), nameof(Details), nameof(EmptyDetailsVisibility), nameof(ApplicationStatus),
            nameof(SaveContext), nameof(BrowseStudioLightingEnabled), nameof(StudioLightingTitle),
            nameof(StudioLightingTitleVisibility) })
            OnPropertyChanged(property);
        CpuPowerEditor.Refresh();
    }

    internal void ApplicationQueued() => SetApplicationStatus("ProfileApplyQueued", InfoBarSeverity.Informational, true);
    internal void ApplicationStarted()
    {
        if (_applicationPending) SetApplicationStatus("ProfileApplying", InfoBarSeverity.Informational, true);
    }
    internal void ApplicationFinished(IReadOnlyList<string> errors, bool hasDevices)
    {
        if (_applicationPending)
        {
            _applicationPending = false;
            _applicationSeverity = errors.Count > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
            _applicationStatus = errors.Count > 0
                ? AppStrings.FormatText("ProfileApplyPartial", ActiveProfileName) + "\n" + string.Join("\n", errors.Distinct())
                : AppStrings.FormatText(hasDevices ? "ProfileApplied" : "ProfileSavedOffline", ActiveProfileName);
            NotifyApplicationStatus();
        }
        CompleteSwitchNotification(errors, hasDevices);
    }
    internal void ApplicationInterrupted()
    {
        if (_applicationPending) SetApplicationStatus("ProfileApplyInterrupted", InfoBarSeverity.Warning, false);
        CompleteSwitchNotification([AppStrings.FormatText("ProfileApplyInterrupted", ActiveProfileName)], hasDevices: true);
    }
    public void RetryApplication() => _requestProfileApply();
    private void SetApplicationStatus(string key, InfoBarSeverity severity, bool pending)
    {
        _applicationStatus = AppStrings.FormatText(key, ActiveProfileName);
        _applicationSeverity = severity;
        _applicationPending = pending;
        NotifyApplicationStatus();
    }
    private void NotifyApplicationStatus()
    {
        foreach (var property in new[] { nameof(ApplicationStatus), nameof(ApplicationSeverity),
            nameof(RetryVisibility), nameof(CanActivateBrowsed) }) OnPropertyChanged(property);
    }

    internal async Task CreateLibraryProfileAsync(string name, string? source, CancellationToken token)
    {
        if (!await _macros.CommitMacroEditsBeforeProfileSwitchAsync(token)) return;
        await RunProfileOperationAsync(AppStrings.FormatText("CreateProfile", name), () =>
        {
            if (source is null) ProfileCatalog.Create(_getProfile(), name);
            else ProfileCatalog.Clone(_getProfile(), source, name);
            _browsedProfileName = name;
            RefreshProfileState();
            return Task.CompletedTask;
        }, token, apply: false);
    }

    internal async Task ImportSelectionAsync(ProfileDocument imported, IReadOnlyDictionary<string, string> names,
        bool replace, CancellationToken token)
    {
        if (!await _macros.CommitMacroEditsBeforeProfileSwitchAsync(token)) return;
        await RunProfileOperationAsync(AppStrings.Text("ProfileImportAction"), async () =>
        {
            var merged = ProfileTransfer.Merge(_getProfile(), imported, names, replace);
            if (replace) await BackupBeforeRestoreAsync(token);
            _setProfile(merged);
            _browsedProfileName = names.Values.First();
            RefreshProfileState();
        }, token, apply: replace && names.Values.Contains(ActiveProfileName, StringComparer.OrdinalIgnoreCase));
    }

    private async Task BackupBeforeRestoreAsync(CancellationToken token)
    {
        var folder = Path.Combine(Path.GetDirectoryName(_profileStore.FilePath)!, "profile-backups");
        Directory.CreateDirectory(folder);
        await ProfileStore.ExportAsync(_getProfile().Clone(),
            Path.Combine(folder, $"profiles-{DateTime.Now:yyyyMMdd-HHmmss-fff}.json"), token);
    }

    internal async Task RestoreLibraryAsync(ProfileDocument imported, CancellationToken token)
    {
        if (!await _macros.CommitMacroEditsBeforeProfileSwitchAsync(token)) return;
        await RunProfileOperationAsync(AppStrings.Text("ProfileRestoreAction"), async () =>
        {
            await BackupBeforeRestoreAsync(token);
            _setProfile(imported.Clone());
            RefreshProfileState();
        }, token);
        var missing = _countMissingProfileReferences(_getProfile().Profiles.Keys);
        if (missing > 0) ProfileStatusText += " · " + AppStrings.FormatText("ProfileImportMissingReferences", missing);
    }
}
