using System.ComponentModel;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.Windows.DevicePacks;

/// <summary>One connection generation. Callers resume on the owning dispatcher; readers run native I/O off it.</summary>
internal sealed class PackMouseSession : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _serial = new(1, 1);
    private readonly Action<string> _log;
    private readonly IPackMouseReader _reader;
    private Task _request = Task.CompletedTask;
    private string? _lastReadError;
    private bool _uncertain;

    internal PackMouseSession(DevicePack pack, PackEndpoint endpoint, long generation, Action<string> log)
    {
        Pack = pack;
        Endpoint = endpoint;
        Generation = generation;
        _reader = endpoint.Open();
#if DEBUG
        if (_reader is FixtureMouse && !Core.Storage.LightingHardwareControlPolicy.IsDisabled &&
            pack.Matches is [{ Model: "spectrum" }] && FixtureMouse.Supports(pack) && endpoint.Device.InstanceId is { } instance)
            Light = new(pack.Lighting!, instance);
#endif
        var caps = pack.Capabilities;
#if DEBUG
        if (ReportReplay) caps = caps with { WriteDpi = caps.CurrentDpi, VolatileDpi = true };
#endif
        Capabilities = caps with
        {
            StageSwitch = caps.StageSwitch switch
            {
                PackStageSwitch.WriteTable when _reader is IPackTableWriter => PackStageSwitch.WriteTable,
                PackStageSwitch.TableThenCurrent when _reader is IPackTableWriter and IPackDpiWriter &&
                    caps.CurrentDpi is not null && caps.WriteDpi is not null => PackStageSwitch.TableThenCurrent,
                PackStageSwitch.DedicatedCommand when _reader is IPackStageSelector => PackStageSwitch.DedicatedCommand,
                _ => PackStageSwitch.None,
            },
            PollingRates = _reader is IPackPollingWriter ? caps.PollingRates : [],
            WriteDpi = _reader is IPackDpiWriter ? caps.WriteDpi : null,
        };
        _log = log;
        WriteLog("connect");
    }

    internal DevicePack Pack { get; }
    internal PackLightPort? Light { get; }
    internal PackCapabilities Capabilities { get; }
    internal PackEndpoint Endpoint { get; }
#if DEBUG
    internal FixtureMouse? Fixture => _reader as FixtureMouse;
    internal SelectorMouse? Selector => _reader as SelectorMouse;
    internal bool ReportReplay => _reader is ReportReplayMouse;
#endif
    internal DeviceDescriptor Device => Endpoint.Device;
    internal long Generation { get; }
    internal PackMouseState State { get; private set; } = new();
    internal bool Closed => _lifetime.IsCancellationRequested;
    internal bool Uncertain => _uncertain;
    internal bool RestorePending { get; set; } = true;
    internal CancellationToken Lifetime => _lifetime.Token;
    internal bool Writable => !Closed && Device.Access == DeviceAccessState.Available && Device.InstanceId is { Length: > 0 } &&
        (Capabilities.CanSwitchStage || Capabilities.PollingRates.Count != 0 || Capabilities.WriteDpi is not null || Light is not null);
    internal event Action? Changed;
    internal Task Drained { get; private set; } = Task.CompletedTask;
    internal string? Error { get; private set; }

    private void WriteLog(string text) => _log($"{Pack.Id}@{Pack.Version} {Pack.ProtocolId}/{Pack.ProtocolMajor} " +
        $"{Device.VendorId:X4}:{Device.ProductId:X4} session={Generation} " +
        (Endpoint.ReadConstraint is { } constraint ? constraint + " " : "") + text);

    private async Task<PackMouseState> ReadCoreAsync(CancellationToken token, CancellationToken? deadline = null)
    {
        var request = _reader.ReadAsync(token);
        _request = request;
        // Navigation cancels the reader, but the next operation must not reuse its handles until it drains.
        var raw = await request.WaitAsync(deadline ?? token);
        token.ThrowIfCancellationRequested();
        var caps = Capabilities;
        var state = new PackMouseState(
            caps.BatteryUnit == PackBatteryUnit.Percent && raw.BatteryPercent is >= 0 and <= 100 ? raw.BatteryPercent : null,
            caps.Battery ? raw.Charging : null,
            caps.Stages is { } range && raw.Stages is { } table && table.Fits(range) ? table : null,
            caps.PollingRate && raw.PollingRate is > 0 ? raw.PollingRate : null,
            raw.CurrentDpi is { } dpi && caps.CurrentDpi?.Accepts(dpi.X, dpi.Y) == true ? dpi : null,
            ChargeLevel: caps.BatteryUnit == PackBatteryUnit.Level && raw.ChargeLevel is { } level && Enum.IsDefined(level) ? level : null,
            Slot: raw.Slot);
        if (state is { Stages: null, CurrentDpi: null, PollingRate: null, HasBatteryReading: false }) throw new InvalidDataException("empty");
        return state;
    }

    internal async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        // Do not queue polls behind an edit or a slow device.
        if (Closed || cancellationToken.IsCancellationRequested || !_serial.Wait(0)) return;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
        using var read = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token, cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var started = Environment.TickCount64;
        try
        {
            var before = State;
            State = await ReadCoreAsync(read.Token, timeout.Token);
            _uncertain = false;
            var caps = Capabilities;
            Error = caps.Stages is not null && State.Stages is null || caps.PollingRate && State.PollingRate is null ||
                caps.CurrentDpi is not null && State.CurrentDpi is null ||
                caps.Battery && !State.HasBatteryReading ? "PackReadFailed" :
                Error == "PackAck" && before.Slot == State.Slot ? "PackAck" : null;
            if (_lastReadError != Error || before.Stages?.ActiveStage != State.Stages?.ActiveStage || before.CurrentDpi != State.CurrentDpi ||
                before.PollingRate != State.PollingRate || before.BatteryPercent != State.BatteryPercent || before.ChargeLevel != State.ChargeLevel)
                WriteLog($"read stage={State.Stages?.ActiveStage} dpi={State.CurrentDpi} rate={State.PollingRate} " +
                    $"battery={State.BatteryPercent?.ToString() ?? State.ChargeLevel?.ToString()} {Environment.TickCount64 - started}ms {Error}");
            _lastReadError = Error;
        }
        catch (Exception e) when (cancellationToken.IsCancellationRequested && !timeout.IsCancellationRequested &&
            e is OperationCanceledException or Win32Exception { NativeErrorCode: 995 })
        {
            return;
        }
        catch (Exception e) when (IsIoFailure(e))
        {
            if (Closed) return;
            _uncertain = true;
            Error = e switch
            {
                TimeoutException => "PackReadTimeout",
                _ when timeout.IsCancellationRequested => "PackReadTimeout",
                UnauthorizedAccessException or Win32Exception { NativeErrorCode: 5 or 32 } => "PackAccessDenied",
                InvalidDataException { Message: "profile.slot" } => "PackWrongSlot",
                InvalidDataException { Message: "firmware.version" or "feature.identity" or "feature.collection" or "config.sensor" } => "PackUnsupportedDevice",
                _ when Device.Access == DeviceAccessState.BusyOrUnavailable => "PackBusy",
                _ => "PackReadFailed",
            };
            if (Error is "PackWrongSlot" or "PackUnsupportedDevice") State = new();
            if (Error != _lastReadError) WriteLog($"read failed={e.GetType().Name} reason={Error} {Environment.TickCount64 - started}ms");
            _lastReadError = Error;
            if (timeout.IsCancellationRequested || e is ObjectDisposedException or TimeoutException ||
                Error is "PackUnsupportedDevice" or "PackAccessDenied") Dispose();
        }
        finally { _serial.Release(); }
        Changed?.Invoke();
    }

    internal async Task<ProfileSettingApplyResult> ApplyAsync(PackStageTable? table, int? rate,
        string source, Func<bool> current, CancellationToken cancellationToken, (int X, int Y)? dpi = null)
    {
        var key = table is not null ? CapabilityIds.DpiStagesSet : dpi.HasValue ? CapabilityIds.CurrentDpiSet : CapabilityIds.PollingRateSet;
        ProfileSettingApplyResult Fail(string code) => new(key, ProfileSettingApplyStatus.Failed, code) { Changed = false };
        var caps = Capabilities;
        var sync = table is not null && caps.StageSwitch == PackStageSwitch.TableThenCurrent;
        if (!Writable || (table is null && rate is null && dpi is null) || rate.HasValue && (table is not null || dpi.HasValue) ||
            table is not null && dpi is not null && !sync ||
            table is not null && (!caps.CanSwitchStage || caps.Stages is null || !table.Fits(caps.Stages)) ||
            rate is int hz && !caps.PollingRates.Contains(hz)) return Fail("PackIncompatible");
        if (sync && dpi is null)
        {
            var row = table!.Stages[table.ActiveStage - 1];
            dpi = (row.X, row.Y);
        }
        if (dpi is { } axes && caps.WriteDpi?.Accepts(axes.X, axes.Y) != true) return Fail("PackIncompatible");
        var slot = State.Slot;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Lifetime, cancellationToken);
        var token = timeout.Token;
        try { await _serial.WaitAsync(token); }
        catch (OperationCanceledException) { return Fail("PackScopeChanged"); }
        var started = Environment.TickCount64;
        var target = $"{table?.ActiveStage ?? rate} {dpi}";
        var issued = false;
        try
        {
            if (token.IsCancellationRequested || !current()) return Fail("PackScopeChanged");
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            if (_uncertain) return Fail("PackReadFailed");
            if (dpi.HasValue && slot.HasValue) State = await ReadCoreAsync(token);
            if (!current() || State.Slot != slot) return Fail("PackScopeChanged");
            if (source == "user") RestorePending = false;
            if (rate.HasValue && State.PollingRate is null || table is not null && State.Stages is null ||
                dpi.HasValue && caps.CurrentDpi is not null && State.CurrentDpi is null) return Fail("PackReadFailed");
            // A selection-only device cannot restore changed rows from a stale profile or draft.
            if (table is not null && !caps.WriteTable && !table.Stages.SequenceEqual(State.Stages!.Stages))
                return Fail("PackIncompatible");
            bool Matches() => (rate is null || State.PollingRate == rate) && (table is null || table.Matches(State.Stages)) &&
                (dpi is null || dpi == State.CurrentDpi) && State.Slot == slot;
            if (Matches()) return new(key, ProfileSettingApplyStatus.Applied) { Changed = false };
            var before = State;
            var changeTable = table is not null && !table.Matches(State.Stages);
            issued = true;
            if (changeTable || rate.HasValue)
            {
                _request = table switch
                {
                    null => ((IPackPollingWriter)_reader).WritePollingAsync(rate!.Value, token),
                    _ when caps.WriteTable => ((IPackTableWriter)_reader).WriteTableAsync(table, token),
                    _ => ((IPackStageSelector)_reader).SelectStageAsync(table.ActiveStage, token),
                };
                await _request.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                State = await ReadCoreAsync(token);
            }
            if (dpi is { } value)
            {
                if (!current() || State.Slot != slot) return Fail(Error = "PackScopeChanged");
                if (table is not null && !table.Matches(State.Stages)) return Fail(Error = "PackWriteFailed");
                var ack = ((IPackDpiWriter)_reader).SetDpiAsync(value.X, value.Y, token);
                _request = ack;
                var accepted = await ack.WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (accepted && caps.CurrentDpi is null)
                {
                    Error = "PackAck";
                    WriteLog($"{source} {key} target={target} slot={slot} applied-unverified");
                    return new(key, ProfileSettingApplyStatus.AppliedUnverified);
                }
                State = await ReadCoreAsync(token);
                if (!accepted || !Matches())
                {
                    // A successful ACK followed by a stale read does not prove that the DPI write failed.
                    var restored = !accepted && changeTable && current() && State.Slot == slot && table!.Matches(State.Stages) &&
                        State.CurrentDpi == before.CurrentDpi && await RestoreAsync(before, current, token);
                    _uncertain = !restored;
                    WriteLog($"{source} {key} slot={slot} second-step rejected or mismatch restored={restored}");
                    return Fail(Error = restored ? "PackRestored" : "PackWriteFailed");
                }
            }
            Error = Matches() ? null : "PackWriteFailed";
            var actual = table is not null ? State.Stages?.ActiveStage : State.PollingRate;
            WriteLog($"{source} {key} target={target} actual={actual} {State.CurrentDpi} slot={slot} {Environment.TickCount64 - started}ms {Error ?? "applied"}");
            return Error is null ? new(key, ProfileSettingApplyStatus.Applied) : Fail(Error);
        }
        catch (Exception e) when (IsIoFailure(e))
        {
            if (Closed) return Fail("PackScopeChanged");
            _uncertain = true;
            Error = "PackWriteFailed";
            WriteLog($"{source} {key} target={target} failed={e.GetType().Name} {Environment.TickCount64 - started}ms");
            if (timeout.IsCancellationRequested || e is TimeoutException) Dispose();
            return Fail(Error);
        }
        finally
        {
            _serial.Release();
            if (issued && !Closed) Changed?.Invoke();
        }
    }

    internal async Task<ProfileSettingApplyResult> SetStaticAsync(PackStaticColor value, Func<bool> current, CancellationToken token)
    {
        const string key = "lighting.static";
        using var scope = CancellationTokenSource.CreateLinkedTokenSource(token, Lifetime);
        await _serial.WaitAsync(scope.Token);
        try
        {
            if (!Writable || Uncertain || !current() || Light is not { Definition.Static: true } light || light.Owned)
                return new(key, ProfileSettingApplyStatus.Failed, "PackBusy") { Changed = false };
            var changed = light.Preset != value;
            if (changed && (!light.Set(value) || light.Preset != value))
                return new(key, ProfileSettingApplyStatus.Failed, "PackWriteFailed");
            if (changed) WriteLog($"{key} brightness={value.Brightness} applied");
            return new(key, ProfileSettingApplyStatus.Applied) { Changed = changed };
        }
        finally { _serial.Release(); }
    }

    private async Task<bool> RestoreAsync(PackMouseState baseline, Func<bool> current, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _request = ((IPackTableWriter)_reader).WriteTableAsync(baseline.Stages!, token);
        await _request.WaitAsync(token);
        token.ThrowIfCancellationRequested();
        State = await ReadCoreAsync(token);
        return current() && State.Slot == baseline.Slot && baseline.Stages!.Matches(State.Stages) && State.CurrentDpi == baseline.CurrentDpi;
    }

    private static bool IsIoFailure(Exception e) => e is IOException or InvalidDataException or Win32Exception or
        UnauthorizedAccessException or OperationCanceledException or ObjectDisposedException or TimeoutException;

    public void Dispose()
    {
        if (Closed) return;
        _lifetime.Cancel();
        Light?.Close();
        Drained = DrainAsync(_request);
        WriteLog("disconnected");
    }

    private async Task DrainAsync(Task outstanding)
    {
        // A timed-out Win32 call may still own both handles. Its result must never be published.
        try { await outstanding.ConfigureAwait(false); }
        catch (Exception e) when (IsIoFailure(e)) { }
        finally { _reader.Dispose(); }
    }
}
