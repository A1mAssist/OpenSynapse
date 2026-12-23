using System.ComponentModel;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.Windows.Lighting;

/// <summary>One display route for Blade and Studio. Only the worker that uses a native session releases it.</summary>
internal sealed class DisplayCaptureLifecycle
{
    private static readonly Lazy<DisplayCaptureLifecycle> Instance = new(() => new(
        AppDataPaths.Combine("ambient-capture-opening"), ReadPaths));
    internal static DisplayCaptureLifecycle Shared => Instance.Value;
    internal bool SkipAutomatic { get { lock (_gate) return _skipAutomatic; } }

    internal static readonly TimeSpan DrainTimeout = TimeSpan.FromMilliseconds(750);
    private readonly object _gate = new();
    private readonly HashSet<Session> _sessions = [];
    private readonly string? _marker;
    private readonly Func<DisplayPathIdentity[]>? _paths;
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _skipAutomatic;
    private bool _displayAvailable = true;
    private bool _shutdown;
    private int _switches;
    private int _opening;

    internal DisplayCaptureLifecycle(string? marker = null, Func<DisplayPathIdentity[]>? paths = null)
    {
        _marker = marker;
        _paths = paths;
        _skipAutomatic = File.Exists(marker);
        if (_skipAutomatic)
        {
            SetMarker(false);
            LocalDiagnosticLog.Default.TryWrite("ambient-capture",
                "Previous exit during capture initialization. Skipping automatic capture until manual apply or restart.");
        }
    }

    internal async ValueTask<Session> EnterAsync(CancellationToken stop)
    {
        while (true)
        {
            Task changed;
            lock (_gate)
            {
                stop.ThrowIfCancellationRequested();
                // A timed-out native call still owns its resources. Do not queue more calls behind it.
                if (!_shutdown && !_skipAutomatic && _displayAvailable && _switches == 0 &&
                    !_sessions.Any(s => s.Stopping))
                {
                    var session = new Session(this, stop);
                    _sessions.Add(session);
                    return session;
                }
                changed = _changed.Task;
            }
            await changed.WaitAsync(stop).ConfigureAwait(false);
        }
    }

    internal async Task PauseForSwitchAsync()
    {
        Task drain;
        lock (_gate)
        {
            _switches++;
            Invalidate();
            drain = Task.WhenAll(_sessions.Select(s => s.Released.Task));
        }
        if (!drain.IsCompleted && await Task.WhenAny(drain, Task.Delay(DrainTimeout)).ConfigureAwait(false) != drain)
            LocalDiagnosticLog.Default.TryWrite("ambient-capture", "GPU switch: capture still draining; deferring reopen.");
    }

    internal void ResumeAfterSwitch()
    {
        lock (_gate)
        {
            _switches--;
            Signal();
        }
    }

    internal void TopologyChanged()
    {
        lock (_gate) Invalidate();
    }

    internal void SetDisplayAvailable(bool available)
    {
        lock (_gate)
        {
            _displayAvailable = available;
            if (!available) Invalidate();
            else Signal();
        }
    }

    internal void ResumeByUser()
    {
        lock (_gate)
        {
            _skipAutomatic = false;
            foreach (var session in _sessions.Where(s => s.Parked)) session.Cancel();
            Signal();
        }
    }

    internal void Shutdown()
    {
        lock (_gate)
        {
            _shutdown = true;
            Invalidate();
            SetMarker(false);
        }
    }

    private void Invalidate()
    {
        foreach (var session in _sessions) session.Cancel();
    }

    private void Signal()
    {
        _changed.TrySetResult();
        _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static DisplayPathIdentity[] ReadPaths() => new WindowsDisplayApi().QueryActivePaths()
        .Where(path => path.IsActive && path.TargetAvailable).Select(path => path.Identity).ToArray();

    internal async ValueTask<IDisplayCaptureSession> OpenAsync(
        Func<CancellationToken, ValueTask<IDisplayCaptureSession>> open, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (++_opening == 1) SetMarker(true);
        }
        try
        {
            if (_paths is not null)
            {
                var before = _paths();
                await Task.Delay(350, token).ConfigureAwait(false);
                if (before.Length == 0 || !before.SequenceEqual(_paths()))
                    throw new AmbientCaptureException(AmbientCaptureFailure.TopologyUnavailable, "Display routes are changing.");
            }
            token.ThrowIfCancellationRequested();
            return await open(token).ConfigureAwait(false);
        }
        catch (Win32Exception error)
        {
            throw new AmbientCaptureException(AmbientCaptureFailure.TopologyUnavailable, error.Message, error);
        }
        finally
        {
            lock (_gate)
            {
                if (--_opening == 0) SetMarker(false);
            }
        }
    }

    private void SetMarker(bool opening)
    {
        if (_marker is null) return;
        try
        {
            if (opening)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_marker)!);
                File.WriteAllText(_marker, DateTimeOffset.UtcNow.ToString("O"));
            }
            else File.Delete(_marker);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LocalDiagnosticLog.Default.TryWrite("ambient-capture", $"Capture marker: {error.Message}");
        }
    }

    internal sealed class Session : IDisposable
    {
        private readonly DisplayCaptureLifecycle _owner;
        private readonly CancellationTokenSource _stop = new();
        private readonly CancellationTokenRegistration _registration;

        internal Session(DisplayCaptureLifecycle owner, CancellationToken stop)
        {
            _owner = owner;
            // Cancelling the renderer on the UI thread must not run a driver's cancellation callbacks inline.
            _registration = stop.Register(Cancel);
        }

        internal bool Stopping => _registration.Token.IsCancellationRequested || Token.IsCancellationRequested;
        internal CancellationToken Token => _stop.Token;
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile bool Parked;
        internal void Cancel() => _ = _stop.CancelAsync();

        public void Dispose()
        {
            _registration.Dispose();
            lock (_owner._gate)
            {
                _owner._sessions.Remove(this);
                _owner.Signal();
                Released.TrySetResult();
            }
            _stop.Dispose();
        }
    }
}
