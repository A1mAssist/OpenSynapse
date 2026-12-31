using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;
using Cap = OpenSynapse.Windows.Devices.RazerHidBackendCapability;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidProfileApplier
{
    private async Task ApplyDpiAsync(DeviceProfileApplyContext context, RazerHidDeviceConnection connection,
        List<ProfileSettingApplyResult> results, CancellationToken token)
    {
        var profile = connection.ResolveDpiProfile(context);
        var table = profile.DpiStages;
        var target = ProfileResolver.GetDpiTarget(profile);
        if (table is null && target is null) return;
        var source = context.MouseDpiReplay;
        byte slot = 0;
        void Log(string outcome) => _service.LogDpi(connection, source.ToString(), slot,
            table?.ActiveStage, table?.Stages.Count, target, outcome);
        if (source == MouseDpiReplayKind.Reconnect) { Log("replay=skipped reason=preserve-device"); return; }

        var key = table is null ? "mouse.dpi" : "mouse.dpi-stages";
        var capabilities = connection.EffectiveCapabilities;
        var required = new HidDpiAccess(capabilities).Missing(table is not null, target is not null);
        if (required is { } missing)
        {
            results.Add(Unsupported(missing == Cap.DpiWrite ? "mouse.dpi" : key, missing));
            Log($"replay=skipped reason=unsupported-{missing}");
            return;
        }

        var generation = _service.GetCalibrationConnectionGeneration(connection);
        bool Connected() => !connection.IsDisconnected && !_service.IsCalibrationLinkDown(connection) &&
            ReferenceEquals(connection, _resolveConnection(context.Device)) &&
            generation == _service.GetCalibrationConnectionGeneration(connection);
        HidDpiWriter? writer = null;
        RazerHidDpiStages? previous = null;
        (int X, int Y)? original = null;
        bool writeTable = false, writeLive = false;
        try
        {
            if (table is { SynchronizeActiveDpi: true } && target is null)
                throw new InvalidDataException("The saved active DPI stage is invalid.");
            slot = await _service.ResolveActiveProfileIdAsync(connection, false, token);
            if (!Connected() || profile.ActiveOnboardProfileId is { } selected && slot != selected)
                throw new RazerReportMismatchException("DPI profile destination is no longer active.");
            var desired = table is null ? null : new RazerHidDpiStages(table.ActiveStage,
                table.Stages.Select(row => new RazerHidDpiStage(row.Number, row.X, row.Y, row.Z)).ToArray());
            if (desired is not null)
            {
                previous = await _service.GetDpiStagesAsync(connection, token, false, slot);
                if (source == MouseDpiReplayKind.Wake && previous.ActiveStage != desired.ActiveStage &&
                    previous.Matches(desired with { ActiveStage = previous.ActiveStage }))
                { Log("replay=skipped reason=physical-stage"); return; }
            }
            if (target is { } dpi && !connection.Definition.SupportsIndependentDpi) target = (dpi.X, dpi.X);
            if (target is not null && capabilities.Contains(Cap.DpiRead))
            {
                try { original = await _service.GetDpiAsync(connection, token, slot); }
                catch (RazerCommandUnsupportedException) { connection.ExcludeUnsupportedRead(Cap.DpiRead); }
                catch (Exception e) when (e is RazerDeviceTimeoutException { WirelessLinkDown: false } or InvalidDataException)
                { Log($"pre-read=unavailable reason={e.Message}"); }
            }
            var verified = original.HasValue;
            // A rule can retry because an unrelated setting failed. Refresh the physical stage before deduplicating it.
            if (source == MouseDpiReplayKind.Rule && desired is null && !verified && capabilities.Contains(Cap.DpiStagesRead))
                previous = await _service.GetDpiStagesAsync(connection, token, false, slot);
            // An old acknowledgement is usable only after a fresh table read has observed physical changes.
            if (previous is not null) original ??= connection.GetAcknowledgedDpi(slot);
            writeTable = desired is not null && !desired.Matches(previous!);
            writer = new HidDpiWriter(_service, connection, slot, Connected,
                async (expected, ct) => await _service.ResolveActiveProfileIdAsync(connection, false, ct) == expected);
            if (writeTable) await writer.WriteTableAsync(desired!, token);
            key = "mouse.dpi";
            writeLive = target.HasValue && (writeTable || (original != target && (source != MouseDpiReplayKind.Wake || verified)));
            if (writeLive) verified = (await writer.WriteLiveAsync(target!.Value, token)).Verified;
            if (writeTable || writeLive) await writer.CheckTargetAsync(token);
            if (desired is not null) results.Add(Applied("mouse.dpi-stages") with { Changed = writeTable });
            if (target.HasValue && (writeLive || original == target))
                results.Add(new(key, verified ? ProfileSettingApplyStatus.Applied : ProfileSettingApplyStatus.AppliedUnverified)
                    { Changed = writeLive });
            Log(writeTable || writeLive ? $"tableWrite={writeTable} liveWrite={writeLive} liveVerified={verified}" :
                target.HasValue && !verified && !original.HasValue ? "replay=skipped reason=no-live-readback" : "replay=skipped reason=unchanged");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            results.Add(Failed(key, error));
            Log($"failed={key} reason={error.Message}");
            if (writer is null || !Connected() || token.IsCancellationRequested) return;
            try
            {
                if (writeTable) await writer.WriteTableAsync(previous!, token);
                if (original is null && previous?.Active is { } row) original = (row.X, row.Y);
                if (writeLive && original.HasValue) await writer.WriteLiveAsync(original.Value, token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception rollback)
            {
                connection.ForgetDpi();
                results.Add(Failed("mouse.dpi-restore", rollback));
                Log($"restore={rollback.Message}");
            }
        }
    }
}
