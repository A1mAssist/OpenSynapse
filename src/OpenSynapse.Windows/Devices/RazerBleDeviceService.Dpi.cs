using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerBleDeviceService
{
    private byte? _activeDpiProfileId;
    private long? _requestedProfileConnection;
    private bool _singleDpiProfile;
    private bool _multipleDpiProfiles;
    private long? _dpiVersion;
    private string? _lastDpiReplaySkip;
    private (byte Profile, RazerBleDpiStages Table, (int X, int Y) Value)? _sentDpi;
    private readonly SemaphoreSlim _dpiGate = new(1, 1);

    internal long? DpiConnection => _session.ConnectionVersion;
    internal bool DpiReadUnsupported { get; private set; }
    internal bool DpiWriteUnsupported { get; private set; }
    internal bool DpiStagesWriteUnsupported { get; private set; }

    private long CaptureDpiConnection()
    {
        var connection = DpiConnection ?? throw new IOException("The BLE mouse is disconnected.");
        if (_dpiVersion != connection)
        {
            _dpiVersion = connection;
            _lastDpiReplaySkip = null;
            _sentDpi = null;
            _activeDpiProfileId = null;
            _singleDpiProfile = DpiReadUnsupported = DpiWriteUnsupported = DpiStagesWriteUnsupported = false;
        }
        return connection;
    }

    private void CheckDpiConnection(long connection)
    {
        if (DpiConnection != connection) throw new OperationCanceledException("The BLE connection changed.");
    }

    internal (int X, int Y)? SentDpi(byte profileId, RazerBleDpiStages stages) =>
        _dpiVersion == DpiConnection && _sentDpi is { } sent && sent.Profile == profileId &&
        DpiStagesEqual(sent.Table, stages) ? sent.Value : null;

    internal void InvalidateDpiAcknowledgement() => _sentDpi = null;

    private RazerBleProfileState ObserveDpiProfiles(RazerBleProfileState profiles)
    {
        _multipleDpiProfiles = profiles.Ids.Count > 1;
        return profiles;
    }

    // Do not reuse a mapping selection from a previous GATT connection. When firmware
    // exposes several slots its hardware button may also change the destination.
    private byte? SelectedDpiProfile => _mappingSessionProfile.Value ??
        (!_multipleDpiProfiles && _requestedProfileConnection == DpiConnection ? _requestedMappingProfile : null);
    public byte DpiProfileId => SelectedDpiProfile ?? _activeDpiProfileId ?? 1;

    public async Task<byte> ResolveDpiProfileIdAsync(CancellationToken cancellationToken = default)
    {
        var connection = CaptureDpiConnection();
        if (SelectedDpiProfile is { } profileId)
        {
            ValidateDpiProfile(profileId);
            return profileId;
        }

        if (_singleDpiProfile && !_multipleDpiProfiles) return 1;
        var response = await _session.SendAsync(RazerBleProtocol30.CreateGetActiveProfileId,
            "get dpi profile", cancellationToken).ConfigureAwait(false);
        // Single-profile firmware can omit OBM discovery; Synapse's DPI task runner uses profile 1.
        CheckDpiConnection(connection);
        if (response.IsUnsupported && !_multipleDpiProfiles)
        {
            _singleDpiProfile = true;
            return (_activeDpiProfileId = 1).Value;
        }
        EnsureSuccess(response, "get dpi profile");
        var active = RazerBleProtocol30.ReadActiveProfileId(response);
        if (active == 0)
            throw new InvalidOperationException("The BLE device returned an invalid DPI onboard profile.");
        _activeDpiProfileId = active;
        return active;
    }

    public async Task<(int X, int Y, int Z)> ReadDpiAsync(CancellationToken cancellationToken = default) =>
        await ReadDpiAsync(await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<(int X, int Y, int Z)> ReadDpiAsync(byte profileId, CancellationToken cancellationToken = default)
    {
        ValidateDpiProfile(profileId);
        var connection = CaptureDpiConnection();
        if (DpiReadUnsupported) throw new NotSupportedException("The BLE device does not support get dpi.");
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpi(transaction, profileId),
            "get dpi", cancellationToken).ConfigureAwait(false);
        CheckDpiConnection(connection);
        DpiReadUnsupported = response.IsUnsupported;
        EnsureSuccess(response, "get dpi");
        var dpi = RazerBleProtocol30.ReadDpi(response);
        if (dpi.X == 0 || dpi.Y == 0) throw new InvalidOperationException("The BLE device reported an invalid DPI.");
        return dpi;
    }

    internal async Task<(int X, int Y)?> ReadLiveDpiAsync(byte profileId, CancellationToken token)
    {
        if (DpiReadUnsupported && _dpiVersion == DpiConnection) return null;
        try
        {
            var dpi = await ReadDpiAsync(profileId, token).ConfigureAwait(false);
            return (dpi.X, dpi.Y);
        }
        catch (NotSupportedException) when (DpiReadUnsupported) { return null; }
    }

    public async Task<(int X, int Y)> SetDpiAsync(int x, int y, CancellationToken cancellationToken = default) =>
        await SetDpiAsync(x, y, await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<(int X, int Y)> SetDpiAsync(int x, int y, byte profileId,
        CancellationToken cancellationToken = default)
    {
        await ApplyDpiSettingsAsync(profileId, null, (x, y), "direct", null, cancellationToken,
            requireReadback: true).ConfigureAwait(false);
        return (x, y);
    }

    public async Task<RazerBleDpiStages> ReadDpiStagesAsync(CancellationToken cancellationToken = default) =>
        await ReadDpiStagesAsync(await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<RazerBleDpiStages> ReadDpiStagesAsync(byte profileId,
        CancellationToken cancellationToken = default)
    {
        ValidateDpiProfile(profileId);
        var connection = CaptureDpiConnection();
        var response = await _session.SendAsync(
            transaction => RazerBleProtocol30.CreateGetDpiStages(transaction, profileId),
            "get dpi stages", cancellationToken).ConfigureAwait(false);
        CheckDpiConnection(connection);
        EnsureSuccess(response, "get dpi stages");
        var stages = RazerBleProtocol30.ReadDpiStages(response);
        if (stages.Stages.Any(stage => stage.X == 0 || stage.Y == 0))
            throw new InvalidOperationException("The BLE device reported an invalid DPI stage.");
        if (SentDpi(profileId, stages) is null) _sentDpi = null;
        return stages;
    }

    public async Task<RazerBleDpiStages> SetDpiStagesAsync(RazerBleDpiStages state,
        CancellationToken cancellationToken = default) =>
        await SetDpiStagesAsync(state, await ResolveDpiProfileIdAsync(cancellationToken).ConfigureAwait(false),
            cancellationToken).ConfigureAwait(false);

    public async Task<RazerBleDpiStages> SetDpiStagesAsync(RazerBleDpiStages state, byte profileId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        state = state with { Stages = state.Stages.ToArray() };
        await ApplyDpiSettingsAsync(profileId, state, null, "table", null, cancellationToken).ConfigureAwait(false);
        return state;
    }

    internal readonly record struct DpiResult(bool WroteTable, bool WroteLive, bool LiveVerified, bool Skipped = false);

    // Protocol 30 has separate table and sensitivity commands. Keep the old table and live
    // value until both commands and the optional profile save succeed.
    internal async Task<DpiResult> ApplyDpiSettingsAsync(byte profileId, RazerBleDpiStages? stages,
        (int X, int Y)? dpi, string source, Func<CancellationToken, Task>? persist, CancellationToken token,
        bool requireReadback = false, bool skipMatching = false, bool wake = false, Func<bool>? targetMatches = null)
    {
        using var maintenance = _session.EnterOperation();
        var connection = CaptureDpiConnection();
        ValidateDpiProfile(profileId);
        if (stages is not null)
        {
            _ = RazerBleProtocol30.CreateSetDpiStages(0, profileId, stages);
            if (stages.Stages.Any(stage => stage.X < 1 || stage.Y < 1))
                throw new ArgumentOutOfRangeException(nameof(stages));
        }
        if (dpi is { } desired) _ = RazerBleProtocol30.CreateSetDpi(0, desired.X, desired.Y, profileId);
        var tableAttempted = false;
        var liveAttempted = false;
        await _dpiGate.WaitAsync(token);
        try
        {
            CheckTarget();
            var previous = stages is null ? null : await ReadDpiStagesAsync(profileId, token);
            if (wake && stages is not null && previous!.ActiveStage != stages.ActiveStage &&
                previous.Stages.SequenceEqual(stages.Stages))
            {
                LogDpi($"source={source} slot={profileId} active={previous.ActiveStage} replay=skipped reason=physical-stage");
                return new(false, false, false, Skipped: true);
            }
            var live = dpi is null ? null : await ReadLiveDpiAsync(profileId, token);
            if (dpi is not null && live is null)
            {
                if (requireReadback) throw new NotSupportedException("BLE DPI readback is unavailable.");
                previous ??= await ReadDpiStagesAsync(profileId, token);
            }
            var active = previous is null ? null : previous.Stages[previous.ActiveStage - 1];
            var priorSent = previous is null ? null : SentDpi(profileId, previous);
            (int X, int Y)? original = live ?? priorSent;
            if (original is null && active is not null) original = (active.X, active.Y);
            var writeTable = stages is not null && (!skipMatching || !DpiStagesEqual(previous!, stages));
            var writeLive = dpi is not null && (!skipMatching || writeTable ||
                (!wake || live.HasValue) && dpi != (live ?? priorSent));
            if ((writeTable && DpiStagesWriteUnsupported) || (writeLive && DpiWriteUnsupported))
                throw new NotSupportedException("The BLE device does not support the requested DPI write.");
            if (writeTable || writeLive) await CheckSlotAsync();
            CheckTarget();
            try
            {
                if (writeTable) await WriteTableAsync(stages!, token);
                if (writeTable && writeLive) await CheckSlotAsync();
                CheckTarget();
                if (writeLive) await WriteLiveAsync(dpi!.Value, token);
                if (writeTable || writeLive) await CheckSlotAsync();
                CheckTarget();
                if (persist is not null) await persist(token);
                if (writeLive && live is null) _sentDpi = (profileId, (stages ?? previous)!, dpi!.Value);
                var table = stages ?? previous;
                var row = table?.Stages[table.ActiveStage - 1];
                var outcome = writeTable || writeLive
                    ? $"tableWrite={writeTable} tableVerified={writeTable} liveWrite={writeLive} liveVerified={live is not null}"
                    : dpi.HasValue && original != dpi ? "replay=skipped reason=no-live-readback" : "replay=skipped reason=unchanged";
                LogDpi($"source={source} slot={profileId} active={table?.ActiveStage} stages={table?.Stages.Count} " +
                    $"x={dpi?.X ?? row?.X} y={dpi?.Y ?? row?.Y} {outcome}");
                return new(writeTable, writeLive, live is not null);
            }
            catch (Exception error)
            {
                var restoreTable = tableAttempted && !DpiStagesWriteUnsupported;
                var restoreLive = liveAttempted && !DpiWriteUnsupported;
                if (connection != DpiConnection || (!restoreTable && !restoreLive)) throw;
                try
                {
                    // Cancellation during readback does not undo the preceding write.
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    if (restoreTable) await WriteTableAsync(previous!, cleanup.Token);
                    if (restoreLive && original is { } value) await WriteLiveAsync(value, cleanup.Token);
                    if (priorSent is { } sent) _sentDpi = (profileId, previous!, sent);
                }
                catch (Exception rollback)
                {
                    throw new IOException($"{error.Message} The previous BLE DPI settings could not be restored: {rollback.Message}",
                        new AggregateException(error, rollback));
                }
                if (error is InvalidOperationException && (!restoreLive || live.HasValue && !DpiReadUnsupported))
                    throw new InvalidOperationException($"{error.Message} The previous BLE DPI settings were restored.", error);
                throw;
            }
        }
        catch (Exception error)
        {
            LogDpi($"source={source} slot={profileId} active={stages?.ActiveStage} stages={stages?.Stages.Count} " +
                $"x={dpi?.X} y={dpi?.Y} failed={error.Message}");
            throw;
        }
        finally { _dpiGate.Release(); }

        async Task CheckSlotAsync()
        {
            if (_multipleDpiProfiles && targetMatches is not null && await ResolveDpiProfileIdAsync(token) != profileId)
                throw new OperationCanceledException("The active BLE onboard profile changed.");
        }

        void CheckTarget()
        {
            token.ThrowIfCancellationRequested();
            CheckDpiConnection(connection);
            if (targetMatches?.Invoke() == false) throw new OperationCanceledException();
        }

        async Task WriteTableAsync(RazerBleDpiStages table, CancellationToken ct)
        {
            var response = await _session.SendAsync(id =>
            {
                CheckDpiConnection(connection);
                tableAttempted = true;
                return RazerBleProtocol30.CreateSetDpiStages(id, profileId, table);
            }, "set dpi stages", ct);
            CheckDpiConnection(connection);
            DpiStagesWriteUnsupported = response.IsUnsupported;
            EnsureSuccess(response, "set dpi stages");
            if (!DpiStagesEqual(await ReadDpiStagesAsync(profileId, ct), table))
                throw new InvalidOperationException("The device kept a different DPI stage table.");
        }

        async Task WriteLiveAsync((int X, int Y) value, CancellationToken ct)
        {
            var response = await _session.SendAsync(id =>
            {
                CheckDpiConnection(connection);
                liveAttempted = true;
                return RazerBleProtocol30.CreateSetDpi(id, value.X, value.Y, profileId);
            }, "set dpi", ct);
            CheckDpiConnection(connection);
            DpiWriteUnsupported = response.IsUnsupported;
            EnsureSuccess(response, "set dpi");
            if (DpiReadUnsupported) return;
            var applied = await ReadDpiAsync(profileId, ct);
            if ((applied.X, applied.Y) != value)
                throw new InvalidOperationException($"The device kept {applied.X}x{applied.Y} instead of {value.X}x{value.Y}.");
        }
    }

    internal void LogDpi(string message)
    {
        if (_lastDpiReplaySkip == message) return;
        _lastDpiReplaySkip = message.Contains("replay=skipped", StringComparison.Ordinal) ? message : null;
        _diagnostic?.Invoke($"[dpi] pid={_productId:X4} connection=ble instance={_session.InstanceId} {message}");
    }

    private static void ValidateDpiProfile(byte profileId)
    {
        if (profileId == 0)
            throw new ArgumentOutOfRangeException(nameof(profileId), "DPI requires an onboard profile.");
    }
}
