namespace OpenSynapse.Windows.Input;

/// <summary>
/// Last input that was not injected by a SendInput or driver replay. The device
/// power policy uses it to suspend polling only when the user is actually away.
/// </summary>
internal static class PhysicalInputTracker
{
    private static long _lastPhysicalTick = Environment.TickCount64;
    private static int _activeHooks;

    internal static bool IsTracking => Volatile.Read(ref _activeHooks) > 0;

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

    internal static void Note()
    {
        Volatile.Write(ref _lastPhysicalTick, Environment.TickCount64);
    }

    internal static void Enter()
    {
        Interlocked.Increment(ref _activeHooks);
        Note();
    }

    internal static void Exit() => Interlocked.Decrement(ref _activeHooks);
}
