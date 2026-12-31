using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

/// <summary>
/// Mirrors the default Windows speaker mute state to supported Razer keyboard indicators.
/// </summary>
public sealed class RazerKeyboardAudioMuteRuntime : IAsyncDisposable
{
    // 025A's product bootstrap registers the volume-dial LED overlay for both USB identities.
    public static bool SupportsProductId(ushort productId) => RazerKeyboardProtocol.HasMuteOverlay(productId);

    private readonly Func<bool, CancellationToken, Task> _writeIndicator;
    private readonly WindowsCoreAudioMuteEventSource _source;
    private BladeAudioMuteSynchronizer? _synchronizer;
    private int _started;
    private int _disposed;

    internal RazerKeyboardAudioMuteRuntime(Func<bool, CancellationToken, Task> writeIndicator)
        : this(writeIndicator, publish => new WindowsCoreAudioMuteEventSource(publish))
    {
    }

    internal RazerKeyboardAudioMuteRuntime(
        Func<bool, CancellationToken, Task> writeIndicator,
        Func<Action<BladeAudioMuteState>, WindowsCoreAudioMuteEventSource> createSource)
    {
        _writeIndicator = writeIndicator ?? throw new ArgumentNullException(nameof(writeIndicator));
        _source = createSource(Publish);
        _source.ReadFailed += NotifySynchronizationFailed;
    }

    public string? LastError => _source.LastError ?? _synchronizer?.LastError;

    public event Action<BladeAudioMuteState>? Synchronized;
    public event Action<Exception>? SynchronizationFailed;

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            throw new InvalidOperationException("Keyboard audio mute synchronization is already running.");
        }

        try
        {
            var synchronizer = new BladeAudioMuteSynchronizer(
                (state, token) => _writeIndicator(state.Muted, token));
            synchronizer.Synchronized += NotifySynchronized;
            synchronizer.SynchronizationFailed += NotifySynchronizationFailed;
            _synchronizer = synchronizer;
            _source.Start();
        }
        catch
        {
            Volatile.Write(ref _started, 0);
            _source.Dispose();
            var synchronizer = Interlocked.Exchange(ref _synchronizer, null);
            if (synchronizer is not null)
            {
                await synchronizer.DisposeAsync().ConfigureAwait(false);
            }
            throw;
        }
    }

    public void Refresh() => _source.Refresh();

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _source.Dispose();
        var synchronizer = Interlocked.Exchange(ref _synchronizer, null);
        if (synchronizer is not null)
        {
            await synchronizer.DisposeAsync().ConfigureAwait(false);
            await _writeIndicator(false, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private void Publish(BladeAudioMuteState state)
    {
        if (state.Target == BladeAudioMuteTarget.Speaker)
        {
            _synchronizer?.Publish(state);
        }
    }

    private void NotifySynchronized(BladeAudioMuteState state) => Synchronized?.Invoke(state);

    private void NotifySynchronizationFailed(Exception exception) =>
        SynchronizationFailed?.Invoke(exception);
}
