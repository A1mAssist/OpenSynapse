using System.Threading.Channels;

namespace OpenSynapse.Windows.Devices;

/// <summary>Only an active AP-BLE command owns notification fragments.</summary>
internal sealed class ApBleNotificationInbox : IDisposable
{
    private readonly object _gate = new();
    private Response? _active;
    private bool _disposed;

    internal Response Begin()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_active is not null) throw new InvalidOperationException("An AP-BLE command is already receiving.");
            return _active = new Response();
        }
    }

    internal void Receive(Func<byte[]> readValue)
    {
        lock (_gate)
        {
            // Do not copy or retain unsolicited notifications while no command is waiting.
            if (_active is { } response) response.Add(readValue());
        }
    }

    internal void End(Response response)
    {
        lock (_gate)
        {
            if (ReferenceEquals(_active, response)) _active = null;
            response.Close();
        }
    }

    internal void Complete(Response response)
    {
        lock (_gate)
        {
            response.ThrowIfFailed();
            End(response);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _active?.Close(new ObjectDisposedException(nameof(ApBleNotificationInbox)));
            _active = null;
        }
    }

    internal sealed class Response
    {
        private readonly object _gate = new();
        private readonly Channel<byte[]> _fragments = Channel.CreateBounded<byte[]>(256);
        private int _bufferedBytes;
        private Exception? _error;

        internal void Add(byte[] value)
        {
            lock (_gate)
            {
                if (_error is not null) return;
                if (value.Length > 4096 - _bufferedBytes || !_fragments.Writer.TryWrite(value))
                {
                    Close(new InvalidDataException("AP-BLE notification response overflowed."));
                    return;
                }
                _bufferedBytes += value.Length;
            }
        }

        internal async ValueTask<byte[]> ReadAsync(CancellationToken cancellationToken)
        {
            byte[] fragment;
            try { fragment = await _fragments.Reader.ReadAsync(cancellationToken).ConfigureAwait(false); }
            catch (ChannelClosedException)
            {
                ThrowIfFailed();
                throw;
            }
            lock (_gate)
            {
                ThrowIfFailed();
                _bufferedBytes -= fragment.Length;
                return fragment;
            }
        }

        internal void ThrowIfFailed()
        {
            lock (_gate) { if (_error is not null) throw _error; }
        }

        internal void Close(Exception? error = null)
        {
            lock (_gate)
            {
                _error ??= error;
                _fragments.Writer.TryComplete(_error);
                while (_fragments.Reader.TryRead(out _)) { }
                _bufferedBytes = 0;
            }
        }
    }
}
