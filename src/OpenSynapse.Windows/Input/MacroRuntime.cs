using System.Diagnostics;
using OpenSynapse.Core.Macros;

namespace OpenSynapse.Windows.Input;

internal sealed partial class MacroRuntime : IDisposable
{
    private const int DefaultStopPlaybackVirtualKey = 0x79;
    private const int HoldReleaseCheckMilliseconds = 100;
    internal int KeyboardRepeatDelayMilliseconds { get; set; }
    internal int KeyboardRepeatIntervalMilliseconds { get; set; }
    private readonly object _gate = new();
    private readonly IMacroInputSink _sink;
    private readonly bool _installInputHooks;
    private readonly Func<bool>? _suspendRazerReaders;
    private readonly Action<string>? _log;
    private readonly Func<MacroInput, bool> _isPhysicallyDown;
    private readonly Dictionary<InputKey, SuppressedInput> _suppressedInputs = [];
    private readonly HashSet<int> _physicalModifierKeys = [];
    private readonly Dictionary<string, int> _sequencePositions = new(StringComparer.Ordinal);
    private IReadOnlyList<MacroDefinition> _macros = [];
    private IReadOnlyDictionary<string, MacroDefinition> _macroMap =
        new Dictionary<string, MacroDefinition>(StringComparer.Ordinal);
    private MacroInputHook? _hook;
    private MacroRecordingSession? _recording;
    private MacroRecordingOptions _recordingOptions = new();
    private MacroInput? _recordingStopInput;
    private TaskCompletionSource<MacroTrigger?>? _triggerCapture;
    private TaskCompletionSource<MacroInput?>? _stepCapture;
    private MacroInput? _suppressedCapture;
    private bool _triggerCaptureAllowsModifiers;
    private bool _triggerCaptureAllowsNagaSideButton;
    private bool _triggerCaptureAllowsDeviceButton;
    private Func<bool>? _isOwnWindowForeground;
    private PlaybackSession? _playback;
    private Task _playbackCompletion = Task.CompletedTask;
    private readonly SemaphoreSlim _outputGate = new(1, 1);
    private readonly Dictionary<InputKey, HashSet<object>> _outputOwners = [];
    private readonly Dictionary<InputKey, MacroInput> _pendingOutputReleases = [];
    private volatile bool _hasPendingOutputReleases;
    private TaskCompletionSource? _resumePlayback;
    private bool _isPlaying;
    private bool _isPaused;
    private bool _isHolding;
    private int _deviceIoPaused;
    private IReadOnlyList<MacroInput>? _heldInputs;
    private string? _activePlaybackMacroId;
    private bool _disposed;
    private bool _recordingPending;
    private CancellationTokenSource? _playbackCountdown;
    private MacroInput? _playbackStartShortcut;
    private MacroInput _playbackStopShortcut = CreateDefaultStopShortcut();
    private bool _playbackStartHotkeyHeld;
    private bool _playbackStopHotkeyHeld;
    private bool _hyperShiftHeld;
    private bool _activePlaybackUsesDeviceLayer;

    internal MacroRuntime(
        Func<MacroInput, bool>? isPhysicallyDown = null,
        IMacroInputSink? sink = null, bool installInputHooks = true,
        Action<string>? log = null,
        Func<bool>? suspendRazerReaders = null)
    {
        _isPhysicallyDown = isPhysicallyDown ?? MacroInputHook.IsPhysicallyDown;
        _sink = sink ?? new WindowsMacroInputSink();
        _installInputHooks = installInputHooks;
        _log = log;
        _suspendRazerReaders = suspendRazerReaders;
        KeyboardRepeatDelayMilliseconds = ReadKeyboardRepeatDelayMilliseconds();
        KeyboardRepeatIntervalMilliseconds = ReadKeyboardRepeatIntervalMilliseconds();
    }

    public event Action<string>? Error;

    public event Action? RecordingStopRequested;

    public event Action? PlaybackStartRequested;

    /// <summary>
    /// Raised for a private key no macro claimed. The app uses it to keep the
    /// firmware's default action alive after the device enters driver mode.
    /// </summary>
    private Action<MacroInput, bool>? _unhandledRazerKeyHandler;
    internal Action<MacroInput, bool>? UnhandledRazerKeyHandler
    {
        get => _unhandledRazerKeyHandler;
        set
        {
            MacroInputHook? detached = null;
            lock (_gate)
            {
                if (_disposed) return;
                _unhandledRazerKeyHandler = value;
                if (CanDetachHookLocked()) detached = DetachHookLocked();
                else EnsureHookLocked();
            }
            DisposeHook(detached);
        }
    }
    private readonly Dictionary<InputKey, bool> _pendingProfileKeys = [];

    public event Action<MacroDefinition, MacroTriggerMode?, MacroPlaybackMode>? PlaybackStarted;

    public event Action? PlaybackStateChanged;

    internal Func<MacroInput, bool, bool>? MousePrivateInputHandler { get; set; }
    internal Func<MacroInput, bool>? IsMouseHostInputOwned { get; set; }
    internal Func<MacroInput, IReadOnlyList<MacroDefinition>?>? DeviceMacroResolver { get; set; }

    /// <summary>
    /// Consumes host-owned accessory buttons before normal macro triggers so
    /// short/long press arbitration owns the complete down/up/cancel sequence.
    /// Parameters: input, isDown, isCancellation.
    /// </summary>
    internal Func<MacroInput, bool, bool, bool>? AccessoryButtonInputHandler
    {
        get => _accessoryButtonInputHandler;
        set
        {
            MacroInputHook? detached = null;
            lock (_gate)
            {
                if (_disposed) return;
                _accessoryButtonInputHandler = value;
                if (CanDetachHookLocked()) detached = DetachHookLocked();
                else EnsureHookLocked();
            }
            DisposeHook(detached);
        }
    }
    private Func<MacroInput, bool, bool, bool>? _accessoryButtonInputHandler;

    /// <summary>
    /// Raised on the hook thread when the pointer moves after a pause. The app
    /// uses it to re-arm a mouse that slept through its driver-mode sync.
    /// </summary>
    internal event Action? Activity;
    internal event Action? WirelessConnectionChanged;

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _recording is not null;
            }
        }
    }

    public bool IsCapturing
    {
        get
        {
            lock (_gate)
            {
                return _triggerCapture is not null || _stepCapture is not null;
            }
        }
    }

    public bool IsPlaying
    {
        get
        {
            lock (_gate)
            {
                return _isPlaying;
            }
        }
    }

    public bool IsPaused
    {
        get
        {
            lock (_gate)
            {
                return _isPaused;
            }
        }
    }

    /// <summary>
    /// Playback finished but deliberately left inputs down. The next trigger
    /// release or <see cref="StopPlayback"/> releases them.
    /// </summary>
    public bool IsHolding
    {
        get
        {
            lock (_gate)
            {
                return _isHolding;
            }
        }
    }

    public void SetHyperShiftHeld(bool held)
    {
        if (held && Volatile.Read(ref _deviceIoPaused) != 0)
        {
            return;
        }
        var stopPlayback = false;
        lock (_gate)
        {
            if (_hyperShiftHeld == held)
            {
                return;
            }

            _hyperShiftHeld = held;
            if (_isPlaying &&
                !_activePlaybackUsesDeviceLayer &&
                _activePlaybackMacroId is { } activeId &&
                _macroMap.TryGetValue(activeId, out var active) &&
                active.AllTriggers.Any() &&
                !active.AllTriggers.Any(trigger => trigger.HyperShiftLayer == held))
            {
                stopPlayback = true;
            }
        }

        if (stopPlayback)
        {
            StopPlayback("layer-changed");
        }
    }

    public void SetOwnWindowForegroundPredicate(Func<bool>? predicate)
    {
        lock (_gate)
        {
            _isOwnWindowForeground = predicate;
        }
    }

    public void SetRecordingPending(bool pending)
    {
        lock (_gate)
        {
            _recordingPending = pending;
        }
        RefreshHookDemand();
    }

    internal void SetPlaybackCountdown(CancellationTokenSource? countdown)
    {
        lock (_gate) _playbackCountdown = countdown;
        RefreshHookDemand();
    }

    public void UpdateMacros(IEnumerable<MacroDefinition> macros)
    {
        ArgumentNullException.ThrowIfNull(macros);
        var snapshot = macros.Where(macro => macro is not null).ToArray();
        var map = new Dictionary<string, MacroDefinition>(StringComparer.Ordinal);
        foreach (var macro in snapshot)
        {
            map.TryAdd(macro.Id, macro);
        }

        MacroInputHook? hookToDispose = null;
        lock (_gate)
        {
            _macros = snapshot;
            _macroMap = map;
            _sequencePositions.Clear();
            if (CanDetachHookLocked())
            {
                hookToDispose = DetachHookLocked();
            }
            else
            {
                EnsureHookLocked();
                if (_hook is not null)
                {
                    _hook.CaptureMouseMoves =
                        _recording is not null &&
                        _recordingOptions.MouseTrackingMode != MacroMouseTrackingMode.None;
                }
            }
        }

        DisposeHook(hookToDispose);
    }

    public void StartRecording(MacroRecordingOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_recording is not null)
            {
                throw new InvalidOperationException("A macro recording is already running.");
            }

            // Claim the recording state before stopping playback. Playback
            // checks this flag under the same gate, so a trigger cannot slip
            // a new playback into the window between StopPlayback and setup.
            _recordingPending = true;
        }

        MacroRecordingSession? startedRecording = null;
        try
        {
            StopPlayback("recording");
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_recording is not null)
                {
                    throw new InvalidOperationException("A macro recording is already running.");
                }

                _recordingOptions = options.Clone();
                _recording = startedRecording = new MacroRecordingSession(_recordingOptions);
                _recordingPending = false;
                KeepSuppressedReleaseLocked(_recordingStopInput);
                _recordingStopInput = null;
                _triggerCapture?.TrySetResult(null);
                _triggerCapture = null;
                _stepCapture?.TrySetResult(null);
                _stepCapture = null;
                _pendingProfileKeys.Clear();
                KeepSuppressedReleaseLocked(_suppressedCapture);
                _suppressedCapture = null;
                if (!EnsureHookLocked())
                {
                    _recording = null;
                    throw new InvalidOperationException("The macro input hook could not be started.");
                }

                if (_hook is not null) _hook.CaptureMouseMoves =
                    _recordingOptions.MouseTrackingMode != MacroMouseTrackingMode.None;
            }
            WaitForHookReadyAsync().GetAwaiter().GetResult();
        }
        catch
        {
            lock (_gate)
            {
                _recordingPending = false;
                if (startedRecording is not null && ReferenceEquals(_recording, startedRecording))
                {
                    _recording = null;
                    if (_hook is not null) _hook.CaptureMouseMoves = false;
                }
            }
            RefreshHookDemand();
            throw;
        }
    }

    public IReadOnlyList<MacroStep> StopRecording()
    {
        IReadOnlyList<MacroStep> steps;
        MacroInputHook? hookToDispose = null;
        lock (_gate)
        {
            var recording = _recording;
            _recording = null;
            _recordingPending = false;
            if (_hook is not null)
            {
                _hook.CaptureMouseMoves = false;
            }
            if (CanDetachHookLocked())
            {
                hookToDispose = DetachHookLocked();
            }
            else
            {
                EnsureHookLocked();
            }
            steps = recording?.Snapshot() ?? [];
        }

        DisposeHook(hookToDispose);
        return steps;
    }

    public Task<MacroTrigger?> CaptureNextTriggerAsync(
        CancellationToken cancellationToken = default) =>
        CaptureNextTriggerAsync(
            allowModifierCombo: false,
            cancellationToken: cancellationToken);

    public Task<MacroTrigger?> CaptureNextTriggerAsync(
        bool allowModifierCombo,
        CancellationToken cancellationToken = default) =>
        CaptureNextTriggerAsync(
            allowModifierCombo,
            allowNagaSideButton: true,
            cancellationToken: cancellationToken);

    public async Task<MacroTrigger?> CaptureNextTriggerAsync(
        bool allowModifierCombo,
        bool allowNagaSideButton,
        bool allowDeviceButton = false,
        CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<MacroTrigger?> completion;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _triggerCapture?.TrySetResult(null);
            _stepCapture?.TrySetResult(null);
            _stepCapture = null;
            _triggerCaptureAllowsModifiers = allowModifierCombo;
            _triggerCaptureAllowsNagaSideButton = allowNagaSideButton;
            _triggerCaptureAllowsDeviceButton = allowDeviceButton;
            completion = new TaskCompletionSource<MacroTrigger?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _triggerCapture = completion;
            _pendingProfileKeys.Clear();
            KeepSuppressedReleaseLocked(_suppressedCapture);
            _suppressedCapture = null;
            if (!EnsureHookLocked())
            {
                _triggerCapture = null;
                completion.TrySetResult(null);
            }
        }

        MacroInputHook? hookToDispose = null;
        try
        {
            await WaitForHookReadyAsync(cancellationToken).ConfigureAwait(false);
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_triggerCapture, completion))
                {
                    _triggerCapture = null;
                    _triggerCaptureAllowsNagaSideButton = false;
                    _triggerCaptureAllowsDeviceButton = false;
                }
                if (CanDetachHookLocked())
                {
                    hookToDispose = DetachHookLocked();
                }
                else
                {
                    EnsureHookLocked();
                }
            }

            DisposeHook(hookToDispose);
        }
    }

    public async Task<MacroInput?> CaptureNextInputAsync(CancellationToken cancellationToken = default)
    {
        TaskCompletionSource<MacroInput?> completion;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _triggerCapture?.TrySetResult(null);
            _triggerCapture = null;
            _stepCapture?.TrySetResult(null);
            completion = new TaskCompletionSource<MacroInput?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _stepCapture = completion;
            _pendingProfileKeys.Clear();
            KeepSuppressedReleaseLocked(_suppressedCapture);
            _suppressedCapture = null;
            if (!EnsureHookLocked())
            {
                _stepCapture = null;
                completion.TrySetResult(null);
            }
        }

        MacroInputHook? hookToDispose = null;
        try
        {
            await WaitForHookReadyAsync(cancellationToken).ConfigureAwait(false);
            return await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                if (ReferenceEquals(_stepCapture, completion))
                {
                    _stepCapture = null;
                }
                if (CanDetachHookLocked())
                {
                    hookToDispose = DetachHookLocked();
                }
                else
                {
                    EnsureHookLocked();
                }
            }

            DisposeHook(hookToDispose);
        }
    }

    public void Dispose()
    {
        PlaybackSession? playback;
        MacroInputHook? hookToDispose;
        var heldInputs = 0;
        var pendingReleases = false;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _triggerCapture?.TrySetResult(null);
            _triggerCapture = null;
            _stepCapture?.TrySetResult(null);
            _stepCapture = null;
            _recording = null;
            _hyperShiftHeld = false;
            _isPaused = false;
            _isHolding = false;
            heldInputs = _heldInputs?.Count ?? 0;
            _heldInputs = null;
            pendingReleases = _hasPendingOutputReleases;
            _resumePlayback?.TrySetResult();
            _resumePlayback = null;
            playback = _playback;
            if (playback is not null) playback.StopReason ??= "disposed";
            _playback = null;
            hookToDispose = DetachHookLocked();
        }
        StopAllTurbo();
        _profileSwitchCancellation.Cancel();
        _profileSwitchCancellation.Dispose();
        try { playback?.Cancellation.Cancel(); } catch (ObjectDisposedException) { }
        DisposeHook(hookToDispose);
        if (heldInputs > 0 || pendingReleases)
        {
            // Shutdown is the one path where the playback task may never run
            // its own cleanup. Retry failed key-ups first, then drop whatever
            // the sink still holds.
            _log?.Invoke(
                $"release on dispose keys={heldInputs} pending={pendingReleases}");
            _ = Task.Run(async () =>
            {
                await FlushPendingOutputReleasesAsync().ConfigureAwait(false);
                if (heldInputs > 0)
                {
                    try
                    {
                        await _sink.ReleaseAllAsync().ConfigureAwait(false);
                    }
                    catch
                    {
                        // The process is exiting; nothing else can be done.
                    }
                }
            });
        }
    }

    private bool HasTrigger(IReadOnlyList<MacroDefinition> macros) =>
        macros.Any(macro =>
            macro.Enabled &&
            CanRunMacro(macro) &&
            macro.AllTriggers.Any(trigger => trigger.Input is not null));

    private static MacroInput CreateDefaultStopShortcut() => new()
    {
        Kind = MacroInputKind.Keyboard,
        VirtualKey = DefaultStopPlaybackVirtualKey,
        Extended = false,
    };
}
