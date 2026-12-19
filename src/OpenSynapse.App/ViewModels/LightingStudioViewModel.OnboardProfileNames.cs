using System.Diagnostics;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Reads the stored names of the device's onboard profile slots once per device
/// so the studio selector can show the same labels as the device page.
/// </summary>
public sealed partial class LightingStudioViewModel
{
    private Func<string, ushort, CancellationToken, Task<IReadOnlyDictionary<byte, string>?>>? _readOnboardProfileNamesAsync;
    private readonly Dictionary<string, IReadOnlyDictionary<byte, string>> _onboardSlotNames =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _onboardSlotNamesAttempted =
        new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _onboardSlotNamesCancellation;

    internal void SetOnboardProfileNameReader(
        Func<string, ushort, CancellationToken, Task<IReadOnlyDictionary<byte, string>?>>? reader)
    {
        _readOnboardProfileNamesAsync = reader;
        _onboardSlotNames.Clear();
        _onboardSlotNamesAttempted.Clear();
        NotifyOnboardBindingChanged();
    }

    private void UpdateOnboardSlotLabels()
    {
        if (OnboardSlotChoices.Count == 0) return;
        IReadOnlyDictionary<byte, string>? names = null;
        if (OnboardBindingTarget?.EffectiveInstanceId is { Length: > 0 } instanceId)
        {
            _onboardSlotNames.TryGetValue(instanceId, out names);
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
        if (_onboardSlotNames.ContainsKey(instanceId) ||
            !_onboardSlotNamesAttempted.Add(instanceId))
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
        Func<string, ushort, CancellationToken, Task<IReadOnlyDictionary<byte, string>?>> reader,
        string instanceId,
        ushort productId,
        CancellationTokenSource cancellation)
    {
        try
        {
            var names = await reader(instanceId, productId, cancellation.Token);
            if (cancellation.Token.IsCancellationRequested || _disposed != 0) return;
            if (names is not null)
            {
                var filtered = new Dictionary<byte, string>();
                foreach (var pair in names)
                {
                    if (pair.Key is < 1 or > 5 || string.IsNullOrWhiteSpace(pair.Value)) continue;
                    filtered[pair.Key] = pair.Value.Trim();
                }

                if (filtered.Count > 0) _onboardSlotNames[instanceId] = filtered;
            }

            if (string.Equals(
                    OnboardBindingTarget?.EffectiveInstanceId,
                    instanceId,
                    StringComparison.OrdinalIgnoreCase))
            {
                UpdateOnboardSlotLabels();
            }
        }
        catch (OperationCanceledException) when (cancellation.Token.IsCancellationRequested)
        {
            _onboardSlotNamesAttempted.Remove(instanceId);
        }
        catch (Exception exception)
        {
            Debug.WriteLine($"studio onboard profile name read failed for {instanceId}: {exception.Message}");
        }
    }
}
