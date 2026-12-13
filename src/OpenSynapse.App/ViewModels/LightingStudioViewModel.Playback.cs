using OpenSynapse.Core.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>Serializes manual playback, startup replay and temporary lighting owners.</summary>
public sealed partial class LightingStudioViewModel
{
    private readonly SemaphoreSlim _outputLifecycleGate = new(1, 1);
    private StudioOutputScope? _suspendedOutputScope;
    private bool _suspendedWasPlaying;
    internal bool HasSuspendedOutput => _suspendedOutputScope is not null;
    internal Func<bool>? IsRuleLightingActive { get; set; }
    private bool RuleOwnsLighting => IsRuleLightingActive?.Invoke() == true;
    internal Func<Task>? BeforeApply { get; set; }

    public async Task ApplyAsync(bool userInitiated = false)
    {
        // Hand-back can re-enter the playback gate, so let a manual apply win first.
        if (userInitiated && BeforeApply is { } before) await before();
        await _outputLifecycleGate.WaitAsync();
        try
        {
            // Discovery can apply a game rule before the saved Studio project loads.
            if (RuleOwnsLighting)
            {
                RememberOutput(PendingScope);
                return;
            }
            _suspendedOutputScope = null;
            await ApplyOutputCoreAsync(null);
        }
        finally { _outputLifecycleGate.Release(); }
    }

    private void RememberOutput(StudioOutputScope scope)
    {
        _suspendedOutputScope = scope.Clone();
        _suspendedWasPlaying = IsPlaying;
    }

    internal async Task SuspendForExternalAsync()
    {
        await _outputLifecycleGate.WaitAsync();
        try
        {
            if (!IsApplied)
            {
                // A visible preview can own the sampler without a hardware session.
                if (RuleOwnsLighting) await EnsureInputAsync();
                return;
            }
            RememberOutput(_appliedScope);
            await StopOutputCoreAsync(preserveAppliedState: true);
        }
        finally { _outputLifecycleGate.Release(); }
    }

    internal async Task ResumeAfterExternalAsync()
    {
        await _outputLifecycleGate.WaitAsync();
        try
        {
            if (RuleOwnsLighting) return;
            if (_suspendedOutputScope is not { } scope)
            {
                await EnsureInputAsync();
                return;
            }
            await ApplyOutputCoreAsync(scope);
            if (IsApplied)
            {
                _suspendedOutputScope = null;
                IsPlaying = _suspendedWasPlaying;
            }
        }
        finally { _outputLifecycleGate.Release(); }
    }
}
