using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.ViewModels;

public sealed record StudioOutputChoice(string InstanceId, string Name, bool IsOnline, bool IsSelected);

public sealed partial class LightingStudioViewModel
{
    private StudioOutputScope _appliedScope => _playback._appliedScope;
    private StudioOutputScope _activeScope => _playback._activeScope;
    private HashSet<string> _onboardDetachedDevices => _playback._onboardDetachedDevices;
    private Dictionary<string, string> _appliedNames => _playback._appliedNames;
    private StudioOutputScope PendingScope => _project.SelectedProfile?.OutputScope ?? new();
    internal bool AppliedOutputIncludes(string id) => _playback.AppliedOutputIncludes(id);
    private static bool ScopeIncludes(StudioOutputScope scope, StudioDeviceOption device) =>
        device.EffectiveInstanceId is { Length: > 0 } id && scope.Includes(id);

    public IReadOnlyList<StudioOutputChoice> GetOutputChoices()
    {
        var scope = PendingScope;
        var choices = Devices.Where(device => !device.HasNoPixelOutput && device.HasMatrix &&
                !string.IsNullOrWhiteSpace(device.EffectiveInstanceId))
            .DistinctBy(device => device.EffectiveInstanceId, StringComparer.OrdinalIgnoreCase)
            .Select(device => new StudioOutputChoice(device.EffectiveInstanceId!, device.Name,
                device.IsOutputAvailable,
                ScopeIncludes(scope, device))).ToList();
        foreach (var target in scope.Targets)
            if (!choices.Any(choice => StudioLedSelection.SameInstance(choice.InstanceId, target.InstanceId)))
                choices.Add(new StudioOutputChoice(target.InstanceId, target.Name, false, true));
        return choices;
    }

    public string PendingOutputSummary => FormatScopeSummary(
        "LightingStudioPendingOutputScope", GetOutputChoices().Where(choice => choice.IsSelected));
    public string ApplyButtonText => AppStrings.FormatText("StudioApplyDeviceCount",
        GetOutputChoices().Count(choice => choice.IsSelected && choice.IsOnline));

    public string AppliedOutputSummary => IsApplied
        ? _appliedNames.Count == 0
            ? OnboardOutputStatus
            : FormatScopeSummary("LightingStudioAppliedOutputScope", _appliedNames.Select(pair =>
                new StudioOutputChoice(pair.Key, pair.Value,
                    Devices.Any(device => device.IsOutputAvailable &&
                        StudioLedSelection.SameInstance(device.EffectiveInstanceId, pair.Key)), true)))
        : AppStrings.Text(_waitingForDevices ? "LightingStudioWaiting" : "LightingStudioStatusStopped");

    private static string FormatScopeSummary(string key, IEnumerable<StudioOutputChoice> choices)
    {
        var selected = choices.ToArray();
        return AppStrings.FormatText(key, selected.Length, string.Join(", ", selected.Select(choice =>
            choice.IsOnline ? choice.Name : AppStrings.FormatText("LightingStudioOutputOffline", choice.Name))));
    }

    public void SetOutputScope(StudioOutputScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (_project.SelectedProfile is not { } profile) return;
        profile.OutputScope = scope.Clone();
        QueueEditorSave();
        _worldDirty = true;
        _sceneProfile = null;
        _ = EnsureInputAsync();
        _history?.Capture();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        NotifyOutputScope();
        DocumentChanged?.Invoke(this, EventArgs.Empty);
    }

    public async Task ApplyAllAsync()
    {
        SetOutputScope(new StudioOutputScope());
        await ApplyAsync(userInitiated: true);
    }

    public Task ApplyCurrentAsync() => SelectedDevice?.EffectiveInstanceId is { Length: > 0 } id
        ? ApplySelectedAsync([id]) : Task.CompletedTask;

    public async Task ApplySelectedAsync(IEnumerable<string> instanceIds)
    {
        var choices = GetOutputChoices().ToDictionary(choice => choice.InstanceId, StringComparer.OrdinalIgnoreCase);
        var scope = new StudioOutputScope { Mode = StudioOutputScopeMode.Selected };
        foreach (var id in instanceIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (choices.TryGetValue(id, out var choice))
                scope.Targets.Add(new StudioOutputTarget(id, choice.Name));
        }
        SetOutputScope(scope);
        await ApplyAsync(userInitiated: true);
    }

    private void NotifyOutputScope()
    {
        if (IsApplied)
        {
            foreach (var device in Devices.Where(device => !device.HasNoPixelOutput && device.HasMatrix &&
                         ScopeIncludes(_activeScope, device)))
            {
                if (device.PackPort is { } port && !port.Owned) _appliedNames.Remove(port.Id);
                else _appliedNames[device.EffectiveInstanceId!] = device.Name;
            }
        }
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(ApplyButtonText));
        OnPropertyChanged(nameof(PendingOutputSummary));
        OnPropertyChanged(nameof(AppliedOutputSummary));
    }


}
