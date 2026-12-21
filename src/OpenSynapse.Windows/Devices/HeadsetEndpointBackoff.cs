using System.Collections.Concurrent;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Coalesces repeated read timeouts on a persistent HID control endpoint whose
/// wireless headset may be off or out of range. Automatic reads obey the
/// cooldown; writes and explicit refreshes still reach the device.
/// </summary>
internal sealed class HeadsetEndpointBackoff
{
    private const int TimeoutThreshold = 2;
    private static readonly long[] DelaysMilliseconds = [5_000, 15_000, 30_000, 60_000];
    private static readonly ConcurrentDictionary<string, HeadsetEndpointBackoff> SharedStates =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Func<long> _clock;
    private readonly object _gate = new();
    private int _timeouts;
    private int _step = -1;
    private long _retryAfter;

    internal HeadsetEndpointBackoff(Func<long>? clock = null)
    {
        _clock = clock ?? (() => Environment.TickCount64);
    }

    internal static HeadsetEndpointBackoff Shared(string devicePath) =>
        SharedStates.GetOrAdd(devicePath, static _ => new HeadsetEndpointBackoff());

    internal bool IsCoolingDown
    {
        get
        {
            lock (_gate) return _clock() < _retryAfter;
        }
    }

    internal long RecordResponse()
    {
        lock (_gate)
        {
            _timeouts = 0;
            _step = -1;
            _retryAfter = 0;
            return 0;
        }
    }

    internal long RecordTimeout()
    {
        lock (_gate)
        {
            var now = _clock();
            if (_retryAfter > now)
            {
                if (_step >= 0) _retryAfter = now + DelaysMilliseconds[_step];
                return 0;
            }
            if (_step >= 0)
            {
                _step = Math.Min(_step + 1, DelaysMilliseconds.Length - 1);
                _retryAfter = now + DelaysMilliseconds[_step];
                return DelaysMilliseconds[_step];
            }
            _timeouts++;
            if (_timeouts < TimeoutThreshold) return 0;
            _step = 0;
            _retryAfter = now + DelaysMilliseconds[0];
            return DelaysMilliseconds[0];
        }
    }
}

internal sealed class HeadsetHealthTrackingTransport(
    IRazerHeadsetHidTransport inner,
    HeadsetEndpointBackoff backoff,
    Action<string>? diagnostic = null) : IRazerHeadsetHidTransport
{
    public async Task<byte[]?> QueryAsync(
        byte[] report,
        Func<byte[], bool> isMatch,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await inner.QueryAsync(report, isMatch, cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                NoteTimeout();
            }
            else
            {
                backoff.RecordResponse();
            }
            return response;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException)
        {
            NoteTimeout();
            throw;
        }
    }

    private void NoteTimeout()
    {
        var delay = backoff.RecordTimeout();
        if (delay > 0)
        {
            diagnostic?.Invoke(
                $"headset control channel unresponsive; automatic reads paused for {delay / 1000}s.");
        }
    }

    public Task SendAsync(byte[] report, CancellationToken cancellationToken) =>
        inner.SendAsync(report, cancellationToken);

    public ValueTask DisposeAsync() => inner.DisposeAsync();
}
