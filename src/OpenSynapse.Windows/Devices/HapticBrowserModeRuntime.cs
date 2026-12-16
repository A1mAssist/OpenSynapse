using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IWheelScrollLinesSettings
{
    int GetScrollLines();
    void SetScrollLines(int lines);
}

internal sealed class WindowsWheelScrollLinesSettings : IWheelScrollLinesSettings
{
    private const uint SpiGetWheelScrollLines = 0x0068;
    private const uint SpiSetWheelScrollLines = 0x0069;

    public int GetScrollLines()
    {
        uint value = 0;
        if (!SystemParametersInfoW(SpiGetWheelScrollLines, 0, ref value, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        return unchecked((int)value);
    }

    public void SetScrollLines(int lines)
    {
        var value = unchecked((uint)lines);
        if (!SystemParametersInfoW(SpiSetWheelScrollLines, value, IntPtr.Zero, 0))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, ref uint value, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint action, uint parameter, IntPtr value, uint flags);
}

internal sealed record HapticBrowserModeTarget(
    RazerHidDeviceConnection Connection,
    MouseHapticBrowserModeProfile Settings);

/// <summary>
/// Applies the 00A7/763 foreground policy: matched applications enable Hapticore
/// browser mode and, when high-resolution scrolling is selected, temporarily use
/// one wheel line per notch. Leaving the list restores the original Windows value
/// and disables browser mode. Every hardware change uses the service's verified
/// write/read-back/rollback path.
/// </summary>
internal sealed class RazerHapticBrowserModeRuntime : IDisposable
{
    private readonly RazerHidDeviceService _service;
    private readonly IWheelScrollLinesSettings _wheelLines;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int? _originalScrollLines;
    private bool _disposed;

    public RazerHapticBrowserModeRuntime(
        RazerHidDeviceService service,
        IWheelScrollLinesSettings? wheelLines = null)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _wheelLines = wheelLines ?? new WindowsWheelScrollLinesSettings();
    }

    public async Task ApplyAsync(
        IReadOnlyList<HapticBrowserModeTarget> targets,
        string? foregroundExecutablePath,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ApplyCoreAsync(targets, foregroundExecutablePath, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task RestoreAsync(
        IReadOnlyList<HapticBrowserModeTarget> targets,
        CancellationToken cancellationToken = default)
    {
        if (_disposed)
        {
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var disabled = targets.Select(target => new HapticBrowserModeTarget(
                target.Connection,
                new MouseHapticBrowserModeProfile
                {
                    Enabled = false,
                    HighResolutionScrolling = target.Settings.HighResolutionScrolling,
                    ApplicationPaths = [.. target.Settings.ApplicationPaths],
                })).ToArray();
            await ApplyCoreAsync(disabled, null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is not OperationCanceledException &&
            exception is IOException or InvalidOperationException or NotSupportedException or
                System.ComponentModel.Win32Exception or RazerCommandRejectedException or
                RazerDeviceTimeoutException or RazerReportMismatchException)
        {
            // Restoring is best effort during shutdown and device removal.
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ApplyCoreAsync(
        IReadOnlyList<HapticBrowserModeTarget> targets,
        string? foregroundExecutablePath,
        CancellationToken cancellationToken)
    {
        var eligible = targets
            .Where(target => target.Connection.IsReady &&
                RazerHidDeviceService.SupportsHapticCurve(target.Connection.Definition.ProductId) &&
                target.Connection.Capabilities.Contains(RazerHidBackendCapability.HapticBrowserModeRead) &&
                target.Connection.Capabilities.Contains(RazerHidBackendCapability.HapticBrowserModeWrite))
            .Select(target => new
            {
                Target = target,
                Matched = target.Settings.Enabled && target.Settings.ApplicationPaths.Any(path =>
                    MouseApplicationIdentity.Matches(path, foregroundExecutablePath)),
            })
            .ToArray();

        var wantsSingleLine = eligible.Any(item => item.Matched && item.Target.Settings.HighResolutionScrolling);
        var wheelChanged = false;
        var modesChanged = new List<(RazerHidDeviceConnection Connection, bool Previous)>();
        try
        {
            if (wantsSingleLine)
            {
                var currentLines = _wheelLines.GetScrollLines();
                if (currentLines != 1)
                {
                    _originalScrollLines ??= currentLines;
                    _wheelLines.SetScrollLines(1);
                    wheelChanged = true;
                }
            }
            else if (_originalScrollLines is { } originalLines)
            {
                if (_wheelLines.GetScrollLines() == 1)
                {
                    _wheelLines.SetScrollLines(originalLines);
                }
                _originalScrollLines = null;
            }

            foreach (var item in eligible)
            {
                var connection = item.Target.Connection;
                var desired = item.Matched;
                await _service.RunExclusiveAsync(connection, async token =>
                {
                    var previous = await _service.GetHapticScrollBrowserModeAsync(
                        connection, token).ConfigureAwait(false);
                    if (previous.Enabled == desired)
                    {
                        return;
                    }

                    modesChanged.Add((connection, previous.Enabled));
                    await _service.SetHapticScrollBrowserModeAsync(connection, desired, token).ConfigureAwait(false);
                }, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            foreach (var (connection, previous) in modesChanged.AsEnumerable().Reverse())
            {
                try
                {
                    await _service.RunExclusiveAsync(connection,
                        token => _service.SetHapticScrollBrowserModeAsync(connection, previous, token),
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch
                {
                    // Preserve the original failure; each setter already restores its own rollback.
                }
            }

            if (wheelChanged && _originalScrollLines is { } restoreLines)
            {
                try
                {
                    if (_wheelLines.GetScrollLines() == 1)
                    {
                        _wheelLines.SetScrollLines(restoreLines);
                    }
                    _originalScrollLines = null;
                }
                catch
                {
                    // Preserve the original hardware failure and retry on the next pass.
                }
            }

            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_originalScrollLines is { } originalLines)
        {
            try
            {
                if (_wheelLines.GetScrollLines() == 1)
                {
                    _wheelLines.SetScrollLines(originalLines);
                }
            }
            catch
            {
                // Shutdown cannot block on Windows settings restoration failure.
            }
            _originalScrollLines = null;
        }
        _gate.Dispose();
    }
}
