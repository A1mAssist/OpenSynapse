using System.Diagnostics;

namespace OpenSynapse.App.ViewModels;

/// <summary>Actual onboard slot ids offered by a keyboard plus any stored slot names.</summary>
public sealed record StudioOnboardSlotInfo(
    IReadOnlyList<byte> Slots,
    IReadOnlyDictionary<byte, string> Names);

/// <summary>
/// Reads the device's real onboard slot ids and stored names so the studio selector
/// uses the same list and labels as the device page.
/// </summary>
public sealed partial class LightingStudioViewModel
{
    private Func<string, ushort, CancellationToken, Task<StudioOnboardSlotInfo?>>?
        _readOnboardProfileNamesAsync;
    private readonly Dictionary<string, StudioOnboardSlotInfo> _onboardSlotInfo =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _onboardSlotInfoAttempted =
        new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _onboardSlotNamesCancellation;

    internal void SetOnboardProfileNameReader(
        Func<string, ushort, CancellationToken, Task<StudioOnboardSlotInfo?>>? reader)
    {
        _readOnboardProfileNamesAsync = reader;
        _onboardSlotInfo.Clear();
        _onboardSlotInfoAttempted.Clear();
        NotifyOnboardBindingChanged();
    }

    private IReadOnlyList<byte> OnboardSlotsForCurrentTarget()
    {
        if (OnboardBindingTarget?.EffectiveInstanceId is { Length: > 0 } instanceId &&
            _onboardSlotInfo.TryGetValue(instanceId, out var info) && info.Slots.Count > 0)
        {
            return info.Slots;
        }
        return [1, 2, 3, 4, 5];
    }

    private void RebuildOnboardSlotChoices()
    {
        var choices = new List<StudioOnboardSlotChoice>
        {
            new(0, AppStrings.Text("LightingStudioOnboardBindingUnbound")),
        };
        foreach (var slot in OnboardSlotsForCurrentTarget())
        {
            choices.Add(new StudioOnboardSlotChoice(
                slot, AppStrings.FormatText("LightingStudioOnboardBindingSlot", slot)));
        }
        OnboardSlotChoices = choices;
        UpdateOnboardSlotLabels();
        var previous = _updatingOnboardSlotSelection;
        _updatingOnboardSlotSelection = true;
        try
        {
            OnPropertyChanged(nameof(OnboardSlotChoices));
            OnPropertyChanged(nameof(SelectedOnboardProfileSlot));
        }
        finally
        {
            _updatingOnboardSlotSelection = previous;
        }
    }

    private void SyncOnboardSlotChoices()
    {
        var slots = OnboardSlotsForCurrentTarget();
        if (OnboardSlotChoices.Count == slots.Count + 1 &&
            OnboardSlotChoices.Skip(1).Select(choice => choice.Value).SequenceEqual(slots))
        {
            return;
        }
        RebuildOnboardSlotChoices();
    }

    private void UpdateOnboardSlotLabels()
    {
        if (OnboardSlotChoices.Count == 0) return;
        IReadOnlyDictionary<byte, string>? names = null;
        if (OnboardBindingTarget?.EffectiveInstanceId is { Length: > 0 } instanceId &&
            _onboardSlotInfo.TryGetValue(instanceId, out var info))
        {
            names = info.Names;
        }

        foreach (var choice in OnboardSlotChoices)
        {
            if (choice.Value == 0) continue;
            var label = names is not null &&
                names.TryGetValue(choice.Value, out var name) &&
                !string.IsNullOrWhiteSpace(name)
                    ? $"{name.Trim()} ({choice.Value})"
                    : AppStrings.FormatText("LightingStudioOnboardBindingSlot", choice.Value);
            choice.UpdateLabel(label);
        }
    }

    private void EnsureOnboardSlotNamesLoaded()
    {
        if (_readOnboardProfileNamesAsync is not { } reader || _disposed != 0) return;
        if (OnboardBindingTarget?.EffectiveInstanceId is not { Length: > 0 } instanceId) return;
        if (_onboardSlotInfo.ContainsKey(instanceId) ||
            !_onboardSlotInfoAttempted.Add(instanceId))
        {
            return;
        }

        _onboardSlotNamesCancellation?.Cancel();
        _onboardSlotNamesCancellation?.Dispose();
        var cancellation = new CancellationTokenSource();
        _onboardSlotNamesCancellation = cancellation;
        _ = LoadOnboardSlotNamesAsync(reader, instanceId, OnboardBindingTarget.EffectiveProductId, cancellation);
    }

    private async Task LoadOnboardSlotNamesAsync(
        Func<string, ushort, CancellationToken, Task<StudioOnboardSlotInfo?>> reader,
        string instanceId,
        ushort productId,
        CancellationTokenSource cancellation)
    {
        try
        {
            var info = await reader(instanceId, productId, cancellation.Token);
            if (cancellation.Token.IsCancellationRequested || _disposed != 0) return;
            if (info is null)
            {
                // A busy or sleeping device must not permanently hide the slot names;
                // the next device/selection change can try again.
                _onboardSlotInfoAttempted.Remove(instanceId);
                return;
            }

            var names = new Dictionary<byte, string>();
            foreach (var pair in info.Names)
            {
                if (string.IsNullOrWhiteSpace(pair.Value)) continue;
                names[pair.Key] = pair.Value.Trim();
            }
            var slots = info.Slots.Count > 0
                ? info.Slots.Distinct().OrderBy(slot => slot).ToArray()
                : [1, 2, 3, 4, 5];
            _onboardSlotInfo[instanceId] = new StudioOnboardSlotInfo(slots, names);
            RetitlePlaceholderSlotProfiles(instanceId, names);

            if (string.Equals(
                    OnboardBindingTarget?.EffectiveInstanceId,
                    instanceId,
                    StringComparison.OrdinalIgnoreCase))
            {
                RebuildOnboardSlotChoices();
            }
        }
        catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested)
        {
            _onboardSlotInfoAttempted.Remove(instanceId);
        }
        catch (Exception exception)
        {
            _onboardSlotInfoAttempted.Remove(instanceId);
            Debug.WriteLine($"studio onboard profile name read failed for {instanceId}: {exception.Message}");
        }
    }

    /// <summary>
    /// A slot profile created before the firmware names arrived carries the generic
    /// slot label. Replace only that placeholder once a real name is known; titles
    /// the user typed are never changed.
    /// </summary>
    private void RetitlePlaceholderSlotProfiles(
        string instanceId,
        IReadOnlyDictionary<byte, string> names)
    {
        if (names.Count == 0) return;
        var changed = false;
        foreach (var binding in _project.OnboardProfileBindings)
        {
            if (!string.Equals(binding.DeviceId, instanceId, StringComparison.OrdinalIgnoreCase)) continue;
            var profile = _project.Profiles.FirstOrDefault(item =>
                string.Equals(item.Id, binding.StudioProfileId, StringComparison.OrdinalIgnoreCase));
            if (profile is null) continue;
            var placeholder = AppStrings.FormatText(
                "LightingStudioOnboardBindingSlot", binding.OnboardProfileId);
            if (!string.Equals(profile.Title, placeholder, StringComparison.Ordinal)) continue;
            if (!names.TryGetValue(binding.OnboardProfileId, out var name)) continue;
            profile.Title = $"{name.Trim()} ({binding.OnboardProfileId})";
            changed = true;
        }
        if (changed) OnPropertyChanged(nameof(SelectedProfile));
    }
}
