namespace OpenSynapse.Windows.Input;

/// <summary>
/// Decides whether Razer device I/O should stay paused for an inactive desktop.
/// Pausing tears down the input hook, so the system idle timer cannot be trusted
/// to retain the pre-pause idle duration: Razer heartbeat traffic may have just
/// reset it. An idle pause therefore resumes only after newer system input.
/// </summary>
internal static class DeviceIoIdlePolicy
{
    internal const long SuspendMilliseconds = 120_000;

    internal static bool IsIdle(
        bool locked,
        bool tracking,
        long physicalIdleMilliseconds,
        long systemIdleMilliseconds) =>
        locked ||
        (tracking ? physicalIdleMilliseconds : systemIdleMilliseconds) >= SuspendMilliseconds;

    internal static bool IsIdleWhilePausedForIdle(
        bool locked,
        bool newInputSincePause,
        long systemIdleMilliseconds) =>
        locked ||
        !newInputSincePause ||
        systemIdleMilliseconds >= SuspendMilliseconds;
}
