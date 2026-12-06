using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Lifecycle;

namespace OpenSynapse.Windows.Input;

/// <summary>
/// Routes macro output to the elevated agent when it is available, and to a
/// direct SendInput otherwise.
///
/// The elevated path is what lets a macro reach a window that runs at a higher
/// integrity level. The direct path stays as the fallback so a machine
/// without the scheduled task still plays macros normally.
/// </summary>
public sealed class ElevatedMacroInputSink : IMacroInputSink
{
    private static readonly TimeSpan CleanupTimeout = TimeSpan.FromMilliseconds(500);
    private readonly IMacroInputSink _direct;
    private readonly ElevatedMacroClient _client;
    private readonly Func<CancellationToken, Task<bool>>? _startAgent;
    private readonly Action<string>? _diagnostic;
    private readonly SemaphoreSlim _probeGate = new(1, 1);
    private bool _useElevated;
    private bool _agentReached;
    private bool _needsAgentRelease;
    private long _probedEpoch;
    private long _nextProbeAt;

    public ElevatedMacroInputSink(ElevatedMacroClient client, Action<string>? diagnostic = null)
        : this(client, new WindowsMacroInputSink(),
            token => StartAgentAsync(token, diagnostic), diagnostic)
    {
    }

    internal ElevatedMacroInputSink(ElevatedMacroClient client, IMacroInputSink direct,
        Func<CancellationToken, Task<bool>>? startAgent = null, Action<string>? diagnostic = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _direct = direct ?? throw new ArgumentNullException(nameof(direct));
        _startAgent = startAgent;
        _diagnostic = diagnostic;
    }

    /// <summary>
    /// True when events are currently routed through the elevated agent.
    /// </summary>
    public bool IsElevated => _useElevated;
    public event Action<bool>? AvailabilityChanged;

    private void SetElevated(bool value)
    {
        _useElevated = value;
        AvailabilityChanged?.Invoke(value);
    }

    /// <summary>
    /// Starts or repairs the agent when needed, while preserving direct input
    /// on machines without an elevated installation.
    /// </summary>
    public Task<bool> TryEnableAsync(CancellationToken cancellationToken = default) =>
        TryEnableCoreAsync(cancellationToken, force: true);

    private async Task<bool> TryEnableCoreAsync(
        CancellationToken cancellationToken,
        TimeSpan? timeout = null,
        bool force = false)
    {
        await _probeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_useElevated && !force) return true;
            if (!force && Environment.TickCount64 < _nextProbeAt) return false;
            return await EnableAgentAsync(cancellationToken, timeout).ConfigureAwait(false);
        }
        finally
        {
            _probeGate.Release();
        }
    }

    private async Task<bool> EnableAgentAsync(CancellationToken cancellationToken, TimeSpan? timeout)
    {
        _probedEpoch = MacroPlaybackEpoch.Current;
        var elevated = await _client.IsElevatedAsync(cancellationToken, timeout ?? CleanupTimeout)
            .ConfigureAwait(false);
        if (!elevated && _startAgent is not null)
        {
            try
            {
                _diagnostic?.Invoke("The elevated macro agent is not answering; starting it.");
                elevated = await _startAgent(cancellationToken).ConfigureAwait(false) &&
                    await _client.IsElevatedAsync(cancellationToken, TimeSpan.FromSeconds(5))
                        .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidOperationException or
                UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception or
                System.ServiceProcess.TimeoutException)
            {
                _diagnostic?.Invoke($"The elevated macro agent could not be started: {exception.Message}");
            }
        }
        if (!elevated)
        {
            SetElevated(false);
            _nextProbeAt = Environment.TickCount64 + 30_000;
            _diagnostic?.Invoke("No elevated macro agent is available; ordinary-window input remains enabled.");
            return false;
        }

        _agentReached = true;
        if (_needsAgentRelease)
        {
            // The previous failure may have left keys down. Do not resume
            // routed input until the agent confirms it released them.
            var released = await _client.ReleaseAllAsync(CancellationToken.None, CleanupTimeout)
                .ConfigureAwait(false);
            if (released?.Ok != true)
            {
                SetElevated(false);
                _nextProbeAt = Environment.TickCount64 + 30_000;
                return false;
            }

            _needsAgentRelease = false;
        }

        SetElevated(true);
        _nextProbeAt = 0;
        _diagnostic?.Invoke("The elevated macro agent is active.");
        return true;
    }

    private static async Task<bool> StartAgentAsync(CancellationToken cancellationToken, Action<string>? diagnostic)
    {
        using var serviceTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        serviceTimeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            if (await OpenSynapseServiceClient.TryEnsureMacroAgentAsync(serviceTimeout.Token, diagnostic)
                    .ConfigureAwait(false)) return true;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            diagnostic?.Invoke("The macro agent service request timed out; trying the registered task.");
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or
            UnauthorizedAccessException or TimeoutException or System.ComponentModel.Win32Exception or
            System.ServiceProcess.TimeoutException)
        {
            diagnostic?.Invoke($"The macro agent service request failed: {exception.Message}");
        }

        // An existing highest-run-level task also works when the machine service is unavailable.
        return await Task.Run(() => ElevatedMacroTaskInstaller.TryStart(diagnostic), cancellationToken)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task SendAsync(MacroStep step, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(step);
        if (step.Kind == MacroStepKind.Delay)
        {
            return;
        }

        await ProbeForPlaybackAsync(cancellationToken).ConfigureAwait(false);
        if (_useElevated && step.Input is { } input)
        {
            if (input.Kind is MacroInputKind.NagaSideButton or MacroInputKind.DeviceButton or
                MacroInputKind.RazerKey)
            {
                // Device-scoped events have no keyboard representation, so
                // they cannot be replayed through the agent.
                await _direct.SendAsync(step, cancellationToken).ConfigureAwait(false);
                return;
            }

            var response = await _client.SendInputAsync(input, step.IsDown, cancellationToken)
                .ConfigureAwait(false);
            if (response?.Ok == true)
            {
                return;
            }

            // The agent stopped answering. Release whatever it still holds
            // before the direct path takes over, because the request may have
            // executed without its response arriving.
            SetElevated(false);
            _needsAgentRelease = true;
            _nextProbeAt = 0;
            await ReleaseAgentStateAsync().ConfigureAwait(false);
        }

        await _direct.SendAsync(step, cancellationToken).ConfigureAwait(false);
    }

    public async Task SendTextAsync(string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        await ProbeForPlaybackAsync(cancellationToken).ConfigureAwait(false);
        if (_useElevated)
        {
            var response = await _client.SendTextAsync(text, cancellationToken).ConfigureAwait(false);
            if (response?.Ok == true)
            {
                return;
            }

            SetElevated(false);
            _needsAgentRelease = true;
            _nextProbeAt = 0;
            await ReleaseAgentStateAsync().ConfigureAwait(false);

            // Text is not idempotent: the agent may have typed it before the
            // response was lost. Replaying it through the direct path could
            // duplicate the text, so stop this playback instead.
            throw new IOException(
                "The elevated macro agent stopped responding; text input was stopped to avoid a duplicate replay.");
        }

        await _direct.SendTextAsync(text, cancellationToken).ConfigureAwait(false);
    }

    public async Task SendMouseMoveAsync(
        MacroMouseMoveMode mode,
        int x,
        int y,
        CancellationToken cancellationToken = default)
    {
        await ProbeForPlaybackAsync(cancellationToken).ConfigureAwait(false);
        if (_useElevated)
        {
            var response = await _client.SendMouseMoveAsync(mode, x, y, cancellationToken)
                .ConfigureAwait(false);
            if (response?.Ok == true)
            {
                return;
            }

            SetElevated(false);
            _needsAgentRelease = true;
            _nextProbeAt = 0;
            await ReleaseAgentStateAsync().ConfigureAwait(false);
        }

        await _direct.SendMouseMoveAsync(mode, x, y, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Releases every key the agent still holds down.
    ///
    /// The app releases its own pressed keys when a macro stops, but the
    /// agent outlives a single playback. A macro that was interrupted while a
    /// key was down would otherwise leave that key stuck on the desktop.
    /// </summary>
    public async Task ReleaseAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_agentReached)
        {
            return;
        }

        var response = await _client.ReleaseAllAsync(cancellationToken).ConfigureAwait(false);
        if (response?.Ok == true)
        {
            _needsAgentRelease = false;
        }
        else
        {
            SetElevated(false);
            _needsAgentRelease = true;
            _nextProbeAt = 0;
        }
    }

    private async Task ReleaseAgentStateAsync()
    {
        if (!_agentReached)
        {
            _needsAgentRelease = false;
            return;
        }

        var response = await _client.ReleaseAllAsync(CancellationToken.None, CleanupTimeout)
            .ConfigureAwait(false);
        if (response?.Ok == true)
        {
            _needsAgentRelease = false;
        }
    }

    private async Task ProbeForPlaybackAsync(CancellationToken cancellationToken)
    {
        var epoch = MacroPlaybackEpoch.Current;
        if (epoch == _probedEpoch && _probeGate.CurrentCount != 0)
        {
            return;
        }

        _probedEpoch = epoch;
        if (_useElevated || Environment.TickCount64 < _nextProbeAt)
        {
            return;
        }

        // The agent answered before and then timed out. Give it a short chance
        // to recover on the next playback instead of staying on the direct path
        // for the rest of the process lifetime.
        await TryEnableCoreAsync(cancellationToken, CleanupTimeout).ConfigureAwait(false);
    }
}
