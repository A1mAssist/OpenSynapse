using OpenSynapse.Core.Macros;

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
    private bool _useElevated;
    private bool _agentReached;
    private bool _needsAgentRelease;
    private long _probedEpoch;
    private long _nextProbeAt;

    public ElevatedMacroInputSink(ElevatedMacroClient client) : this(client, new WindowsMacroInputSink())
    {
    }

    internal ElevatedMacroInputSink(ElevatedMacroClient client, IMacroInputSink direct)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _direct = direct ?? throw new ArgumentNullException(nameof(direct));
    }

    /// <summary>
    /// True when events are currently routed through the elevated agent.
    /// </summary>
    public bool IsElevated => _useElevated;

    /// <summary>
    /// Probes the agent once. A failed probe keeps the direct path, so the
    /// app never blocks on a missing agent.
    /// </summary>
    public Task<bool> TryEnableAsync(CancellationToken cancellationToken = default) =>
        TryEnableCoreAsync(cancellationToken);

    private async Task<bool> TryEnableCoreAsync(
        CancellationToken cancellationToken,
        TimeSpan? timeout = null)
    {
        _probedEpoch = MacroPlaybackEpoch.Current;
        var elevated = await _client.IsElevatedAsync(cancellationToken, timeout)
            .ConfigureAwait(false);
        if (!elevated)
        {
            _useElevated = false;
            _nextProbeAt = Environment.TickCount64 + 30_000;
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
                _useElevated = false;
                _nextProbeAt = Environment.TickCount64 + 30_000;
                return false;
            }

            _needsAgentRelease = false;
        }

        _useElevated = true;
        _nextProbeAt = 0;
        return true;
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
            _useElevated = false;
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

            _useElevated = false;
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

            _useElevated = false;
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
            _useElevated = false;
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
        if (epoch == _probedEpoch)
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
