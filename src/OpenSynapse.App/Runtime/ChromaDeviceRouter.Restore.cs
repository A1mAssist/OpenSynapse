using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.Runtime;

internal sealed partial class ChromaDeviceRouter
{
    // A static SDK effect may be sent only once. Reuse its queue, never start a new owner.
    internal async Task RepaintKeyboardAsync(string instanceId)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var (id, queue) in _frameQueues)
                if (FindHid(id) is { } target &&
                    StringComparer.OrdinalIgnoreCase.Equals(target.InstanceId, instanceId))
                    queue.RepaintLatest();
        }
        finally { _gate.Release(); }
    }

    // Keep the user's hardware write behind any in-flight frame and retire only its baseline.
    internal async Task ApplyHidLightingSettingsAsync(
        string instanceId, Func<Task> apply, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_frameQueues.Remove(instanceId, out var queue))
                await queue.StopAsync();
            await RestoreHidAsync(cancellationToken, instanceId);
            ForgetFrameState(instanceId);
            await apply();
            ForgetHidBaseline(instanceId);
            SetOutputError(instanceId, null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Stops queued frames and optionally restores each target's original effect.</summary>
    internal async Task RestoreAsync(CancellationToken cancellationToken = default, bool restoreLighting = true)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _restoring = true;
            Interlocked.Increment(ref _sessionVersion);
            await StopFrameQueuesAsync().ConfigureAwait(false);
            _diagnostic?.Invoke($"Chroma restore starting: touched={_touchedTargets.Count}.");
            if (restoreLighting)
            {
                await RestoreStandardAsync(cancellationToken).ConfigureAwait(false);
                await RestoreJolieAsync(cancellationToken).ConfigureAwait(false);
                await RestoreHidAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _lastFrames.Clear();
            _lastFrameAt.Clear();
            _lastColors.Clear();
            _lastColorAt.Clear();
            _baselineFailures.Clear();
            if (!restoreLighting)
            {
                _standardBaselines.Clear();
                _touchedTargets.Clear();
                _jolieBaselines.Clear();
                foreach (var id in _hidBaselineConnections.Keys) ForgetHidBaseline(id);
            }
            _customEffectPrepared.Clear();
            _jolieBaselines.Clear();
            _jolieBaselineAttempted.Clear();
            _joliePrepared.Clear();
            try
            {
                if (_makoService is not null)
                {
                    await _makoService.DisposeAsync().ConfigureAwait(false);
                    _makoService = null;
                    _makoPath = null;
                }
            }
            finally
            {
                _restoring = false;
                _gate.Release();
            }
        }
    }

    private async Task StopFrameQueuesAsync()
    {
        await Task.WhenAll(_frameQueues.Values.Select(queue => queue.StopAsync())).ConfigureAwait(false);
        foreach (var id in _frameQueues.Keys) SetOutputError(id, null);
        _frameQueues.Clear();
    }

    internal async Task RetryTargetAsync(string instanceId, CancellationToken cancellationToken = default)
    {
        Task<bool>? retry = null;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_restoring && _frameQueues.TryGetValue(instanceId, out var queue))
                retry = queue.RetryAsync(cancellationToken, () => ForgetFrameState(instanceId));
        }
        finally { _gate.Release(); }
        if (retry is not null) await retry.ConfigureAwait(false);
    }

    private async Task RestoreStandardAsync(CancellationToken cancellationToken)
    {
        foreach (var (instanceId, state) in _standardBaselines.ToArray())
        {
            if (state.Effect is not { } effect ||
                !_standardServices.TryGetValue(instanceId, out var service))
            {
                continue;
            }

            try
            {
                await service.SetEffectAsync(effect, state.Colors, cancellationToken).ConfigureAwait(false);
                if (state.BrightnessPercent is byte brightness)
                {
                    await service.SetBrightnessAsync(brightness, cancellationToken).ConfigureAwait(false);
                }
                _standardBaselines.TryRemove(instanceId, out _);
                _touchedTargets.TryRemove(instanceId, out _);
            }
            catch (Exception exception) when (IsDeviceFailure(exception))
            {
                _diagnostic?.Invoke($"Chroma restore for {instanceId} failed: {exception.Message}");
            }
        }

        // A wireless target can miss every baseline read and still receive frames.
        // Put it back on the firmware's own Spectrum effect instead of leaving the
        // last game frame (often black) on the LEDs.
        foreach (var instanceId in _touchedTargets.Keys)
        {
            if (_standardBaselines.ContainsKey(instanceId) ||
                !_standardServices.TryGetValue(instanceId, out var service))
            {
                continue;
            }

            try
            {
                await service.SetEffectAsync(
                    RazerChromaEffect.Spectrum, [], cancellationToken).ConfigureAwait(false);
                _touchedTargets.TryRemove(instanceId, out _);
                _diagnostic?.Invoke(
                    $"Chroma restore for {instanceId} used the Spectrum fallback.");
            }
            catch (Exception exception) when (IsDeviceFailure(exception))
            {
                _diagnostic?.Invoke($"Chroma restore for {instanceId} failed: {exception.Message}");
            }
        }
    }

    private Task RestoreJolieAsync(CancellationToken cancellationToken) =>
        RestoreJolieAsync(_jolieBaselines, _headsetConnections(),
            async (connection, token) => await EnsureMakoServiceAsync(connection, token).ConfigureAwait(false),
            _diagnostic, cancellationToken);

    internal static async Task RestoreJolieAsync(
        IReadOnlyDictionary<string, RazerChromaStandardState> baselines,
        IReadOnlyList<RazerHeadsetAudioConnection> connections,
        Func<RazerHeadsetAudioConnection, CancellationToken, Task<IRazerHeadsetLightingService>> openService,
        Action<string>? diagnostic,
        CancellationToken cancellationToken)
    {
        foreach (var (instanceId, state) in baselines.ToArray())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (state.Effect is not { } effect) continue;
            var connection = connections.FirstOrDefault(candidate =>
                candidate.Transport == RazerHeadsetAudioTransport.Jolie64 && candidate.HasControlInterface &&
                StringComparer.OrdinalIgnoreCase.Equals(candidate.DevicePath, instanceId));
            if (connection is null) continue;

            try
            {
                var service = await openService(connection, cancellationToken).ConfigureAwait(false);
                await service.SetEffectAsync(effect, state.Colors, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (IsDeviceFailure(exception) || exception is System.ComponentModel.Win32Exception)
            {
                diagnostic?.Invoke($"Chroma restore for {instanceId} failed: {exception.Message}");
            }
        }
    }

    private async Task RestoreHidAsync(CancellationToken cancellationToken, string? targetInstanceId = null)
    {
        if (_hid is null)
        {
            return;
        }

        foreach (var (instanceId, baseline) in _hidBaselines.ToArray())
        {
            if (targetInstanceId is not null &&
                !StringComparer.OrdinalIgnoreCase.Equals(instanceId, targetInstanceId)) continue;
            var connection = FindHid(instanceId);
            if (connection is null || !_hidBaselineConnections.TryGetValue(instanceId, out var original) ||
                original.IsDisconnected || !original.IsSameEndpoint(connection))
            {
                ForgetHidBaseline(instanceId);
                continue;
            }
            try
            {
                if (baseline is null)
                {
                    if (!await RazerHidLightingBaseline.ApplyExitEffectAsync(
                            _hid, connection, cancellationToken).ConfigureAwait(false))
                    {
                        throw new NotSupportedException("No Chroma exit effect is available.");
                    }
                    ForgetHidBaseline(instanceId);
                    SetOutputError(instanceId, null);
                    continue;
                }

                var failures = await baseline.RestoreAsync(_hid, connection, cancellationToken).ConfigureAwait(false);
                if (failures.Count != 0)
                    throw new InvalidOperationException("Chroma lighting restore failed.", new AggregateException(failures));
                ForgetHidBaseline(instanceId);
                SetOutputError(instanceId, null);
            }
            catch (Exception exception) when (RazerHidLightingBaseline.IsDeviceFailure(exception))
            {
                SetOutputError(instanceId, exception.Message);
                _diagnostic?.Invoke($"Chroma restore for {instanceId} failed: {exception.Message}");
            }
        }
    }

    private void ForgetHidBaseline(string id)
    {
        _hidBaselines.TryRemove(id, out _);
        _hidBaselineAttempted.TryRemove(id, out _);
        _hidBaselineConnections.TryRemove(id, out _);
        _touchedTargets.TryRemove(id, out _);
    }
}
