using Microsoft.UI.Dispatching;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Storage;

namespace OpenSynapse.App.ViewModels;

/// <summary>Capture mutable editor state on the UI thread. Only immutable JSON crosses the write queue.</summary>
internal sealed class StudioDocumentSession
{
    internal static readonly StudioProjectStore Files = new(AppDataPaths.Combine("lighting-studio"));
    private readonly DispatcherQueueTimer _timer;
    private readonly Action _notify;
    private StudioProject? _pending;
    private Task _tail = Task.CompletedTask;
    private string? _editorError, _playbackError;
    private string? _notice;
    private bool _disposed;
    internal Action<string>? Log { get; set; }
    internal int Revision { get; private set; }
    internal string? Notice => _editorError ?? _playbackError ?? _notice;

    internal StudioDocumentSession(DispatcherQueue dispatcher, Action notify)
    {
        _notify = notify;
        _timer = dispatcher.CreateTimer();
        _timer.Interval = TimeSpan.FromMilliseconds(450);
        _timer.IsRepeating = false;
        _timer.Tick += OnAutosaveTick;
    }

    private void OnAutosaveTick(DispatcherQueueTimer sender, object args) => _ = FlushAsync();

    internal void Edited(StudioProject project)
    {
        if (_disposed) return;
        Revision++;
        if (_notice is not null) { _notice = null; _notify(); }
        _pending = project;
        _timer.Stop();
        _timer.Start();
    }

    internal async Task<(StudioProject Project, string Source)?> LoadAsync(bool playback)
    {
        var version = Revision;
        await FlushAsync();
        if (!playback && _editorError is not null) return null;
        var result = await Task.Run(() => Files.Load(playback));
        if (_disposed || version != Revision) return null;
        if (result.Source != (playback ? Files.PlaybackPath : Files.EditorPath))
        {
            _notice = AppStrings.FormatText("LightingStudioRecovered", Path.GetFileName(result.Source));
            Log?.Invoke($"Recovered {(playback ? "playback" : "editor")} from {Path.GetFileName(result.Source)}.");
            _notify();
        }
        return result;
    }

    internal Task FlushAsync()
    {
        _timer.Stop();
        if (_pending is not { } project) return _tail;
        _pending = null;
        return SaveAsync(project);
    }

    internal Task<bool> SaveAsync(StudioProject project, StudioOutputScope? scope = null, StudioScene? scene = null, bool manual = false)
    {
        if (scope is null) { _pending = null; _timer.Stop(); }
        try
        {
            var json = scope is null ? StudioProjectCodec.Serialize(project) : StudioProjectCodec.SerializePlayback(project, scope, scene);
            return Enqueue(() => Files.Save(json, playback: scope is not null), scope is not null, manual);
        }
        catch (Exception error) when (OpenSynapse.App.Runtime.StudioErrors.IsExpected(error))
        {
            Report(error, scope is not null, manual);
            return Task.FromResult(false);
        }
    }

    internal Task StopAsync(StudioProject? recovered)
    {
        Revision++;
        try
        {
            var editor = recovered is null ? null : StudioProjectCodec.Serialize(recovered);
            return Enqueue(() =>
            {
                // The playback file may be the last copy of the user's work.
                if (editor is not null) Files.Save(editor, playback: false);
                Files.ClearPlayback();
            }, playback: true);
        }
        catch (Exception error) when (OpenSynapse.App.Runtime.StudioErrors.IsExpected(error))
        {
            Report(error, playback: true);
            return Task.CompletedTask;
        }
    }

    private async Task<bool> Enqueue(Action operation, bool playback, bool manual = false)
    {
        var revision = Revision;
        var previous = _tail;
        var write = Task.Run(async () =>
        {
            await previous.ConfigureAwait(false);
            try { operation(); return (Exception?)null; }
            catch (Exception error) when (OpenSynapse.App.Runtime.StudioErrors.IsExpected(error))
            {
                Log?.Invoke($"{(playback ? "Playback" : "Editor")} write failed: {error.Message}");
                return error;
            }
        });
        _tail = write;
        var error = await write;
        if (!_disposed && (error is not null || playback || revision == Revision)) Report(error, playback, manual);
        return error is null;
    }

    private void Report(Exception? error, bool playback, bool manual = false)
    {
        var failure = error is null ? null : AppStrings.FormatText("LightingStudioStatusSaveFailed", error.Message);
        if (playback) _playbackError = failure;
        else _editorError = failure;
        if (!playback && error is null) _notice = manual ? null : AppStrings.Text("LightingStudioAutosaved");
        _notify();
    }

    internal void Shutdown()
    {
        _disposed = true;
        _timer.Tick -= OnAutosaveTick;
        _ = FlushAsync();
        // Only wait for disk I/O, never the UI continuation that reports its result.
        _tail.GetAwaiter().GetResult();
    }
}
