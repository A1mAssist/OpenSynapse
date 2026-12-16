using System.ComponentModel;
using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Input;

[Flags]
internal enum MacroLowLevelHooks
{
    None = 0,
    Keyboard = 1,
    Mouse = 2,
}

public sealed partial class MacroInputHook
{
    private const uint WmUpdateHooks = 0x8001;
    private const uint WmPointerActivity = 0x8002;
    private readonly Func<int, nint> _installLowLevelHook;
    private readonly Action<nint> _removeLowLevelHook;
    private readonly object _demandGate = new();
    private IDisposable? _pointerActivitySubscription;
    private int _requestedHooks = (int)(MacroLowLevelHooks.Keyboard | MacroLowLevelHooks.Mouse);
    private TaskCompletionSource? _hookUpdateCompletion;
    private Task _hookUpdateTask = Task.CompletedTask;

    internal Action<string>? Failure { get; set; }

    internal void SetLowLevelHooks(MacroLowLevelHooks hooks)
    {
        if (Interlocked.Exchange(ref _requestedHooks, (int)hooks) != (int)hooks)
        {
            RequestHookUpdate();
            return;
        }
        lock (_demandGate)
        {
            if (_hookUpdateTask.IsFaulted || _hookUpdateTask.IsCanceled) RequestHookUpdate();
        }
    }

    private void RequestHookUpdate()
    {
        lock (_demandGate)
        {
            if (!_started || _disposed || _hookUpdateCompletion is not null) return;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _hookUpdateTask = completion.Task;
            _hookUpdateCompletion = completion;
            if (!PostThreadMessage(_threadId, WmUpdateHooks, 0, 0))
            {
                _hookUpdateCompletion = null;
                var error = new Win32Exception(Marshal.GetLastWin32Error(), "Could not update macro input hooks.");
                completion.TrySetException(error);
                throw error;
            }
        }
    }

    internal async Task WaitForLowLevelHooksAsync(CancellationToken cancellationToken = default)
    {
        while (true)
        {
            Task pending;
            lock (_demandGate) pending = _hookUpdateTask;
            if (_thread == Thread.CurrentThread) ApplyPendingHookUpdate();
            await pending.WaitAsync(TimeSpan.FromMilliseconds(HookStartTimeoutMilliseconds), cancellationToken)
                .ConfigureAwait(false);
            lock (_demandGate)
            {
                if (ReferenceEquals(pending, _hookUpdateTask)) return;
            }
        }
    }

    private void ApplyPendingHookUpdate()
    {
        TaskCompletionSource? completion;
        lock (_demandGate)
        {
            completion = _hookUpdateCompletion;
            _hookUpdateCompletion = null;
        }
        if (completion is null) return;
        try
        {
            ApplyLowLevelHookDemand();
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            ReportHookFailure(exception.Message);
            completion.TrySetException(exception);
        }
    }

    // The message loop is the sole owner of installation and ordinary removal.
    internal void ApplyLowLevelHookDemand()
    {
        if (_disposed) { UnhookBoth(); return; }
        var hooks = (MacroLowLevelHooks)Volatile.Read(ref _requestedHooks);
        if (_captureMouseMoves) hooks |= MacroLowLevelHooks.Mouse;
        if ((hooks & MacroLowLevelHooks.Mouse) == 0)
        {
            StopMouseMoveTimer();
            _hasPendingMouseMove = false;
            var mouse = Interlocked.Exchange(ref _mouseHook, 0);
            if (mouse != 0) _removeLowLevelHook(mouse);
        }
        if ((hooks & MacroLowLevelHooks.Keyboard) == 0)
        {
            var keyboard = Interlocked.Exchange(ref _keyboardHook, 0);
            if (keyboard != 0) _removeLowLevelHook(keyboard);
        }
        if ((hooks & MacroLowLevelHooks.Keyboard) != 0 && _keyboardHook == 0)
            _keyboardHook = _installLowLevelHook(WhKeyboardLl);
        if ((hooks & MacroLowLevelHooks.Mouse) != 0 && _mouseHook == 0)
            _mouseHook = _installLowLevelHook(WhMouseLl);
    }

    private nint InstallLowLevelHook(int kind)
    {
        if (kind == WhKeyboardLl) _modifierBits = ReadModifierBits();
        var handle = SetWindowsHookEx(kind, kind == WhKeyboardLl ? (Delegate)_keyboardProc : _mouseProc,
            GetModuleHandle(null), 0);
        if (handle == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error(),
                $"Could not install the {(kind == WhKeyboardLl ? "keyboard" : "mouse")} macro hook.");
        return handle;
    }

    private void ReportHookFailure(string message)
    {
        Failure?.Invoke(message);
        _ = Task.Run(() => Trace(message));
    }

    private void HandleRawActivity(RawInputFrame frame)
    {
        if (PhysicalInputTracker.IsPhysicalActivity(frame))
        {
            if (frame.IsMouse)
            {
                PhysicalInputTracker.NoteMouse();
                if (frame.DeltaX != 0 || frame.DeltaY != 0) QueuePointerActivity();
            }
            else
            {
                PhysicalInputTracker.NoteKeyboard();
            }
        }
    }

    private void QueuePointerActivity()
    {
        if (!_started || _disposed || !TryTakePointerActivity(Environment.TickCount64)) return;
        _ = PostThreadMessage(_threadId, WmPointerActivity, 0, 0);
    }

    internal bool TryTakePointerActivity(long now)
    {
        var previous = Interlocked.Read(ref _lastActivityTimestamp);
        return now - previous >= ActivityThrottleMilliseconds &&
            Interlocked.CompareExchange(ref _lastActivityTimestamp, now, previous) == previous;
    }
}
