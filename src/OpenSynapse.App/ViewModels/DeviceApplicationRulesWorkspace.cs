using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Profiles;
using OpenSynapse.App.Runtime;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed class DeviceApplicationRuleRowViewModel : INotifyPropertyChanged
{
    public DeviceApplicationRuleRowViewModel(DeviceApplicationRule rule)
    {
        Rule = rule;
        Enabled = rule.Enabled;
        ApplyLighting = rule.ApplyLighting;
        _profileName = rule.ProfileName;
    }
    private string _profileName;
    private string _statusText = string.Empty;
    public DeviceApplicationRule Rule { get; }
    public string Id => Rule.Id;
    public string ExecutableName => Path.GetFileName(Rule.ExecutablePath);
    public string ExecutablePath => Rule.ExecutablePath;
    public string StatusText
    {
        get => _statusText;
        internal set { if (_statusText == value) return; _statusText = value; PropertyChanged?.Invoke(this, new(nameof(StatusText))); }
    }
    public bool Enabled { get; set; }
    public bool ApplyLighting { get; set; }
    public string ProfileName
    {
        get => _profileName;
        set
        {
            if (string.IsNullOrEmpty(value) || StringComparer.Ordinal.Equals(_profileName, value)) return;
            _profileName = value;
            PropertyChanged?.Invoke(this, new(nameof(ProfileName)));
        }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed partial class DeviceApplicationRulesWorkspace : INotifyPropertyChanged
{
    private readonly DeviceApplicationRuleStore _store;
    private readonly Func<ProfileDocument> _profiles;
    private readonly Func<IReadOnlyList<string>> _recentApplications;
    private readonly Func<DeviceApplicationSwitchCoordinator> _coordinator;
    private readonly Action _changed;
    private readonly DispatcherQueue? _dispatcher;
    private DeviceApplicationRuleDocument _document = new(1, true, []);
    private readonly SemaphoreSlim _mutationGate = new(1, 1);
    private DeviceBindingKey? _selected;
    private DeviceBindingKey? _renderedSelected;
    private bool _renderedEnabled;
    private string[] _renderedProfileNames = [];
    private string _runningApplicationsSignature = string.Empty;
    private string _migrationNotice = string.Empty;

    internal DeviceApplicationRulesWorkspace(
        DeviceApplicationRuleStore store,
        Func<ProfileDocument> profiles,
        Func<IReadOnlyList<string>> recentApplications,
        Func<DeviceApplicationSwitchCoordinator> coordinator,
        Action changed)
    {
        _store = store;
        _profiles = profiles;
        _recentApplications = recentApplications;
        _coordinator = coordinator;
        _changed = changed;
        // A null dispatcher means there is no UI thread to marshal to; refresh synchronously.
        _dispatcher = DispatcherQueue.GetForCurrentThread();
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<DeviceApplicationRuleRowViewModel> Rules { get; } = new();
    public ObservableCollection<DeviceApplicationRuleRowViewModel> DeviceRules { get; } = new();
    public string StatusText { get; internal set; } = string.Empty;
    public Visibility StatusVisibility => string.IsNullOrWhiteSpace(StatusText)
        ? Visibility.Collapsed : Visibility.Visible;
    public ObservableCollection<string> RunningApplications { get; } = new();
    public IReadOnlyList<string> ProfileNames => _profiles().Profiles.Keys.Order().ToArray();
    public bool Enabled { get => _document.Enabled; set => _ = SetEnabledAsync(value); }
    public string EffectiveProfileText
    {
        get
        {
            if (_selected is not { } key || _coordinator().GetState(key) is not { } state ||
                state.ActiveRuleId is null || state.AppliedProfileName is null) return string.Empty;
            var rule = _document.Rules.FirstOrDefault(item => item.Id == state.ActiveRuleId);
            return AppStrings.FormatText("ProfileEffectiveContext", state.AppliedProfileName,
                rule is null ? string.Empty : Path.GetFileName(rule.ExecutablePath));
        }
    }
    internal DeviceApplicationRuleDocument Document => _document;

    internal async Task LoadAsync(CancellationToken token)
    {
        await _mutationGate.WaitAsync(token);
        try { await UpdateAsync(await _store.LoadAsync(token)); }
        finally { _mutationGate.Release(); }
    }

    internal async Task MigrateAsync(CancellationToken token)
    {
        var added = 0;
        await MutateAsync(document =>
        {
            var result = DeviceApplicationRuleMigration.Migrate(document, _profiles());
            added = result.Added;
            return result.Document;
        }, token);
        if (added > 0)
        {
            _migrationNotice = AppStrings.Get(
                "Legacy application bindings were migrated to app-wide profile rules.");
            Refresh();
        }
    }

    internal void Select(DeviceBindingKey? key)
    {
        _selected = key;
        Refresh();
    }

    internal Task AddAsync(string executablePath, string profileName, CancellationToken token) =>
        MutateAsync(document => DeviceApplicationRuleCatalog.AddOrUpdate(document,
            new DeviceApplicationRule(Guid.NewGuid().ToString("N"), profileName, executablePath, true)), token);

    internal async Task SaveAsync(DeviceApplicationRuleRowViewModel row, CancellationToken token)
    {
        var profileName = (row.ProfileName ?? string.Empty).Split(" · ")[0].Trim();
        if (row.Enabled == row.Rule.Enabled &&
            row.ApplyLighting == row.Rule.ApplyLighting &&
            StringComparer.Ordinal.Equals(profileName, row.Rule.ProfileName))
        {
            return;
        }

        var edited = row.Rule with
        {
            ProfileName = profileName,
            Enabled = row.Enabled,
            ApplyLighting = row.ApplyLighting,
        };
        await MutateAsync(document =>
        {
            var latest = document.Rules.FirstOrDefault(rule => rule.Id == row.Id);
            if (latest is null) return document;
            return DeviceApplicationRuleCatalog.AddOrUpdate(document, latest with
            {
                ProfileName = edited.ProfileName != row.Rule.ProfileName ? edited.ProfileName : latest.ProfileName,
                Enabled = edited.Enabled != row.Rule.Enabled ? edited.Enabled : latest.Enabled,
                ApplyLighting = edited.ApplyLighting != row.Rule.ApplyLighting ? edited.ApplyLighting : latest.ApplyLighting,
            });
        }, token);
    }

    internal async Task RemoveAsync(string id, CancellationToken token) =>
        await MutateAsync(document => DeviceApplicationRuleCatalog.Remove(document, id), token);

    internal Task EditAsync(string? id, string executablePath, string profile,
        bool enabled, bool applyLighting, CancellationToken token) =>
        MutateAsync(document =>
        {
            if (id is not null && !document.Rules.Any(rule => rule.Id == id))
                throw new InvalidOperationException("The application rule was deleted. Reopen the editor before saving.");
            return DeviceApplicationRuleCatalog.AddOrUpdate(
            id is null ? document : DeviceApplicationRuleCatalog.Remove(document, id),
            new DeviceApplicationRule(id ?? Guid.NewGuid().ToString("N"), profile, executablePath, enabled)
            {
                ApplyLighting = applyLighting,
            });
        }, token);

    [NotProfileScoped]
    internal async Task SetEnabledAsync(bool enabled, CancellationToken token = default)
    {
        await MutateAsync(document => document with { Enabled = enabled }, token);
    }

    internal async Task RenameProfile(string oldName, string newName, CancellationToken token = default) =>
        await MutateAsync(document => DeviceApplicationRuleCatalog.RenameProfileReferences(document, oldName, newName), token);

    internal int CountProfileReferences(string profileName) =>
        DeviceApplicationRuleCatalog.CountProfileReferences(_document, profileName);

    internal int CountMissingProfileReferences(IEnumerable<string> profileNames) =>
        DeviceApplicationRuleCatalog.CountMissingProfileReferences(_document, profileNames);

    internal void RefreshRunningApplications(IEnumerable<string> paths)
    {
        // Most recent foreground first: the dialog is itself foreground when opened,
        // so the game the user just left would otherwise be buried in the process list.
        var ordered = _recentApplications()
            .Concat(paths.Order(StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var signature = string.Join('\n', ordered);
        if (StringComparer.Ordinal.Equals(signature, _runningApplicationsSignature)) return;
        _runningApplicationsSignature = signature;
        // Clear only runs from user interaction (drop-down opened / device selected) while the page is alive.
        RunningApplications.Clear();
        foreach (var path in ordered) RunningApplications.Add(path);
    }

    internal void RefreshRunningApplications() =>
        RefreshRunningApplications(new WindowsActiveApplicationProvider().RunningExecutablePaths());

    private async Task MutateAsync(Func<DeviceApplicationRuleDocument, DeviceApplicationRuleDocument> update, CancellationToken token)
    {
        await _mutationGate.WaitAsync(token);
        try
        {
            token.ThrowIfCancellationRequested();
            var document = update(_document);
            if (ReferenceEquals(document, _document)) return;
            DeviceApplicationRuleCatalog.Validate(document);
            await _store.SaveAsync(document, token);
            await UpdateAsync(document);
        }
        finally { _mutationGate.Release(); }
    }

    private Task UpdateAsync(DeviceApplicationRuleDocument document)
    {
        _document = document;
        Refresh();
        _changed();
        EnabledChanged?.Invoke(document.Enabled);
        return Task.CompletedTask;
    }

    internal event Action<bool>? EnabledChanged;
    internal void RefreshView() => Refresh();

    private void Refresh()
    {
        if (_dispatcher is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(Refresh);
            return;
        }

        static bool Fill(ObservableCollection<DeviceApplicationRuleRowViewModel> target, IEnumerable<DeviceApplicationRule> source)
        {
            var rules = source as IReadOnlyList<DeviceApplicationRule> ?? source.ToArray();
            // These collections are bound to controls on pages that are being unloaded.
            // Clearing an unchanged collection makes WinUI raise CollectionChanged on the
            // departing ItemsRepeater, which throws 0x80004005 during fast navigation.
            if (target.Count == rules.Count &&
                target.Select(row => row.Rule).SequenceEqual(rules))
            {
                return false;
            }

            target.Clear();
            foreach (var rule in rules) target.Add(new(rule));
            return true;
        }
        var rules = _document.Rules
            .OrderBy(rule => rule.ProfileName, StringComparer.OrdinalIgnoreCase)
            .ThenBy(rule => rule.ExecutablePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var changed = Fill(Rules, rules);
        changed |= Fill(DeviceRules, rules);
        changed |= !Nullable.Equals(_renderedSelected, _selected);
        changed |= _renderedEnabled != _document.Enabled;
        var profileNames = ProfileNames.ToArray();
        changed |= !_renderedProfileNames.SequenceEqual(profileNames, StringComparer.Ordinal);
        _renderedProfileNames = profileNames;
        var states = _coordinator().States;
        foreach (var row in Rules.Concat(DeviceRules))
        {
            var missing = !_profiles().Profiles.ContainsKey(row.Rule.ProfileName);
            var matching = states.Values
                .Where(candidate => StringComparer.Ordinal.Equals(candidate.ActiveRuleId, row.Id))
                .ToArray();
            // Rules are app-wide now, so one row represents every connected device.
            var status = missing ? DeviceApplicationSwitchStatus.ProfileMissing
                : matching.Any(candidate => candidate.Status == DeviceApplicationSwitchStatus.ApplyFailed)
                    ? DeviceApplicationSwitchStatus.ApplyFailed
                : matching.Any(candidate => candidate.Status == DeviceApplicationSwitchStatus.Applied)
                    ? DeviceApplicationSwitchStatus.Applied
                    : DeviceApplicationSwitchStatus.WaitingForApplication;
            var statusText = AppStrings.Text(!row.Enabled || !_document.Enabled ? "ProfileValueOff" : "ProfileRuleState_" + status);
            if (!StringComparer.Ordinal.Equals(row.StatusText, statusText))
            {
                row.StatusText = statusText;
                changed = true;
            }

            var missingProfileName = row.Rule.ProfileName + " · " + AppStrings.Text("DeviceRuleProfileMissing");
            var displayedProfileName = missing ? missingProfileName : row.Rule.ProfileName;
            if ((StringComparer.Ordinal.Equals(row.ProfileName, row.Rule.ProfileName) ||
                 StringComparer.Ordinal.Equals(row.ProfileName, missingProfileName)) &&
                !StringComparer.Ordinal.Equals(row.ProfileName, displayedProfileName))
            {
                row.ProfileName = displayedProfileName;
                changed = true;
            }
        }
        var selectedStatusText = _selected is { } selected && states.TryGetValue(
            $"{selected.VendorId:X4}:{selected.ProductId:X4}:{selected.InstanceId.Trim()}", out var selectedState)
            ? selectedState.Status switch
            {
                DeviceApplicationSwitchStatus.Applied when selectedState.AppliedProfileName is { } profile =>
                    AppStrings.FormatText("DeviceRuleApplied", profile),
                DeviceApplicationSwitchStatus.WaitingForApplication => AppStrings.Text("DeviceRuleWaiting"),
                _ => string.Empty,
            }
            : string.Empty;
        if (!string.IsNullOrEmpty(_migrationNotice))
        {
            selectedStatusText = string.IsNullOrEmpty(selectedStatusText)
                ? _migrationNotice
                : $"{selectedStatusText} · {_migrationNotice}";
        }
        if (!StringComparer.Ordinal.Equals(StatusText, selectedStatusText))
        {
            StatusText = selectedStatusText;
            changed = true;
        }
        if (changed)
        {
            _renderedSelected = _selected;
            _renderedEnabled = _document.Enabled;
            OnPropertyChanged(null);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
