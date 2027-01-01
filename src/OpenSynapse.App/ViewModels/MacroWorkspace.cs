using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MacroWorkspace : INotifyPropertyChanged
{
    private readonly MacroRuntime _macroRuntime;
    private readonly Func<ProfileDefinition> _getActiveProfile;
    private readonly Func<ProfileDocument?>? _getDocument;
    private readonly Func<CancellationToken, Task<bool>> _saveProfileAsync;
    private readonly LocalDiagnosticLog _diagnosticLog;
    private readonly SemaphoreSlim _macroSaveGate = new(1, 1);
    private readonly HashSet<string> _dirtyMacroIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _macroEditVersions = new(StringComparer.Ordinal);
    private MacroRowViewModel? _selectedMacro;
    private string _macroStatusText = AppStrings.Text("MacroStatusIdle");
    private bool _isMacroRecording;
    private bool _isMacroCountdown;
    private string? _recordingMacroId;
    private bool _recordingAppend;
    private bool _recordingStopSubscribed;
    private bool _isMacroStepCapturing;
    private CancellationTokenSource? _macroPlaybackShortcutCaptureCancellation;
    private CancellationTokenSource? _macroStepCaptureCancellation;
    private CancellationTokenSource? _macroCountdownCancellation;
    private CancellationTokenSource? _macroPlaybackCountdownCancellation;
    private int _playbackRevision;
    private MacroStepRowViewModel? _selectedMacroStep;
    private double _newMacroDelayMilliseconds = 1000;
    private MacroDelayMode _macroRecordingDelayMode = MacroDelayMode.Recorded;
    private double _macroRecordingFixedDelayMilliseconds = 100;
    private MacroMouseTrackingMode _macroRecordingMouseTrackingMode = MacroMouseTrackingMode.None;
    private bool _isMacroPlaying;
    private bool _isMacroPaused;
    private bool _isMacroHolding;
    private (MacroRowViewModel Row, bool WasDirty)? _pendingEnableToggle;
    private DispatcherQueue? _macroDispatcherQueue;
    private bool _profileTransitionActive;

    public MacroWorkspace(
        Func<ProfileDefinition> getActiveProfile,
        Func<CancellationToken, Task<bool>> saveProfileAsync,
        LocalDiagnosticLog diagnosticLog,
        IMacroInputSink? macroInputSink = null,
        Func<ProfileDocument?>? getDocument = null,
        Func<bool>? suspendRazerReaders = null)
    {
        _getActiveProfile = getActiveProfile;
        _saveProfileAsync = saveProfileAsync;
        _diagnosticLog = diagnosticLog;
        _getDocument = getDocument;
        _macroRuntime = new MacroRuntime(
            sink: macroInputSink,
            log: message => _diagnosticLog.TryWrite("macro-input", message),
            suspendRazerReaders: suspendRazerReaders);
        _macroRuntime.Error += SetMacroRuntimeError;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action<string, string>? MacroContinuousPlaybackStarted;

    /// <summary>
    /// Writes a software macro's original key assignment back to its device.
    /// The device workspace owns the transport; the macro workspace only owns
    /// the lifetime of the binding.
    /// </summary>
    public Func<MacroSoftwareBinding, CancellationToken, Task<bool>>? SoftwareBindingRestorer { get; set; }

    public Func<IReadOnlyList<MacroSoftwareBinding>, CancellationToken,
        Task<SoftwareBindingRestoreTransaction?>>? SoftwareBindingRestoreTransactionFactory { get; set; }

    public ObservableCollection<MacroRowViewModel> Items { get; } = new();
    public ObservableCollection<MacroStepRowViewModel> Steps { get; } = new();

    /// <summary>
    /// The on-screen key picker, so a step can be added without capturing input.
    /// </summary>
    public MacroKeyPickerViewModel KeyPicker { get; } = new();

    public MacroRowViewModel? SelectedMacro
    {
        get => _selectedMacro;
        set
        {
            if (ReferenceEquals(_selectedMacro, value))
            {
                return;
            }

            if (IsMacroRecording)
            {
                FinishRecordingTake();
            }

            CancelMacroStepCapture();
            CancelMacroPlaybackShortcutCapture();
            CancelMacroCountdown();
            CancelMacroPlaybackCountdown();
            _selectedMacro = value;
            OnPropertyChanged(nameof(EditableMacro));
            StatusText = string.Empty;
            _selectedMacroStep = null;
            RefreshMacroSteps(0);
            OnPropertyChanged();
            OnPropertyChanged(nameof(SelectedStep));
            OnPropertyChanged(nameof(MacroReferenceCandidates));
            NotifySelectedMacroChanged();
        }
    }

    public Visibility MacroEditorVisibility =>
        SelectedMacro is null ? Visibility.Collapsed : Visibility.Visible;

    public bool CanEditMacro =>
        SelectedMacro is not null && CanManageMacros && !IsMacroRecording && !IsMacroCountdown;

    public MacroStepRowViewModel? SelectedStep
    {
        get => _selectedMacroStep;
        set
        {
            if (ReferenceEquals(_selectedMacroStep, value))
            {
                return;
            }

            _selectedMacroStep = value;
            SyncPreviewSelection();
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroStepEditorVisibility));
            OnPropertyChanged(nameof(CanEditMacroStep));
        }
    }

    public Visibility MacroStepEditorVisibility =>
        SelectedStep is null ? Visibility.Collapsed : Visibility.Visible;

    public bool CanEditMacroStep => SelectedStep is not null && CanEditMacro;

    public Visibility MacroNoSelectionVisibility =>
        SelectedMacro is null ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MacroListEmptyVisibility =>
        Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public Visibility MacroEmptyStepsVisibility =>
        EditableMacro is null || EditableMacro.Definition.Steps.Count > 0
            ? Visibility.Collapsed
            : Visibility.Visible;

    public Visibility MacroHoldHintVisibility =>
        EditableMacro?.Definition is { } definition &&
        MacroValidator.HasHeldInputs(definition, ActiveMacroMap())
            ? Visibility.Visible
            : Visibility.Collapsed;

    public Visibility MacroUnsavedVisibility =>
        HasUnsavedMacroChanges ? Visibility.Visible : Visibility.Collapsed;

    public bool HasUnsavedMacroChanges => _dirtyMacroIds.Count > 0 || HasMacroDraftChanges;

    /// <summary>
    /// Playback time of the whole macro, including nested loops, referenced
    /// macros and the playback speed the runtime will actually use.
    /// </summary>
    public string MacroTotalDurationText
    {
        get
        {
            if (EditableMacro is not { } selected)
            {
                return string.Empty;
            }

            try
            {
                var macros = _getActiveProfile().Macros
                    .GroupBy(macro => macro.Id, StringComparer.Ordinal)
                    .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
                var (plan, playback) = BuildDurationPlan(selected.Definition, macros);
                if (plan.Warnings.Count > 0)
                {
                    return AppStrings.Text("MacroDurationUnavailable");
                }

                return playback == MacroPlaybackMode.RepeatUntilStopped
                        ? AppStrings.Text("MacroDurationContinuous")
                        : MacroTimeFormatter.FormatMilliseconds(plan.TotalDurationMilliseconds);
            }
            catch (Exception exception) when (exception is InvalidOperationException or ArgumentException)
            {
                return AppStrings.Text("MacroDurationUnavailable");
            }
        }
    }

    public IReadOnlyList<MacroReferenceOption> MacroReferenceCandidates
    {
        get
        {
            var selectedId = SelectedMacro?.Id;
            return Items
                .Where(macro => !StringComparer.Ordinal.Equals(macro.Id, selectedId))
                .Select(macro => new MacroReferenceOption(
                    macro.Id,
                    string.IsNullOrWhiteSpace(macro.Name)
                        ? AppStrings.FormatText("MacroDefaultName", Items.IndexOf(macro) + 1)
                        : macro.Name))
                .ToList();
        }
    }

    public int MacroRecordingDelayModeIndex
    {
        get => (int)_macroRecordingDelayMode;
        set
        {
            if (!Enum.IsDefined(typeof(MacroDelayMode), value) ||
                _macroRecordingDelayMode == (MacroDelayMode)value)
            {
                return;
            }

            _macroRecordingDelayMode = (MacroDelayMode)value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsMacroRecordingDelays));
            OnPropertyChanged(nameof(IsMacroRecordingFixedDelay));
            OnPropertyChanged(nameof(MacroRecordingDelayModeText));
            OnPropertyChanged(nameof(MacroRecordingDelayModeAutomationName));
        }
    }

    /// <summary>
    /// Label for the delay-mode menu button; the menu itself carries the options.
    /// </summary>
    public string MacroRecordingDelayModeText => _macroRecordingDelayMode switch
    {
        MacroDelayMode.Fixed => AppStrings.Text("MacroRecordDelayFixedLabel"),
        MacroDelayMode.None => AppStrings.Text("MacroRecordDelayNoneLabel"),
        _ => AppStrings.Text("MacroRecordDelayRecordedLabel"),
    };

    /// <summary>
    /// Screen-reader name for the delay-mode button: the option label plus its value.
    /// </summary>
    public string MacroRecordingDelayModeAutomationName =>
        $"{AppStrings.Text("MacroRecordDelayModeLabel")}: {MacroRecordingDelayModeText}";

    public bool IsMacroRecordingDelays
    {
        get => _macroRecordingDelayMode != MacroDelayMode.None;
        set
        {
            var mode = value ? MacroDelayMode.Recorded : MacroDelayMode.None;
            if (_macroRecordingDelayMode == mode)
            {
                return;
            }

            _macroRecordingDelayMode = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroRecordingDelayModeIndex));
            OnPropertyChanged(nameof(IsMacroRecordingFixedDelay));
            OnPropertyChanged(nameof(MacroRecordingDelayModeText));
            OnPropertyChanged(nameof(MacroRecordingDelayModeAutomationName));
        }
    }

    public double MacroRecordingFixedDelaySeconds
    {
        get => MacroRecordingFixedDelayMilliseconds / 1000d;
        set => MacroRecordingFixedDelayMilliseconds = Math.Round(value * 1000, MidpointRounding.AwayFromZero);
    }

    internal double MacroRecordingFixedDelayMilliseconds
    {
        get => _macroRecordingFixedDelayMilliseconds;
        set
        {
            if (!double.IsFinite(value)) return;

            var fixedDelay = Math.Clamp(Math.Round(value), 0, MacroDefinition.MaxDelayMilliseconds);
            if (_macroRecordingFixedDelayMilliseconds == fixedDelay) return;

            _macroRecordingFixedDelayMilliseconds = fixedDelay;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroRecordingFixedDelaySeconds));
        }
    }

    public bool IsMacroRecordingFixedDelay =>
        _macroRecordingDelayMode == MacroDelayMode.Fixed;

    public int MacroRecordingMouseTrackingModeIndex
    {
        get => (int)_macroRecordingMouseTrackingMode;
        set
        {
            if (!Enum.IsDefined(typeof(MacroMouseTrackingMode), value) ||
                _macroRecordingMouseTrackingMode == (MacroMouseTrackingMode)value)
            {
                return;
            }

            _macroRecordingMouseTrackingMode = (MacroMouseTrackingMode)value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(MacroRecordingMouseTrackingModeText));
            OnPropertyChanged(nameof(MacroRecordingMouseTrackingModeAutomationName));
        }
    }

    /// <summary>
    /// Label for the mouse-tracking menu button; the menu itself carries the options.
    /// </summary>
    public string MacroRecordingMouseTrackingModeText => _macroRecordingMouseTrackingMode switch
    {
        MacroMouseTrackingMode.Absolute => AppStrings.Text("MacroRecordMouseAbsoluteLabel"),
        MacroMouseTrackingMode.Relative => AppStrings.Text("MacroRecordMouseRelativeLabel"),
        MacroMouseTrackingMode.StartPoint => AppStrings.Text("MacroRecordMouseStartLabel"),
        MacroMouseTrackingMode.Foreground => AppStrings.Text("MacroRecordMouseForegroundLabel"),
        _ => AppStrings.Text("MacroRecordMouseNoneLabel"),
    };

    /// <summary>
    /// Screen-reader name for the mouse-tracking button: the option label plus its value.
    /// </summary>
    public string MacroRecordingMouseTrackingModeAutomationName =>
        $"{AppStrings.Text("MacroRecordMouseModeLabel")}: {MacroRecordingMouseTrackingModeText}";

    public double NewMacroDelayMilliseconds
    {
        get => _newMacroDelayMilliseconds;
        set
        {
            if (!double.IsFinite(value))
            {
                return;
            }

            var delay = Math.Clamp(
                Math.Round(value),
                0,
                MacroDefinition.MaxDelayMilliseconds);
            if (Math.Abs(_newMacroDelayMilliseconds - delay) < 0.001)
            {
                return;
            }

            _newMacroDelayMilliseconds = delay;
            OnPropertyChanged();
        }
    }

    public bool IsMacroStepCapturing
    {
        get => _isMacroStepCapturing;
        private set => SetField(ref _isMacroStepCapturing, value);
    }

    public string StatusText
    {
        get => _macroStatusText;
        private set => SetField(ref _macroStatusText, value);
    }

    public string MacroRecordButtonText => AppStrings.Text(
        _isMacroRecording
            ? "MacroStopRecording"
            : _isMacroCountdown
                ? "MacroCancelCountdown"
                : "MacroStartRecording");

    public string MacroPlayButtonText => AppStrings.Text("MacroPlayButton");

    public string MacroPlaybackShortcutText
    {
        get
        {
            var shortcuts = _getActiveProfile().Shortcuts;
            var start = shortcuts.MacroPlaybackStart is { } startInput
                ? MacroRowViewModel.DescribeInput(startInput)
                : AppStrings.Text("MacroPlaybackShortcutUnset");
            var stop = shortcuts.MacroPlaybackStop is { } stopInput
                ? MacroRowViewModel.DescribeInput(stopInput)
                : AppStrings.Text("MacroPlaybackStopShortcutDefault");
            return AppStrings.FormatText("MacroPlaybackShortcutSummary", start, stop);
        }
    }

    public string MacroPauseButtonText => AppStrings.Text(
        _isMacroPaused ? "MacroResumeButton" : "MacroPauseButton");

    public bool CanStartMacroRecording =>
        SelectedMacro is not null && CanManageMacros && !IsMacroRecording && !IsMacroCountdown &&
        !IsMacroPlaying && !IsMacroPlaybackCountdown;

    public bool CanStopMacroRecording => IsMacroRecording || IsMacroCountdown;

    public bool IsMacroRecording
    {
        get => _isMacroRecording;
        private set
        {
            if (!SetField(ref _isMacroRecording, value))
            {
                return;
            }

            OnPropertyChanged(nameof(MacroRecordButtonText));
            OnPropertyChanged(nameof(CanEditMacro));
            OnPropertyChanged(nameof(CanEditMacroStep));
            OnPropertyChanged(nameof(CanStartMacroRecording));
            OnPropertyChanged(nameof(CanStopMacroRecording));
            OnPropertyChanged(nameof(CanPlayMacro));
            OnPropertyChanged(nameof(CanStopMacro));
        }
    }

    public bool IsMacroCountdown
    {
        get => _isMacroCountdown;
        private set
        {
            if (!SetField(ref _isMacroCountdown, value))
            {
                return;
            }

            OnPropertyChanged(nameof(MacroRecordButtonText));
            OnPropertyChanged(nameof(CanEditMacro));
            OnPropertyChanged(nameof(CanEditMacroStep));
            OnPropertyChanged(nameof(CanStartMacroRecording));
            OnPropertyChanged(nameof(CanStopMacroRecording));
        }
    }

    public bool IsMacroPlaybackCountdown => _macroPlaybackCountdownCancellation is not null;

    private void SetPlaybackCountdown(CancellationTokenSource? countdown)
    {
        _macroPlaybackCountdownCancellation = countdown;
        _macroRuntime.SetPlaybackCountdown(countdown);
        OnPropertyChanged(nameof(IsMacroPlaybackCountdown));
        OnPropertyChanged(nameof(CanPlayMacro));
        OnPropertyChanged(nameof(CanStopMacro));
        OnPropertyChanged(nameof(CanStartMacroRecording));
    }

    public bool IsMacroPlaying
    {
        get => _isMacroPlaying;
        private set
        {
            if (!SetField(ref _isMacroPlaying, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanPlayMacro));
            OnPropertyChanged(nameof(CanStopMacro));
            OnPropertyChanged(nameof(CanPauseMacro));
            OnPropertyChanged(nameof(CanResumeMacro));
            OnPropertyChanged(nameof(CanStartMacroRecording));
        }
    }

    /// <summary>Playback finished with inputs still down, waiting for release.</summary>
    public bool IsMacroHolding
    {
        get => _isMacroHolding;
        private set
        {
            if (!SetField(ref _isMacroHolding, value))
            {
                return;
            }

            OnPropertyChanged(nameof(CanPauseMacro));
            OnPropertyChanged(nameof(CanResumeMacro));
        }
    }

    public bool IsMacroPaused
    {
        get => _isMacroPaused;
        private set
        {
            if (!SetField(ref _isMacroPaused, value))
            {
                return;
            }

            OnPropertyChanged(nameof(MacroPauseButtonText));
            OnPropertyChanged(nameof(CanPauseMacro));
            OnPropertyChanged(nameof(CanResumeMacro));
        }
    }

    public bool CanPlayMacro =>
        EditableMacro is not null && CanManageMacros && !IsMacroRecording && !IsMacroCountdown &&
        !IsMacroPlaying && !IsMacroPlaybackCountdown &&
        EditableMacro.Definition.Steps.Count > 0;

    public bool CanStopMacro => IsMacroPlaying || IsMacroPlaybackCountdown;

    public bool CanPauseMacro => IsMacroPlaying && !IsMacroPaused && !IsMacroHolding;

    public bool CanResumeMacro => IsMacroPlaying && IsMacroPaused && !IsMacroHolding;

    internal void InitializeMacroRuntime()
    {
        if (!_recordingStopSubscribed)
        {
            _macroRuntime.RecordingStopRequested += OnMacroRecordingStopRequested;
            _macroRuntime.PlaybackStartRequested += OnMacroPlaybackStartRequested;
            _macroRuntime.PlaybackStarted += OnMacroPlaybackStarted;
            _macroRuntime.PlaybackStateChanged += OnMacroPlaybackStateChanged;
            _macroRuntime.Activity += () => PointerActivity?.Invoke();
            _macroRuntime.WirelessConnectionChanged += () => WirelessConnectionChanged?.Invoke();
            _recordingStopSubscribed = true;
        }

        RefreshMacroState();
    }

    internal void Dispose()
    {
        CancelMacroPlaybackCountdown();
        if (_elevatedInputSink is not null)
            _elevatedInputSink.AvailabilityChanged -= OnElevatedInputAvailabilityChanged;
        _macroRuntime.DeviceMacroResolver = null;
        _macroRuntime.Dispose();
    }

    internal async ValueTask DisposeAsync()
    {
        Dispose();
        await _macroRuntime.DisposeAsync();
    }

    internal void SetMacroDispatcher(DispatcherQueue dispatcherQueue) =>
        _macroDispatcherQueue = dispatcherQueue;

    internal void SetProfileSwitchHandler(Func<ProfileSwitchRequest, CancellationToken, Task> handler) =>
        _macroRuntime.ProfileSwitchHandler = (request, token) =>
        {
            async Task SwitchAsync()
            {
                token.ThrowIfCancellationRequested();
                if (request.Kind == ProfileSwitchKind.Specific)
                {
                    var name = request.TargetName ?? string.Empty;
                    if (_getDocument?.Invoke()?.Profiles.ContainsKey(name) != true)
                        throw new InvalidOperationException(
                            AppStrings.FormatText("RazerMappingSoftwareProfileMissing", name));
                }
                await handler(request, token);
            }

            if (_macroDispatcherQueue is not { HasThreadAccess: false } dispatcher)
                return SwitchAsync();
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!dispatcher.TryEnqueue(async () =>
                {
                    try { await SwitchAsync(); completion.TrySetResult(); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    { completion.TrySetCanceled(token); }
                    catch (Exception exception) { completion.TrySetException(exception); }
                }))
                completion.TrySetException(new InvalidOperationException(AppStrings.Text("MacroLibraryBusy")));
            return completion.Task;
        };

    internal void SetUnhandledRazerKeyHandler(Action<MacroInput, bool>? handler) =>
        _macroRuntime.UnhandledRazerKeyHandler = handler;

    internal void SetDeviceIoPaused(bool paused) =>
        _macroRuntime.SetDeviceIoPaused(paused);

    internal void SetMousePrivateInputHandler(Func<MacroInput, bool, bool> handler) =>
        _macroRuntime.MousePrivateInputHandler = handler;

    internal void SetMouseHostInputOwner(Func<MacroInput, bool> isOwned) =>
        _macroRuntime.IsMouseHostInputOwned = isOwned;

    internal void SetDeviceMacroResolver(
        Func<MacroInput, IReadOnlyList<MacroDefinition>?>? resolver) =>
        _macroRuntime.DeviceMacroResolver = resolver;

    internal Task<Task?> GetPrivateKeyReaderCompletionAsync(
        ushort productId, string instanceId, CancellationToken cancellationToken) =>
        _macroRuntime.GetPrivateKeyReaderCompletionAsync(productId, instanceId, cancellationToken);

    internal bool TryHandleDeviceMacroInput(MacroInput input, bool isDown, bool hyperShiftLayer) =>
        _macroRuntime.HandleDeviceInput(input, isDown, hyperShiftLayer);

    internal void SetProfileTransitionActive(bool active)
    {
        _profileTransitionActive = active;
        if (active)
        {
            StopMacroPlaybackForProfileSwitch();
            _macroRuntime.SetPlaybackShortcuts(null, null);
            _macroRuntime.UpdateMacros([]);
        }
        else RefreshMacroRuntime();
    }

    /// <summary>
    /// Raised whenever the macro list or a trigger changes. The device workspace
    /// listens so a mouse can enter or leave driver mode with its bindings.
    /// </summary>
    internal event Action? MacrosChanged;

    /// <summary>
    /// Raised when the pointer moves after a pause; the device workspace uses it
    /// to re-arm driver mode as soon as a sleeping mouse wakes.
    /// </summary>
    internal event Action? PointerActivity;
    internal event Action? WirelessConnectionChanged;

    internal void SetMacroOwnWindowForegroundPredicate(Func<bool>? predicate) =>
        _macroRuntime.SetOwnWindowForegroundPredicate(predicate);

    internal void SetHyperShiftHeld(bool held) => _macroRuntime.SetHyperShiftHeld(held);

    internal void HandleDeviceMappingInput(MacroInput input, bool isDown, bool hyperShiftLayer) =>
        _macroRuntime.HandleDeviceInput(input, isDown, hyperShiftLayer);

    public Task CreateMacroAsync(CancellationToken cancellationToken = default) =>
        RunMacroOperationAsync(() => CreateMacroCoreAsync(cancellationToken));

    private async Task CreateMacroCoreAsync(CancellationToken cancellationToken)
    {
        CancelMacroStepCapture();
        var profile = _getActiveProfile();
        if (profile.Macros.Count >= 64)
        {
            StatusText = AppStrings.Text("MacroCountLimit");
            return;
        }

        var macro = new MacroDefinition
        {
            Id = Guid.NewGuid().ToString("N"),
            Name = AppStrings.FormatText("MacroDefaultName", Items.Count + 1),
            Enabled = true,
            Steps = [],
        };
        profile.Macros.Add(macro);
        if (!await TrySaveMacroProfileAsync(cancellationToken))
        {
            RemoveNewMacro(profile, macro.Id);
            return;
        }

        var row = CreateMacroRow(macro);
        Items.Add(row);
        OnPropertyChanged(nameof(MacroListEmptyVisibility));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        SelectedMacro = row;
        PublishMacroChanges();
        StatusText = AppStrings.Text("MacroCreated");
    }

    public Task CopySelectedMacroAsync(CancellationToken cancellationToken = default) =>
        RunMacroOperationAsync(() => CopySelectedMacroCoreAsync(cancellationToken));

    private async Task CopySelectedMacroCoreAsync(CancellationToken cancellationToken)
    {
        if (SelectedMacro is not { } selected)
        {
            return;
        }

        if (_getActiveProfile().Macros.Count >= 64)
        {
            StatusText = AppStrings.Text("MacroCountLimit");
            return;
        }

        MacroDefinition copy;
        try
        {
            copy = MacroDocumentService.Clone(selected.Definition);
        }
        catch (Exception exception) when (exception is JsonException or InvalidDataException)
        {
            StatusText = AppStrings.FormatText("MacroCopyFailed", exception.Message);
            return;
        }

        copy.Id = Guid.NewGuid().ToString("N");
        copy.Name = CopyName(selected.Definition.Name);
        copy.Trigger = null;
        copy.AdditionalTriggers.Clear();
        copy.SoftwareBinding = null;
        if (!ValidateMacroTree(copy))
        {
            StatusText = AppStrings.Text("MacroStepIncomplete");
            return;
        }

        copy.ApplySafeDefaults();
        if (!ValidateMacroReferences(copy))
        {
            StatusText = AppStrings.Text("MacroReferenceInvalid");
            return;
        }

        var profile = _getActiveProfile();
        profile.Macros.Add(copy);
        if (!await TrySaveMacroProfileAsync(cancellationToken))
        {
            RemoveNewMacro(profile, copy.Id);
            return;
        }

        var row = CreateMacroRow(copy);
        Items.Add(row);
        OnPropertyChanged(nameof(MacroListEmptyVisibility));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        SelectedMacro = row;
        PublishMacroChanges();
        StatusText = AppStrings.Text("MacroCopied");
    }

    public Task DeleteSelectedMacroAsync(CancellationToken cancellationToken = default) =>
        SelectedMacro is { } selected ? DeleteMacroAsync(selected.Id, cancellationToken) : Task.CompletedTask;

    public Task DeleteMacroAsync(string macroId, CancellationToken cancellationToken = default) =>
        RunMacroOperationAsync(() => DeleteMacroCoreAsync(macroId, cancellationToken));

    private async Task DeleteMacroCoreAsync(string macroId, CancellationToken cancellationToken)
    {
        if (Items.FirstOrDefault(row => row.Id == macroId) is not { } selected)
        {
            return;
        }

        if (IsMacroRecording && !await StopMacroRecordingAsync(cancellationToken))
        {
            return;
        }

        CancelMacroCountdown();
        CancelMacroStepCapture();
        StopMacroPlayback();
        var profile = _getActiveProfile();
        var index = profile.Macros.IndexOf(selected.Definition);
        if (index < 0)
        {
            return;
        }

        // The macro is shared, so deleting it affects every profile. Another
        // profile's device key cannot be restored from here, so it has to be
        // unbound there first.
        var document = _getDocument?.Invoke();
        if (document is not null &&
            MacroLibrary.ProfilesBinding(
                document,
                selected.Id,
                document.ActiveProfileName) is { Count: > 0 } otherProfiles)
        {
            StatusText = AppStrings.FormatText(
                "MacroDeleteInUseElsewhere",
                string.Join(", ", otherProfiles));
            return;
        }

        var wasDirty = _dirtyMacroIds.Contains(selected.Id);
        StatusText = AppStrings.FormatText("MacroDeleting", selected.Name);
        _diagnosticLog.TryWrite("macro", $"delete started id={selected.Id}");
        var (transactional, direct) = DeleteBindings(selected.Definition);
        await using var restoration = await BeginBindingRestoreAsync(transactional, cancellationToken)
            .ConfigureAwait(true);
        if (transactional.Count > 0 && restoration is null)
        {
            StatusText = AppStrings.Text("MacroTriggerRestoreFailed");
            return;
        }
        foreach (var binding in direct)
        {
            if (await RestoreSoftwareBindingAsync(binding, cancellationToken)) continue;
            StatusText = AppStrings.Text("MacroTriggerRestoreFailed");
            return;
        }

        if (!ReferenceEquals(profile, _getActiveProfile()) || !Items.Contains(selected))
        {
            StatusText = AppStrings.Text("MacroSaveFailed");
            return;
        }

        var memberships = (document?.Profiles.Values.AsEnumerable() ?? [profile])
            .Append(profile).Distinct()
            .Select(item => (Profile: item, Index: item.Macros.FindIndex(macro => macro.Id == selected.Id)))
            .Where(item => item.Index >= 0)
            .Select(item => (item.Profile, item.Index, Macro: item.Profile.Macros[item.Index])).ToArray();
        var libraryIndex = document?.MacroLibrary.FindIndex(macro => macro.Id == selected.Id) ?? -1;
        var libraryMacro = libraryIndex < 0 ? null : document!.MacroLibrary[libraryIndex];
        if (document is not null)
        {
            MacroLibrary.Remove(document, selected.Id);
        }
        else
        {
            profile.Macros.RemoveAt(index);
        }

        Items.Remove(selected);
        _dirtyMacroIds.Remove(selected.Id);
        OnPropertyChanged(nameof(MacroListEmptyVisibility));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        var wasSelected = ReferenceEquals(SelectedMacro, selected);
        if (wasSelected) SelectedMacro = Items.FirstOrDefault();
        if (!await TrySaveMacroProfileAsync(cancellationToken))
        {
            foreach (var membership in memberships)
            {
                membership.Profile.Macros.RemoveAll(macro => macro.Id == selected.Id);
                membership.Profile.Macros.Insert(
                    Math.Min(membership.Index, membership.Profile.Macros.Count), membership.Macro);
            }
            if (document is not null && libraryMacro is not null)
            {
                document.MacroLibrary.RemoveAll(macro => macro.Id == selected.Id);
                document.MacroLibrary.Insert(Math.Min(libraryIndex, document.MacroLibrary.Count), libraryMacro);
            }
            Items.Insert(Math.Min(index, Items.Count), selected);
            OnPropertyChanged(nameof(MacroListEmptyVisibility));
            OnPropertyChanged(nameof(MacroReferenceCandidates));
            RestoreMacroDirtyState(selected.Id, wasDirty);
            if (wasSelected) SelectedMacro = selected;
            return;
        }

        restoration?.Commit();
        _macroDrafts.Remove(selected.Id);
        _dirtyMacroDraftIds.Remove(selected.Id);
        NotifyMacroDirtyChanged();
        PublishMacroChanges();
        _diagnosticLog.TryWrite("macro", $"delete completed id={selected.Id}");
        StatusText = AppStrings.Text("MacroDeleted");
    }

    private string CopyName(string name)
    {
        var baseName = string.IsNullOrWhiteSpace(name)
            ? AppStrings.FormatText("MacroDefaultName", Items.Count + 1)
            : name.Trim();
        var suffix = AppStrings.Text("MacroCopySuffix");
        var maxBaseLength = Math.Max(1, MacroDefinition.MaxNameLength - suffix.Length);
        if (baseName.Length > maxBaseLength)
        {
            baseName = baseName[..maxBaseLength];
        }

        return $"{baseName}{suffix}";
    }

    internal bool TryApplyMousePath(MacroDefinition owner, MacroStepRowViewModel row, IReadOnlyList<MacroMousePoint> points)
    {
        if (!CanEditMacro || !Steps.Contains(row) ||
            !MacroStepTree.TryApplyMousePath(owner, EditableMacro?.Definition, row.Step, points)) return false;
        row.Refresh();
        OnMacroStepChanged(owner, row.Step);
        return true;
    }

    private void OnMacroStepChanged(MacroDefinition owner, MacroStep step)
    {
        if (!_macroDrafts.TryGetValue(owner.Id, out var draft) || !ReferenceEquals(draft.Row.Definition, owner) ||
            !MacroStepTree.Enumerate(owner.Steps).Contains(step)) return;
        MarkMacroDirty(draft.Row);
        RefreshMacroPreview(step);
        OnPropertyChanged(nameof(MacroTotalDurationText));
        OnPropertyChanged(nameof(MacroHoldHintVisibility));
    }

    private void OnMacroRowDefinitionChanged(MacroRowViewModel row)
    {
        MarkMacroDirty(row);
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        if (row.Id == SelectedMacro?.Id)
        {
            OnPropertyChanged(nameof(MacroTotalDurationText));
            OnPropertyChanged(nameof(CanPlayMacro));
            SyncExecutionModeFromSelection();
        }
    }

    private void SetMacroRuntimeError(string message)
    {
        _diagnosticLog.TryWrite("macro", $"runtime error: {message}");
        if (_macroDispatcherQueue is { HasThreadAccess: false } dispatcher)
        {
            dispatcher.TryEnqueue(() =>
                StatusText = AppStrings.FormatText("MacroRuntimeError", message));
            return;
        }

        StatusText = AppStrings.FormatText("MacroRuntimeError", message);
    }

    private MacroRowViewModel CreateMacroRow(MacroDefinition macro)
    {
        var row = new MacroRowViewModel(macro);
        // Two-way binding changes the row before the toggle handler saves it.
        // Remember whether this edit was the one that made the row dirty.
        var wasDirty = false;
        row.DefinitionChanged += (_, _) =>
        {
            wasDirty = _dirtyMacroIds.Contains(row.Id);
            OnMacroRowDefinitionChanged(row);
        };
        row.EnabledChanged += (_, _) => _pendingEnableToggle = (row, wasDirty);
        return row;
    }

    // Publish library and binding edits only after the profile save has committed.
    private void PublishMacroChanges()
    {
        RefreshMacroRuntime();
        NotifyTriggerChanged();
    }

    private void RefreshMacroRuntime()
    {
        if (_profileTransitionActive) return;
        var profile = _getActiveProfile();
        _macroRuntime.SetPlaybackShortcuts(
            profile.Shortcuts.MacroPlaybackStart,
            profile.Shortcuts.MacroPlaybackStop);
        // The input hook holds these objects until the next update. Never expose a
        // live toggle or an in-progress clear/rebind to it while a save is pending.
        _macroRuntime.UpdateMacros(profile.Macros.Concat(SystemShortcuts).Select(macro =>
        {
            var runtime = OpenSynapse.Windows.Macros.RazerKeypadMacroMigration.ForRuntime(macro);
            return ReferenceEquals(runtime, macro) ? MacroDocumentService.Clone(macro) : runtime;
        }));
        OnPropertyChanged(nameof(CanPlayMacro));
        OnPropertyChanged(nameof(MacroPlaybackShortcutText));
        MacrosChanged?.Invoke();
    }

    private void RefreshMacroSteps(
        int? selectedIndex = null,
        MacroStep? selectStep = null)
    {
        var oldStep = selectStep ?? SelectedStep?.Step;
        var oldIndex = selectedIndex ?? SelectedStep?.Index ?? 0;
        Steps.Clear();
        if (EditableMacro is not { } selected)
        {
            SelectedStep = null;
            RefreshMacroPreview();
            return;
        }

        selected.Refresh();
        var index = 0;
        AppendMacroStepRows(selected.Definition.Steps, parentLoop: null, depth: 0, ref index);

        var target = oldStep is null
            ? null
            : Steps.FirstOrDefault(row => ReferenceEquals(row.Step, oldStep));
        target ??= Steps.ElementAtOrDefault(
            Math.Clamp(oldIndex, 0, Math.Max(0, Steps.Count - 1)));
        SelectedStep = target;
        RefreshMacroPreview();
        OnPropertyChanged(nameof(MacroEmptyStepsVisibility));
        OnPropertyChanged(nameof(MacroHoldHintVisibility));
        OnPropertyChanged(nameof(MacroTotalDurationText));
        OnPropertyChanged(nameof(CanPlayMacro));
    }

    private void AppendMacroStepRows(
        IList<MacroStep> steps,
        MacroStep? parentLoop,
        int depth,
        ref int index)
    {
        foreach (var step in steps)
        {
            var owner = EditableMacro!.Definition;
            var row = new MacroStepRowViewModel(
                step,
                steps,
                parentLoop,
                depth,
                () => OnMacroStepChanged(owner, step),
                FindMacroName);
            row.SetIndex(index++);
            Steps.Add(row);
            if (step.Kind == MacroStepKind.Loop)
            {
                AppendMacroStepRows(step.Children, step, depth + 1, ref index);
            }
        }
    }

    private string? FindMacroName(string macroId) =>
        Items.FirstOrDefault(macro =>
            StringComparer.Ordinal.Equals(macro.Id, macroId))?.Name;

    private void NotifySelectedMacroChanged()
    {
        SyncExecutionModeFromSelection();
        OnPropertyChanged(nameof(MacroEditorVisibility));
        OnPropertyChanged(nameof(CanEditMacro));
        OnPropertyChanged(nameof(CanEditMacroStep));
        OnPropertyChanged(nameof(MacroNoSelectionVisibility));
        OnPropertyChanged(nameof(MacroEmptyStepsVisibility));
        OnPropertyChanged(nameof(MacroHoldHintVisibility));
        OnPropertyChanged(nameof(MacroTotalDurationText));
        OnPropertyChanged(nameof(MacroReferenceCandidates));
        OnPropertyChanged(nameof(CanStartMacroRecording));
        OnPropertyChanged(nameof(CanPlayMacro));
    }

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
