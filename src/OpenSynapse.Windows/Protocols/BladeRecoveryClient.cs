using System.ComponentModel;
using System.Diagnostics;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public sealed class BladeRecoveryClient : IAsyncDisposable
{
    // The host shares the app's job object, so Windows can terminate it with
    // DBG_TERMINATE_PROCESS after the marker has already been handled.
    private const int DbTerminateProcess = unchecked((int)0x40010004);
    private static readonly TimeSpan HostExitTimeout = TimeSpan.FromSeconds(5);
    private readonly Process _host;
    private readonly EventWaitHandle _shutdown;
    private readonly BladeRecoverySharedState _state;
    private readonly string _markerPath;
    private BladeRecoveryMarker _marker;
    private readonly Task _completion;
    private int _completed;

    private BladeRecoveryClient(Process host, EventWaitHandle shutdown, BladeRecoverySharedState state,
        string markerPath, BladeRecoveryMarker marker)
    {
        _host = host; _shutdown = shutdown; _state = state; _markerPath = markerPath; _marker = marker;
        _completion = host.WaitForExitAsync();
    }

    public Task Completion => _completion;

    /// <summary>Exit code of the host, or null while it is still running.</summary>
    public int? ExitCode => _host.HasExited ? _host.ExitCode : null;

    public static async Task<BladeRecoveryClient> StartAsync(string recoveryHostPath, string markerPath,
        string featureDevicePath, string filterDevicePath,
        IReadOnlyList<(ushort ScanCode, ushort Flag)> hooks, TimeSpan readyTimeout,
        CancellationToken cancellationToken = default,
        IReadOnlyList<uint>? mouseHooks = null,
        bool restoreDeviceMode = true,
        ulong legacyKeypadIdentity = 0,
        Func<CancellationToken, Task>? beforeArming = null,
        Func<string>? legacyMouseMappingsFactory = null,
        string legacyMouseOwnedMappings = "",
        Func<string>? legacyMouseHardwareMappingsFactory = null)
    {
        if (readyTimeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(readyTimeout));
        markerPath = Path.GetFullPath(markerPath);
        BladeRecoveryMarker marker;
        await using (await AcquireMarkerGateAsync(markerPath, readyTimeout, cancellationToken)
                         .ConfigureAwait(false))
        {
            await EnsurePreviousMarkerClearedAsync(
                markerPath,
                TimeSpan.FromSeconds(2),
                IsOriginalOwnerAlive,
                // Interface paths change across reboots. Keep the stale marker's
                // ownership and hooks, but recover through the live endpoints.
                stale => BladeRecoveryCoordinator.RecoverAsync(
                    BladeRecoveryProtocol.RebaseToCurrentEndpoints(
                        stale,
                        featureDevicePath,
                        filterDevicePath),
                    []),
                cancellationToken).ConfigureAwait(false);
            if (beforeArming is not null) await beforeArming(cancellationToken).ConfigureAwait(false);
            marker = new BladeRecoveryMarker(BladeRecoveryProtocol.CurrentMarkerVersion,
                Environment.ProcessId, featureDevicePath, filterDevicePath, DateTimeOffset.UtcNow,
                hooks.Count == 0 ? "" : BladeRecoveryProtocol.FormatHooks(hooks),
                BladeRecoveryProtocol.FormatMouseHooks(mouseHooks ?? []), restoreDeviceMode, legacyKeypadIdentity,
                legacyMouseMappingsFactory?.Invoke() ?? string.Empty, legacyMouseOwnedMappings,
                legacyMouseHardwareMappingsFactory?.Invoke() ?? string.Empty);
            if (legacyKeypadIdentity != 0 && marker.LegacyMouseMappings.Length == 0)
                new RazerLegacyKeypadControl(BladeRecoveryProtocol.GetLegacyKeypadIdentity(marker)).RequireAvailable();
            await BladeRecoveryProtocol.WriteMarkerAtomicAsync(markerPath, marker, cancellationToken)
                .ConfigureAwait(false);
        }
        var id = Guid.NewGuid();
        var readyName = BladeRecoveryProtocol.CreateObjectName("RecoveryReady", id);
        var shutdownName = BladeRecoveryProtocol.CreateObjectName("RecoveryShutdown", id);
        var stateName = BladeRecoveryProtocol.CreateObjectName("RecoveryKeys", id);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
        var shutdown = new EventWaitHandle(false, EventResetMode.ManualReset, shutdownName);
        Process? process = null;
        try
        {
            var start = new ProcessStartInfo(Path.GetFullPath(recoveryHostPath))
            { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
            foreach (var value in new[] { "--marker", Path.GetFullPath(markerPath), "--ready-event", readyName,
                         "--shutdown-event", shutdownName, "--shared-state", stateName })
                start.ArgumentList.Add(value);
            process = Process.Start(start) ?? throw new InvalidOperationException("RecoveryHost did not start.");
            var readyTask = WaitOneAsync(ready, cancellationToken);
            var exitTask = process.WaitForExitAsync(cancellationToken);
            var completed = await Task.WhenAny(readyTask, exitTask, Task.Delay(readyTimeout, cancellationToken)).ConfigureAwait(false);
            if (completed != readyTask || !await readyTask.ConfigureAwait(false))
                throw new InvalidOperationException("RecoveryHost exited or timed out before ready.");
            if (process.HasExited)
                throw new InvalidOperationException(
                    $"RecoveryHost exited with code {process.ExitCode} immediately after ready.");
            return new(process, shutdown, BladeRecoverySharedState.OpenExisting(stateName),
                Path.GetFullPath(markerPath), marker);
        }
        catch
        {
            await DeleteMatchingMarkerUnderGateAsync(Path.GetFullPath(markerPath), marker)
                .ConfigureAwait(false);
            shutdown.Set();
            if (process is not null)
            {
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
                catch (TimeoutException) { }
                process.Dispose();
            }
            shutdown.Dispose();
            throw;
        }
    }

    public void UpdateSyntheticKeys(IReadOnlyCollection<BladeRecoverySyntheticKey> keys) => _state.Write(keys);

    internal async Task UpdateLegacyMouseOwnedMappingsAsync(string mappings, CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _completed) != 0) throw new InvalidOperationException("The recovery session is stopping.");
        _marker = await UpdateLegacyMouseOwnedMappingsAsync(_markerPath, _marker, mappings, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<BladeRecoveryMarker> UpdateLegacyMouseOwnedMappingsAsync(
        string path, BladeRecoveryMarker expected, string mappings, CancellationToken cancellationToken = default)
    {
        if (expected.LegacyMouseMappings.Length == 0)
            throw new InvalidOperationException("This recovery session does not own legacy mouse mappings.");
        await using var gate = await AcquireMarkerGateAsync(path, HostExitTimeout, cancellationToken).ConfigureAwait(false);
        if (await BladeRecoveryProtocol.ReadMarkerAsync(path, cancellationToken).ConfigureAwait(false) != expected)
            throw new InvalidOperationException("Recovery marker ownership changed before the mapping update.");
        var next = expected with { LegacyMouseOwnedMappings = mappings };
        await BladeRecoveryProtocol.ReplaceMarkerAtomicAsync(path, next, cancellationToken).ConfigureAwait(false);
        return next;
    }

    public async Task CompleteNormalShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _completed, 1, 0) != 0) return;
        try
        {
            if (!await DeleteMatchingMarkerUnderGateAsync(
                    _markerPath,
                    _marker,
                    cancellationToken).ConfigureAwait(false))
            {
                throw new InvalidOperationException(
                    "Recovery marker ownership changed before normal shutdown.");
            }
            _shutdown.Set();
            await _host.WaitForExitAsync(cancellationToken)
                .WaitAsync(HostExitTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (_host.ExitCode is not (0 or DbTerminateProcess))
            {
                throw new InvalidOperationException($"RecoveryHost exited with code {_host.ExitCode}.");
            }
        }
        catch
        {
            if (!_host.HasExited) Volatile.Write(ref _completed, 0);
            throw;
        }
    }

    public async Task RecoverAndShutdownAsync(CancellationToken cancellationToken = default)
    {
        if (Interlocked.CompareExchange(ref _completed, 1, 0) != 0)
        {
            return;
        }

        try
        {
            // Keep the marker so RecoveryHost performs Normal Mode and key cleanup
            // before it exits; this is the failure path, not a normal shutdown.
            _shutdown.Set();
            await _host.WaitForExitAsync(cancellationToken)
                .WaitAsync(HostExitTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (_host.ExitCode is not (0 or DbTerminateProcess))
            {
                throw new InvalidOperationException($"RecoveryHost exited with code {_host.ExitCode}.");
            }
        }
        catch
        {
            if (!_host.HasExited)
            {
                Volatile.Write(ref _completed, 0);
            }
            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        _state.Dispose(); _shutdown.Dispose(); _host.Dispose();
        return ValueTask.CompletedTask;
    }

    private static Task<bool> WaitOneAsync(WaitHandle handle, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        RegisteredWaitHandle? registration = null;
        registration = ThreadPool.RegisterWaitForSingleObject(handle,
            static (state, _) => ((TaskCompletionSource<bool>)state!).TrySetResult(true), completion,
            Timeout.InfiniteTimeSpan, executeOnlyOnce: true);
        var cancellation = cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        return CompleteAsync();

        async Task<bool> CompleteAsync()
        {
            try { return await completion.Task.ConfigureAwait(false); }
            finally { cancellation.Dispose(); registration.Unregister(null); }
        }
    }

    private static async Task DeleteMatchingMarkerAsync(string path, BladeRecoveryMarker expected)
    {
        try
        {
            if (await BladeRecoveryProtocol.ReadMarkerAsync(path).ConfigureAwait(false) == expected) File.Delete(path);
        }
        catch (FileNotFoundException) { }
    }

    internal static async Task EnsurePreviousMarkerClearedAsync(
        string markerPath,
        TimeSpan waitTime,
        Func<BladeRecoveryMarker, bool> ownerAlive,
        Func<BladeRecoveryMarker, Task> recover,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markerPath);
        ArgumentNullException.ThrowIfNull(ownerAlive);
        ArgumentNullException.ThrowIfNull(recover);
        if (waitTime < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(waitTime));
        var deadline = DateTimeOffset.UtcNow + waitTime;
        while (File.Exists(markerPath) && DateTimeOffset.UtcNow < deadline)
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
        if (!File.Exists(markerPath)) return;

        var stale = await BladeRecoveryProtocol.ReadMarkerAsync(markerPath, cancellationToken).ConfigureAwait(false);
        // A marker this process wrote is left over from a runtime whose host died
        // before it could recover. Treating it as a live owner would block every
        // retry until the whole app restarts.
        if (stale.OwnerPid != Environment.ProcessId && ownerAlive(stale))
            throw new InvalidOperationException("An existing OpenSynapse owner still owns the recovery marker.");
        await recover(stale).ConfigureAwait(false);
        await DeleteMatchingMarkerAsync(markerPath, stale).ConfigureAwait(false);
        if (File.Exists(markerPath))
            throw new InvalidOperationException("The stale recovery marker changed or could not be removed.");
    }

    public static async Task<FileStream> AcquireMarkerGateAsync(
        string markerPath,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(markerPath);
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));

        var fullPath = Path.GetFullPath(markerPath);
        var directory = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Recovery marker path has no directory.", nameof(markerPath));
        Directory.CreateDirectory(directory);
        var gatePath = $"{fullPath}.lock";
        var started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    gatePath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException exception)
            {
                if (Stopwatch.GetElapsedTime(started) >= timeout)
                {
                    throw new TimeoutException(
                        "Timed out waiting for the recovery marker ownership gate.",
                        exception);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken)
                    .ConfigureAwait(false);
            }
        }
    }

    public static async Task<bool> DeleteMatchingMarkerUnderGateAsync(
        string markerPath,
        BladeRecoveryMarker expected,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expected);
        markerPath = Path.GetFullPath(markerPath);
        await using var gate = await AcquireMarkerGateAsync(
                markerPath,
                TimeSpan.FromSeconds(5),
                cancellationToken)
            .ConfigureAwait(false);
        if (!File.Exists(markerPath)) return true;
        var current = await BladeRecoveryProtocol.ReadMarkerAsync(markerPath, cancellationToken)
            .ConfigureAwait(false);
        if (current != expected) return false;
        File.Delete(markerPath);
        return true;
    }

    private static bool IsOriginalOwnerAlive(BladeRecoveryMarker marker) =>
        IsOwnerProcessAlive(marker.OwnerPid, marker.StartedAtUtc.UtcDateTime);

    internal static bool IsOwnerProcessAlive(int ownerPid, DateTime startedAtUtc)
    {
        return IsOwnerProcessAlive(ownerPid, startedAtUtc, static pid =>
        {
            using var process = Process.GetProcessById(pid);
            return (process.ProcessName, process.StartTime.ToUniversalTime());
        });
    }

    internal static bool IsOwnerProcessAlive(
        int ownerPid,
        DateTime startedAtUtc,
        Func<int, (string? ProcessName, DateTime StartTimeUtc)> readProcess)
    {
        ArgumentNullException.ThrowIfNull(readProcess);
        try
        {
            var (processName, processStartTimeUtc) = readProcess(ownerPid);
            return IsOwnerProcess(processName, processStartTimeUtc, startedAtUtc);
        }
        catch (Exception exception) when (
            exception is ArgumentException or InvalidOperationException or Win32Exception or
            NotSupportedException or UnauthorizedAccessException)
        {
            // A process that vanished, denied access, or cannot be identified is not the owner.
            return false;
        }
    }

    internal static bool IsOwnerProcess(
        string? processName,
        DateTime processStartTimeUtc,
        DateTime markerStartedAtUtc) =>
        IsOwnerProcessName(processName) && processStartTimeUtc <= markerStartedAtUtc;

    internal static bool IsOwnerProcessName(string? processName) =>
        string.Equals(processName, "OpenSynapse.App", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(processName, "OpenSynapse.RecoveryHost", StringComparison.OrdinalIgnoreCase);
}
