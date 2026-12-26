namespace OpenSynapse.Windows.Input;

/// <summary>
/// Last input that was not injected by a SendInput or driver replay. The device
/// power policy uses it to suspend polling only when the user is actually away.
/// </summary>
internal static class PhysicalInputTracker
{
    private const long ResumeIdleMilliseconds = 30_000;
    private static long _lastPhysicalTick = Environment.TickCount64;
    private static long _lastKeyboardTick = Environment.TickCount64;
    private static long _lastMouseTick = Environment.TickCount64;
    private static int _activeHooks;

    internal static bool IsTracking => Volatile.Read(ref _activeHooks) > 0;
    internal static bool KeyboardBusy => IsTracking && Environment.TickCount64 - Volatile.Read(ref _lastKeyboardTick) < 500 ||
        MacroInputHook.AnyKeyboardKeyDown();
    internal static event Action? ActivityResumed;

    // RawInputRouter filters out motionless mouse reports. Generic HID reports
    // include device status traffic and must never keep the PC active.
    internal static bool IsPhysicalActivity(in RawInputFrame frame) =>
        !frame.IsHid && !string.IsNullOrEmpty(frame.DevicePath) &&
        frame.ExtraInformation != RazerFilterMacroInputSink.MouseInjectionTag &&
        frame.ExtraInformation != unchecked((uint)WindowsMacroInputSink.InjectionTag);

    internal static TimeSpan IdleFor
    {
        get
        {
            var now = Environment.TickCount64;
            var last = Volatile.Read(ref _lastPhysicalTick);
            return TimeSpan.FromMilliseconds(Math.Max(0, now - last));
        }
    }

    internal static void NoteKeyboard() => NoteKeyboard(Environment.TickCount64);

    internal static void NoteMouse() => NoteMouse(Environment.TickCount64);

    internal static void NoteKeyboard(long now) => Note(ref _lastKeyboardTick, now);

    internal static void NoteMouse(long now) => Note(ref _lastMouseTick, now);

    /// <summary>
    /// Marks a real user-driven transition such as session unlock or display
    /// wake without firing the device-wake event. Otherwise the first watch pass
    /// after the screen comes back can see the pre-sleep idle timestamp and pause
    /// device I/O again immediately.
    /// </summary>
    internal static void NoteSystemActivity()
    {
        var now = Environment.TickCount64;
        Volatile.Write(ref _lastPhysicalTick, now);
        Interlocked.Exchange(ref _lastKeyboardTick, now);
        Interlocked.Exchange(ref _lastMouseTick, now);
    }

    private static void Note(ref long lastDeviceTick, long now)
    {
        Volatile.Write(ref _lastPhysicalTick, now);
        if (now - Interlocked.Exchange(ref lastDeviceTick, now) < ResumeIdleMilliseconds) return;
        try
        {
            ActivityResumed?.Invoke();
        }
        catch
        {
            // Hook callbacks must never fail because a wake subscriber did.
        }
    }

    internal static void Enter() => Enter(Environment.TickCount64);

    internal static void Enter(long now)
    {
        Interlocked.Increment(ref _activeHooks);
        Volatile.Write(ref _lastPhysicalTick, now);
        Interlocked.Exchange(ref _lastKeyboardTick, now);
        Interlocked.Exchange(ref _lastMouseTick, now);
    }

    internal static void Exit() => Interlocked.Decrement(ref _activeHooks);
}
