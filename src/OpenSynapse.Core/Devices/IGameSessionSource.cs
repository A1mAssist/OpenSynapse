namespace OpenSynapse.Core.Devices;

/// <summary>
/// One sample of a real game session signal. A source that cannot observe
/// registered games must return <see cref="IsAvailable"/> false instead of
/// guessing from fullscreen or foreground state.
/// </summary>
public readonly record struct GameSessionSnapshot(
    bool IsAvailable,
    bool IsRunning,
    string? GameName = null,
    string? ExecutablePath = null,
    string? Source = null,
    string? UnavailableReason = null)
{
    public static GameSessionSnapshot Unavailable(string reason, string? source = null) =>
        new(false, false, null, null, source, reason);
}

public interface IGameSessionSource : IDisposable
{
    void Start();

    GameSessionSnapshot Read();
}
