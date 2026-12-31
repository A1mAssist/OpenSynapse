using OpenSynapse.Core.Macros;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace
{
    /// <summary>Rebuilds the input hook and its private-key readers after a suspend.</summary>
    internal void RestartInputHook() => _macroRuntime.RestartInputHook();

    internal void StopMacroPlaybackForProfileSwitch()
    {
        CancelMacroPlaybackCountdown();
        _macroRuntime.StopPlayback();
    }

    private void OnMacroPlaybackStartRequested()
    {
        if (_macroDispatcherQueue is not { } dispatcher) return;
        var revision = Volatile.Read(ref _playbackRevision);
        if (dispatcher.HasThreadAccess) Start();
        else dispatcher.TryEnqueue(Start);

        void Start()
        {
            // The selection, profile or playback may have changed while the hook waited for the UI.
            if (revision != _playbackRevision || _profileTransitionActive || _macroRuntime.IsPlaying) return;
            _ = PlaySelectedMacroAsync(useCountdown: false, CancellationToken.None);
        }
    }

    private void OnMacroPlaybackStarted(
        MacroDefinition macro,
        MacroTriggerMode? triggerMode,
        MacroPlaybackMode playbackMode)
    {
        _diagnosticLog.TryWrite(
            "macro",
            $"started id={macro.Id} trigger={triggerMode?.ToString() ?? "manual"} playback={playbackMode} steps={MacroStepTree.Enumerate(macro.Steps).Count()}");
        if (playbackMode != MacroPlaybackMode.RepeatUntilStopped ||
            triggerMode is (MacroTriggerMode.Hold or MacroTriggerMode.HoldRepeat))
        {
            return;
        }

        if (_macroDispatcherQueue is not { } dispatcher)
        {
            return;
        }

        void Notify()
        {
            var name = string.IsNullOrWhiteSpace(macro.Name)
                ? AppStrings.Text("MacroUntitled")
                : macro.Name.Trim();
            var stopShortcut = _getActiveProfile().Shortcuts.MacroPlaybackStop is { } input
                ? MacroRowViewModel.DescribeInput(input)
                : AppStrings.Text("MacroPlaybackStopShortcutDefault");
            MacroContinuousPlaybackStarted?.Invoke(
                AppStrings.Text("MacroContinuousPlaybackTitle"),
                AppStrings.FormatText("MacroContinuousPlaybackBody", name, stopShortcut));
        }

        dispatcher.TryEnqueue(Notify);
    }

    internal void CancelMacroPlaybackCountdown()
    {
        Interlocked.Increment(ref _playbackRevision);
        if (_macroPlaybackCountdownCancellation is not { } countdown) return;
        SetPlaybackCountdown(null);
        countdown.Cancel();
    }

    public Task PlaySelectedMacroAsync(CancellationToken cancellationToken = default) =>
        PlaySelectedMacroAsync(useCountdown: true, cancellationToken);

    private async Task PlaySelectedMacroAsync(
        bool useCountdown,
        CancellationToken cancellationToken)
    {
        if (IsMacroPlaybackCountdown)
        {
            CancelMacroPlaybackCountdown();
            if (useCountdown)
            {
                StatusText = AppStrings.Text("MacroPlaybackCountdownCanceled");
                return;
            }
        }

        if (_profileTransitionActive || !CanManageMacros)
        {
            StatusText = AppStrings.Text("MacroLibraryBusy");
            return;
        }
        if (IsMacroRecording || IsMacroCountdown)
        {
            StatusText = AppStrings.Text("MacroRecording");
            return;
        }

        if (EditableMacro is not { } selected || selected.Definition.Steps.Count == 0)
        {
            StatusText = AppStrings.Text("MacroEmpty");
            return;
        }

        if (IsMacroPlaying || _macroRuntime.IsPlaying)
        {
            StatusText = AppStrings.Text("MacroAlreadyPlaying");
            return;
        }

        if (MacroValidationError(selected.Definition) is { } error)
        {
            StatusText = error;
            return;
        }

        CancelMacroStepCapture();
        CancelMacroPlaybackShortcutCapture();
        if (useCountdown && !await WaitForEditorCountdownAsync(cancellationToken)) return;
        await PlaySelectedMacroCoreAsync(selected, cancellationToken);
    }

    // Only the editor button needs time to switch to the target window.
    private async Task<bool> WaitForEditorCountdownAsync(CancellationToken cancellationToken)
    {
        using var countdown = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        SetPlaybackCountdown(countdown);
        try
        {
            for (var remaining = 3; remaining > 0; remaining--)
            {
                StatusText = AppStrings.FormatText("MacroPlaybackCountdown", remaining);
                await Task.Delay(TimeSpan.FromSeconds(1), countdown.Token);
            }
            countdown.Token.ThrowIfCancellationRequested();
            return true;
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_macroPlaybackCountdownCancellation, countdown))
                StatusText = AppStrings.Text("MacroPlaybackCountdownCanceled");
            return false;
        }
        finally
        {
            if (ReferenceEquals(_macroPlaybackCountdownCancellation, countdown))
                SetPlaybackCountdown(null);
        }
    }

    private async Task PlaySelectedMacroCoreAsync(
        MacroRowViewModel selected,
        CancellationToken cancellationToken)
    {
        IsMacroPlaying = true;
        IsMacroPaused = false;
        StatusText = AppStrings.Text("MacroPlaying");
        try
        {
            await _macroRuntime.PlayAsync(selected.Definition, cancellationToken);
            StatusText = AppStrings.Text("MacroPlayed");
        }
        catch (OperationCanceledException)
        {
            StatusText = AppStrings.Text("MacroPlayCanceled");
        }
        catch (Exception exception)
        {
            StatusText = AppStrings.FormatText("MacroRuntimeError", exception.Message);
        }
        finally
        {
            SyncMacroPlaybackState();
        }
    }

    public void StopMacroPlayback()
    {
        var wasCountingDown = IsMacroPlaybackCountdown;
        CancelMacroPlaybackCountdown();
        var wasPlaying = IsMacroPlaying || _macroRuntime.IsPlaying;
        if (wasCountingDown && !wasPlaying)
        {
            StatusText = AppStrings.Text("MacroPlaybackCountdownCanceled");
            return;
        }

        _macroRuntime.StopPlayback();
        if (wasPlaying)
        {
            StatusText = AppStrings.Text("MacroPlayStopping");
        }
    }

    public void PauseMacroPlayback()
    {
        _macroRuntime.PausePlayback();
        SyncMacroPlaybackState();
        if (IsMacroPaused)
        {
            StatusText = AppStrings.Text("MacroPaused");
        }
    }

    public void ResumeMacroPlayback()
    {
        _macroRuntime.ResumePlayback();
        SyncMacroPlaybackState();
        if (IsMacroPlaying && !IsMacroPaused)
        {
            StatusText = AppStrings.Text("MacroResumed");
        }
    }

    public void ToggleMacroPlaybackPause()
    {
        SyncMacroPlaybackState();
        if (IsMacroPaused)
        {
            ResumeMacroPlayback();
        }
        else
        {
            PauseMacroPlayback();
        }
    }

    private void OnMacroPlaybackStateChanged()
    {
        if (_macroDispatcherQueue is not { } dispatcher)
        {
            return;
        }

        if (dispatcher.HasThreadAccess)
        {
            SyncMacroPlaybackState();
            return;
        }

        dispatcher.TryEnqueue(SyncMacroPlaybackState);
    }

    private void SyncMacroPlaybackState()
    {
        var wasPlaying = IsMacroPlaying;
        IsMacroPlaying = _macroRuntime.IsPlaying;
        IsMacroPaused = _macroRuntime.IsPaused;
        var wasHolding = IsMacroHolding;
        IsMacroHolding = _macroRuntime.IsHolding;
        if (IsMacroHolding && !wasHolding)
        {
            StatusText = AppStrings.Text("MacroHoldPlaying");
        }
        if (wasPlaying && !IsMacroPlaying)
        {
            _diagnosticLog.TryWrite("macro", "playback stopped");
        }
    }
}
