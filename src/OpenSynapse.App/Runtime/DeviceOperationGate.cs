using System.Runtime.CompilerServices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The app-wide device write gate. Rule transitions re-enter it from inside a
/// refresh pass when the lighting owner hands devices back, so the gate must be
/// reentrant within one async flow instead of deadlocking on itself.
/// </summary>
internal sealed class DeviceOperationGate
{
    private readonly SemaphoreSlim _semaphore = new(1, 1);
    // An async method cannot hand an AsyncLocal write back to its caller, so the
    // holder is published by the awaiter, in the awaiting method's own context.
    // A helper that waits on behalf of its caller never owns the gate.
    private static readonly AsyncLocal<DeviceOperationGate?> Held = new();
    private int _depth;

    internal int CurrentCount => _semaphore.CurrentCount;

    /// <summary>
    /// A dispatcher continuation inherits this flow's gate ownership. A deferred
    /// pad-loss fallback that must wait for the current refresh to finish calls
    /// this first so it acquires the gate normally instead of re-entering the pass.
    /// </summary>
    internal void DetachInheritedOwnership() => Held.Value = null;

    internal Awaiter WaitAsync(CancellationToken cancellationToken = default) =>
        new(this, cancellationToken);

    /// <summary>
    /// Same wait, but cancellation reports false instead of throwing. Callers must
    /// await the returned value directly: ownership is recorded by the awaiter, so
    /// an async helper that waits on someone else's behalf can never own the gate.
    /// </summary>
    internal TryAwaiter TryEnterAsync(CancellationToken cancellationToken = default) =>
        new(new Awaiter(this, cancellationToken));

    internal bool Wait(int millisecondsTimeout)
    {
        if (ReferenceEquals(Held.Value, this))
        {
            Interlocked.Increment(ref _depth);
            return true;
        }

        if (!_semaphore.Wait(millisecondsTimeout)) return false;
        Held.Value = this;
        Interlocked.Increment(ref _depth);
        return true;
    }

    internal void Release()
    {
        if (!ReferenceEquals(Held.Value, this))
            throw new InvalidOperationException("The current flow does not hold the device operation gate.");
        if (Interlocked.Decrement(ref _depth) > 0) return;
        Held.Value = null;
        _semaphore.Release();
    }

    internal readonly struct Awaiter : ICriticalNotifyCompletion
    {
        private readonly DeviceOperationGate _gate;
        private readonly Task? _wait;
        private readonly bool _captureContext;

        internal Awaiter(DeviceOperationGate gate, CancellationToken cancellationToken)
        {
            _gate = gate;
            _captureContext = true;
            _wait = ReferenceEquals(Held.Value, gate) ? null : gate._semaphore.WaitAsync(cancellationToken);
        }

        private Awaiter(DeviceOperationGate gate, Task wait, bool captureContext)
        {
            _gate = gate;
            _wait = wait;
            _captureContext = captureContext;
        }

        public Awaiter GetAwaiter() => this;

        public Awaiter ConfigureAwait(bool continueOnCapturedContext) =>
            _wait is null ? this : new Awaiter(_gate, _wait, continueOnCapturedContext);

        public bool IsCompleted => _wait is null || _wait.IsCompleted;

        public void GetResult()
        {
            _wait?.GetAwaiter().GetResult();
            Held.Value = _gate;
            Interlocked.Increment(ref _gate._depth);
        }

        public void OnCompleted(Action continuation) => UnsafeOnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation)
        {
            if (_captureContext)
                _wait!.GetAwaiter().UnsafeOnCompleted(continuation);
            else
                _wait!.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(continuation);
        }
    }

    internal readonly struct TryAwaiter : ICriticalNotifyCompletion
    {
        private readonly Awaiter _inner;

        internal TryAwaiter(Awaiter inner) => _inner = inner;

        public TryAwaiter GetAwaiter() => this;

        public TryAwaiter ConfigureAwait(bool continueOnCapturedContext) =>
            new(_inner.ConfigureAwait(continueOnCapturedContext));

        public bool IsCompleted => _inner.IsCompleted;

        public bool GetResult()
        {
            try
            {
                _inner.GetResult();
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        public void OnCompleted(Action continuation) => _inner.OnCompleted(continuation);

        public void UnsafeOnCompleted(Action continuation) => _inner.UnsafeOnCompleted(continuation);
    }
}
