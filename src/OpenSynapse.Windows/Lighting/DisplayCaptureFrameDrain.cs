namespace OpenSynapse.Windows.Lighting;

internal static class DisplayCaptureFrameDrain
{
    internal static T? TakeLatest<T>(Func<T?> takeNext, int capacity) where T : class, IDisposable
    {
        T? latest = null;
        try
        {
            // A live producer can refill the pool while frames are released; drain only its current capacity.
            for (var index = 0; index < capacity && takeNext() is { } candidate; index++)
            {
                var previous = latest;
                latest = candidate;
                previous?.Dispose();
            }
            return latest;
        }
        catch
        {
            latest?.Dispose();
            throw;
        }
    }
}
