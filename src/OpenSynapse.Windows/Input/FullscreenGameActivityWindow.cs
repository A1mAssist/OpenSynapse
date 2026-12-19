namespace OpenSynapse.Windows.Input;

/// <summary>
/// Keeps a recently observed fullscreen game session protected from the idle
/// device-I/O pause. Some games consume input before the app's global hooks or
/// raw-input sink can see it; a missing input sample there is not evidence that
/// the user left. The short hold absorbs single-sample fullscreen jitter, then
/// the normal idle policy takes over again once the game is gone.
/// </summary>
internal sealed class FullscreenGameActivityWindow
{
    internal const long HoldMilliseconds = 30_000;
    private long _activeThroughTick;

    internal void Observe(bool fullscreen, bool gameAvailable, bool gameRunning, long nowTick)
    {
        if (gameAvailable && !gameRunning)
        {
            Volatile.Write(ref _activeThroughTick, 0);
            return;
        }
        if (fullscreen && gameAvailable && gameRunning)
        {
            Volatile.Write(ref _activeThroughTick, nowTick + HoldMilliseconds);
        }
    }

    internal bool IsActive(long nowTick) =>
        nowTick < Volatile.Read(ref _activeThroughTick);

    internal void Reset() => Volatile.Write(ref _activeThroughTick, 0);
}
