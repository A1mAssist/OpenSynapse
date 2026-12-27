using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace OpenSynapse.Windows.Protocols;

/// <summary>One-shot HID timing without changing Windows' system timer resolution.</summary>
internal sealed class HighResolutionTimer : WaitHandle
{
    private const uint CreateHighResolution = 0x00000002;
    private const uint TimerModifyState = 0x00000002;
    private const uint Synchronize = 0x00100000;

    internal HighResolutionTimer() => SafeWaitHandle = Create();

    private static SafeWaitHandle Create() => CreateWaitableTimerEx(
        IntPtr.Zero, null, CreateHighResolution, TimerModifyState | Synchronize);

    private static bool Arm(SafeWaitHandle timer, TimeSpan delay)
    {
        var dueTime = -delay.Ticks;
        return !timer.IsInvalid && SetWaitableTimer(timer, ref dueTime, 0, IntPtr.Zero, IntPtr.Zero, false);
    }

    internal static void Sleep(TimeSpan delay)
    {
        using var timer = Create();
        if (!Arm(timer, delay) || WaitForSingleObject(timer, uint.MaxValue) != 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    // Only one waiter per timer. An unsupported timer falls back to the queue's normal wait.
    internal async ValueTask<bool> TryDelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        if (!Arm(SafeWaitHandle, delay)) return false;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var wait = ThreadPool.RegisterWaitForSingleObject(this,
            static (state, _) => ((TaskCompletionSource)state!).TrySetResult(), completion,
            Timeout.InfiniteTimeSpan, executeOnlyOnce: true);
        try
        {
            await completion.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        finally { wait.Unregister(null); }
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeWaitHandle CreateWaitableTimerEx(
        IntPtr timerAttributes, string? timerName, uint flags, uint desiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long dueTime, int period,
        IntPtr completionRoutine, IntPtr completionArgument, [MarshalAs(UnmanagedType.Bool)] bool resume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint milliseconds);
}
