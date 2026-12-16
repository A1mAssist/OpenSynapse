using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;
using Windows.Gaming.Preview.GamesEnumeration;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Real Windows game-session source: the Game Bar enumerates games confirmed
/// by the system or user, and the source matches those executable paths against
/// processes that own a visible top-level window. A windowed game therefore
/// starts and stops the session even when it is not foreground or fullscreen.
/// Candidate launchers/apps and unregistered foreground windows are ignored.
/// </summary>
public sealed class WindowsGameSessionSource : IGameSessionSource
{
    internal const string SourceName = "windows-gamelist";
    private const long FailedRefreshRetryMilliseconds = 5_000;

    private readonly object _gate = new();
    private readonly GameListChangedEventHandler _gameAdded;
    private readonly GameListChangedEventHandler _gameUpdated;
    private readonly GameListRemovedEventHandler _gameRemoved;
    private Dictionary<string, RegisteredGame> _games = new(StringComparer.OrdinalIgnoreCase);
    private string? _unavailableReason;
    private bool _initialized;
    private bool _eventsRegistered;
    private int _started;
    private int _disposed;
    private int _refreshRequested;
    private int _refreshRunning;
    private long _nextFailedRefreshAt;

    public WindowsGameSessionSource()
    {
        _gameAdded = _ => RequestRefresh();
        _gameUpdated = _ => RequestRefresh();
        _gameRemoved = _ => RequestRefresh();
    }

    public void Start()
    {
        if (Volatile.Read(ref _disposed) != 0 ||
            Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        try
        {
            GameList.GameAdded += _gameAdded;
            _eventsRegistered = true;
            GameList.GameUpdated += _gameUpdated;
            GameList.GameRemoved += _gameRemoved;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (_eventsRegistered)
            {
                try
                {
                    GameList.GameAdded -= _gameAdded;
                    GameList.GameUpdated -= _gameUpdated;
                    GameList.GameRemoved -= _gameRemoved;
                }
                catch (Exception unsubscribeException) when (
                    unsubscribeException is not OutOfMemoryException)
                {
                }
                _eventsRegistered = false;
            }

            lock (_gate)
            {
                _initialized = true;
                _unavailableReason = $"Windows game list unavailable: {exception.Message}";
                _nextFailedRefreshAt =
                    Environment.TickCount64 + FailedRefreshRetryMilliseconds;
            }
        }

        RequestRefresh();
    }

    public GameSessionSnapshot Read()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return GameSessionSnapshot.Unavailable("game session source disposed", SourceName);
        }

        if (Volatile.Read(ref _started) == 0)
        {
            Start();
        }

        RegisteredGame[] games;
        bool initialized;
        string? reason;
        lock (_gate)
        {
            initialized = _initialized;
            reason = _unavailableReason;
            games = _games.Values.ToArray();
        }

        if (!initialized)
        {
            return GameSessionSnapshot.Unavailable(
                "Windows game list is still initializing", SourceName);
        }

        if (reason is not null)
        {
            RequestFailedRefreshRetry();
            return GameSessionSnapshot.Unavailable(reason, SourceName);
        }

        if (games.Length == 0)
        {
            // The Windows game list is healthy; it simply has no confirmed desktop
            // games yet. That is an idle session, not a broken event source.
            return new GameSessionSnapshot(true, false, null, null, SourceName);
        }

        var byPath = new Dictionary<string, RegisteredGame>(StringComparer.OrdinalIgnoreCase);
        foreach (var game in games)
        {
            foreach (var path in game.Paths)
            {
                byPath.TryAdd(path, game);
            }
        }

        try
        {
            var running = VisibleGameProbe.Find(byPath);
            return running is { } match
                ? new GameSessionSnapshot(
                    true, true, match.Game.DisplayName, match.Path, SourceName)
                : new GameSessionSnapshot(true, false, null, null, SourceName);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return GameSessionSnapshot.Unavailable(
                $"Windows window scan failed: {exception.Message}", SourceName);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_eventsRegistered)
        {
            try
            {
                GameList.GameAdded -= _gameAdded;
                GameList.GameUpdated -= _gameUpdated;
                GameList.GameRemoved -= _gameRemoved;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
            }
        }

        _eventsRegistered = false;
        lock (_gate)
        {
            _games.Clear();
            _initialized = true;
            _unavailableReason = "game session source disposed";
        }
    }

    internal static string? NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var trimmed = path.Trim().Trim('\0', '"');
        if (trimmed.Length == 0)
        {
            return null;
        }

        try
        {
            return Path.IsPathFullyQualified(trimmed)
                ? Path.GetFullPath(trimmed)
                : null;
        }
        catch (Exception exception) when (
            exception is ArgumentException or NotSupportedException or PathTooLongException or
                System.Security.SecurityException)
        {
            return null;
        }
    }

    private void RequestRefresh()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        Interlocked.Exchange(ref _refreshRequested, 1);
        if (Interlocked.CompareExchange(ref _refreshRunning, 1, 0) != 0)
        {
            return;
        }

        _ = RefreshLoopAsync();
    }

    private async Task RefreshLoopAsync()
    {
        try
        {
            do
            {
                Interlocked.Exchange(ref _refreshRequested, 0);
                try
                {
                    var entries = await GameList.FindAllAsync().AsTask().ConfigureAwait(false);
                    var next = new Dictionary<string, RegisteredGame>(StringComparer.OrdinalIgnoreCase);
                    foreach (var entry in entries)
                    {
                        if (TryReadEntry(entry) is { } game)
                        {
                            next[game.Id] = game;
                        }
                    }

                    lock (_gate)
                    {
                        if (Volatile.Read(ref _disposed) != 0)
                        {
                            return;
                        }

                        _games = next;
                        _initialized = true;
                        _unavailableReason = null;
                        _nextFailedRefreshAt = 0;
                    }
                }
                catch (Exception exception) when (exception is not OutOfMemoryException)
                {
                    lock (_gate)
                    {
                        _initialized = true;
                        _unavailableReason = $"Windows game list unavailable: {exception.Message}";
                        _nextFailedRefreshAt =
                            Environment.TickCount64 + FailedRefreshRetryMilliseconds;
                    }
                    Interlocked.Exchange(ref _refreshRequested, 0);
                    return;
                }
            }
            while (Volatile.Read(ref _disposed) == 0 &&
                   Interlocked.Exchange(ref _refreshRequested, 0) != 0);
        }
        finally
        {
            Interlocked.Exchange(ref _refreshRunning, 0);
            if (Volatile.Read(ref _disposed) == 0 &&
                Volatile.Read(ref _refreshRequested) != 0)
            {
                RequestRefresh();
            }
        }
    }

    private void RequestFailedRefreshRetry()
    {
        var retry = false;
        lock (_gate)
        {
            var now = Environment.TickCount64;
            if (now >= _nextFailedRefreshAt)
            {
                _nextFailedRefreshAt = now + FailedRefreshRetryMilliseconds;
                retry = true;
            }
        }

        if (retry)
        {
            RequestRefresh();
        }
    }

    private static RegisteredGame? TryReadEntry(GameListEntry entry)
    {
        GameListCategory category;
        try
        {
            category = entry.Category;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return null;
        }

        if (category is not (GameListCategory.ConfirmedBySystem or GameListCategory.ConfirmedByUser))
        {
            return null;
        }

        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? id = null;
        string? displayName = null;
        try
        {
            if (entry.Properties.TryGetValue("Id", out var rawId))
            {
                id = rawId as string;
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }

        try
        {
            displayName = entry.DisplayInfo?.DisplayName;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }

        try
        {
            if (entry.Properties.TryGetValue("ProcessExeFullPaths", out var rawPaths))
            {
                AddPaths(paths, rawPaths);
            }
            if (entry.Properties.TryGetValue("DesktopAppPath", out var desktopPath))
            {
                AddPaths(paths, desktopPath);
            }
            if (paths.Count == 0 && entry.LauncherExecutable?.Path is { } launcher)
            {
                AddPath(paths, launcher);
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
        }

        if (paths.Count == 0)
        {
            return null;
        }

        var firstPath = paths.First();
        id = string.IsNullOrWhiteSpace(id) ? firstPath : id.Trim();
        displayName = string.IsNullOrWhiteSpace(displayName)
            ? Path.GetFileNameWithoutExtension(firstPath)
            : displayName.Trim();
        return new RegisteredGame(id, displayName, paths.ToArray());
    }

    private static void AddPaths(HashSet<string> paths, object? raw)
    {
        if (raw is string single)
        {
            AddPath(paths, single);
            return;
        }

        if (raw is IEnumerable<string> strings)
        {
            foreach (var value in strings)
            {
                AddPath(paths, value);
            }
            return;
        }

        if (raw is System.Collections.IEnumerable sequence)
        {
            foreach (var item in sequence)
            {
                AddPath(paths, item?.ToString());
            }
        }
    }

    private static void AddPath(HashSet<string> paths, string? path)
    {
        if (NormalizePath(path) is { } normalized)
        {
            paths.Add(normalized);
        }
    }

    private sealed record RegisteredGame(string Id, string DisplayName, string[] Paths);

    private sealed record FoundGame(RegisteredGame Game, string Path);

    private static class VisibleGameProbe
    {
        private const int DwmwaCloaked = 14;
        private const uint ProcessQueryLimitedInformation = 0x1000;

        internal static FoundGame? Find(IReadOnlyDictionary<string, RegisteredGame> gamesByPath)
        {
            FoundGame? found = null;
            var processPaths = new Dictionary<uint, string?>();
            NativeMethods.EnumWindows((window, _) =>
            {
                if (!NativeMethods.IsWindowVisible(window) ||
                    !NativeMethods.GetWindowRect(window, out var rect) ||
                    rect.Right <= rect.Left ||
                    rect.Bottom <= rect.Top)
                {
                    return true;
                }

                if (NativeMethods.DwmGetWindowAttribute(
                        window,
                        DwmwaCloaked,
                        out int cloaked,
                        sizeof(int)) == 0 &&
                    cloaked != 0)
                {
                    return true;
                }

                NativeMethods.GetWindowThreadProcessId(window, out var processId);
                if (processId == 0 || processId == (uint)Environment.ProcessId)
                {
                    return true;
                }

                if (!processPaths.TryGetValue(processId, out var path))
                {
                    path = ResolveProcessPath(processId);
                    processPaths[processId] = path;
                }
                if (path is null || NormalizePath(path) is not { } normalized ||
                    !gamesByPath.TryGetValue(normalized, out var game))
                {
                    return true;
                }

                found = new FoundGame(game, normalized);
                return false;
            }, IntPtr.Zero);
            return found;
        }

        private static string? ResolveProcessPath(uint processId)
        {
            var handle = NativeMethods.OpenProcess(
                ProcessQueryLimitedInformation,
                false,
                processId);
            if (handle == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                var buffer = new char[1024];
                var length = (uint)buffer.Length;
                return NativeMethods.QueryFullProcessImageName(handle, 0, buffer, ref length)
                    ? new string(buffer, 0, (int)length)
                    : null;
            }
            finally
            {
                NativeMethods.CloseHandle(handle);
            }
        }
    }

    private static class NativeMethods
    {
        internal delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect
        {
            internal int Left;
            internal int Top;
            internal int Right;
            internal int Bottom;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool IsWindowVisible(IntPtr window);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll", ExactSpelling = true)]
        internal static extern uint GetWindowThreadProcessId(
            IntPtr window,
            out uint processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        internal static extern IntPtr OpenProcess(
            uint access,
            bool inheritHandle,
            uint processId);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool QueryFullProcessImageName(
            IntPtr process,
            uint flags,
            [Out] char[] buffer,
            ref uint length);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool CloseHandle(IntPtr handle);

        [DllImport("dwmapi.dll")]
        internal static extern int DwmGetWindowAttribute(
            IntPtr window,
            int attribute,
            out int value,
            int size);
    }
}
