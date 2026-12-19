namespace OpenSynapse.Windows.Input;

/// <summary>
/// Keeps lighting alive while media playback is observed without keyboard or
/// mouse input. Watching a video produces no input samples, but the user is
/// still using the machine. The short hold absorbs buffering and seek gaps;
/// once playback stops the normal idle policy takes over again.
/// </summary>
internal sealed class MediaPlaybackActivityWindow
{
    internal const long HoldMilliseconds = 30_000;
    private long _activeThroughTick;

    internal void Observe(bool playing, long nowTick)
    {
        if (playing)
        {
            Volatile.Write(ref _activeThroughTick, nowTick + HoldMilliseconds);
        }
    }

    internal bool IsActive(long nowTick) =>
        nowTick < Volatile.Read(ref _activeThroughTick);

    internal void Reset() => Volatile.Write(ref _activeThroughTick, 0);
}
