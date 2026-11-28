using System.Runtime.InteropServices;
using OpenSynapse.Core.Sensors;
using global::Windows.System;

namespace OpenSynapse.Windows.Lifecycle;

// Explorer's child windows must never share the busy XAML thread's input queue.
internal sealed class TaskbarStatusHost : IDisposable
{
    private readonly object _gate = new();
    private readonly DispatcherQueueController _controller = DispatcherQueueController.CreateOnDedicatedThread();
    private readonly Action<string>? _log;
    private readonly Action? _showRequested;
    private TaskbarStatusWindow? _window;
    private TaskbarStatusSnapshot? _snapshot;
    private string _automationText = string.Empty;
    private TaskbarStatusAppearance _appearance = new();
    private bool _clickEnabled;
    private bool _updateQueued;
    private bool _disposed;
    private long _retryAfter;

    internal TaskbarStatusHost(Action<string>? log = null, Action? showRequested = null)
    {
        _log = log;
        _showRequested = showRequested;
    }

    internal Task Shutdown { get; private set; } = Task.CompletedTask;

    internal void SetPreferences(bool clickEnabled, TaskbarStatusAppearance appearance)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_clickEnabled == clickEnabled && _appearance == appearance &&
                Volatile.Read(ref _window) is not null) return;
            _clickEnabled = clickEnabled;
            _appearance = appearance;
            QueueUpdate();
        }
    }

    internal void Update(TaskbarStatusSnapshot snapshot, string automationText)
    {
        lock (_gate)
        {
            if (_disposed) return;
            _snapshot = snapshot;
            _automationText = automationText;
            QueueUpdate();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            if (_disposed || _snapshot is null) return;
            _snapshot = null;
            _automationText = string.Empty;
            QueueUpdate();
        }
    }

    private void QueueUpdate()
    {
        // Keep only the newest frame if Explorer is temporarily busy.
        if (_updateQueued) return;
        _updateQueued = _controller.DispatcherQueue.TryEnqueue(ApplyPendingUpdate);
    }

    private void ApplyPendingUpdate()
    {
        TaskbarStatusSnapshot? snapshot;
        string automationText;
        TaskbarStatusAppearance appearance;
        bool clickEnabled;
        lock (_gate)
        {
            _updateQueued = false;
            if (_disposed) return;
            snapshot = _snapshot;
            automationText = _automationText;
            appearance = _appearance;
            clickEnabled = _clickEnabled;
        }

        if (Environment.TickCount64 < _retryAfter) return;
        try
        {
            _window ??= new TaskbarStatusWindow(_log, _showRequested);
            _window.SetClickEnabled(clickEnabled);
            _window.SetAppearance(appearance);
            if (snapshot is { } frame) _window.Update(frame, automationText);
            else _window.Clear();
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or System.ComponentModel.Win32Exception or COMException)
        {
            _log?.Invoke($"window unavailable: {exception.Message}");
            DisposeWindow();
            _retryAfter = Environment.TickCount64 + 10_000;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _snapshot = null;
            _controller.DispatcherQueue.TryEnqueue(DisposeWindow);
            // Shutdown drains queued work; never wait for Explorer on the caller's thread.
            Shutdown = ShutdownAsync();
        }
    }

    private void DisposeWindow()
    {
        _window?.Dispose();
        _window = null;
    }

    private async Task ShutdownAsync()
    {
        try { await _controller.ShutdownQueueAsync(); }
        catch (COMException exception) { _log?.Invoke($"window shutdown failed: {exception.Message}"); }
    }
}
