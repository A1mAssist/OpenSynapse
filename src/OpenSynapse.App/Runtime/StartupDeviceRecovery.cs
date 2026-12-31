namespace OpenSynapse.App.Runtime;

internal sealed class StartupDeviceRecovery(DateTimeOffset startedAt)
{
    private DateTimeOffset? _retryAt = startedAt.AddSeconds(2);
    internal int Attempts { get; private set; }

    internal TimeSpan? GetDelay(DateTimeOffset now) => _retryAt is { } retryAt
        ? retryAt > now ? retryAt - now : TimeSpan.Zero
        : null;

    internal bool TryRetry(DateTimeOffset now, bool pending, bool scanning = false)
    {
        if (!pending) _retryAt = null;
        if (_retryAt is not { } retryAt || now < retryAt) return false;
        // A slow pack scan is neither a successful discovery nor a failed attempt.
        if (scanning)
        {
            _retryAt = now.AddSeconds(2);
            return false;
        }
        _retryAt = null;
        Attempts++;
        return true;
    }

    internal void CompleteAttempt(DateTimeOffset now, bool pending) =>
        // Back off from completion so a slow probe cannot turn into consecutive scans.
        _retryAt = pending ? Attempts switch
        {
            1 => now.AddSeconds(5),
            2 => now.AddSeconds(15),
            _ => null,
        } : null;
}
