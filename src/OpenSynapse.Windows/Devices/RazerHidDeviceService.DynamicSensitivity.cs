using System.ComponentModel;
using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    // Candidate PIDs include shared middleware families; Pro Click Vertical needs a successful probe.
    // 00BE/00C4/00CB/00D0/B007 declare customSensorAccelerations. 00D6/00D7 are the Basilisk V3 Pro
    // 35K pair: its main declares dynamicSensitivity without the curve list, and Razer's
    // Gen-2 Focus Pro 35K sensor spec covers it. latestFirmwareInfo is only a recommendation.
    public static bool SupportsDynamicSensitivity(ushort productId) =>
        productId is 0x00BE or 0x00BF or
            0x00C0 or 0x00C1 or 0x00C4 or 0x00C5 or 0x00C7 or 0x00C8 or 0x00CB or
            0x00D0 or 0x00D1 or 0x00D6 or 0x00D7 or 0x00DE or 0x00DF or
            0x00E5 or 0x00E6 or 0xB005 or 0xB007;

    public Task<RazerHidDynamicSensitivity> GetDynamicSensitivityAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection,
            token => ReadDynamicSensitivityCoreAsync(connection, allowPartialCurve: true, token), cancellationToken);

    public Task<bool> GetDynamicSensitivityEnabledAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default) =>
        RunExclusiveAsync(connection, token => ReadDynamicSensitivityEnabledCoreAsync(connection, token), cancellationToken);

    /// <summary>Rolls back an off/built-in request without replacing the custom curve retained on the device.</summary>
    public Task RestoreDynamicSensitivityAsync(
        RazerHidDeviceConnection connection,
        RazerHidDynamicSensitivity previous,
        RazerHidDynamicSensitivity attempted,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(attempted);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(previous.Mode, RazerDynamicSensitivityProtocol.CustomMode);
        if (attempted.Enabled && attempted.Mode == RazerDynamicSensitivityProtocol.CustomMode)
            throw new ArgumentException("A custom curve write requires a complete snapshot to roll back.", nameof(attempted));
        RazerDynamicSensitivityProtocol.Validate(attempted);
        return RunExclusiveAsync(connection, async token =>
        {
            var enabled = await ReadDynamicSensitivityEnabledCoreAsync(connection, token).ConfigureAwait(false);
            var mode = await ReadDynamicSensitivityModeCoreAsync(connection, token).ConfigureAwait(false);
            if (enabled == previous.Enabled && mode == previous.Mode) return;
            if (mode != previous.Mode && (!attempted.Enabled || mode != attempted.Mode))
                throw new RazerReportMismatchException("Dynamic sensitivity mode changed outside the attempted operation; rollback cannot confirm the retained settings.");

            // Off and built-in requests leave custom data untouched, even when the original curve could not be read.
            if (enabled && !previous.Enabled)
                await WriteDynamicSensitivityEnabledCoreAsync(connection, false, token).ConfigureAwait(false);
            if (mode != previous.Mode)
                await WriteDynamicSensitivityModeCoreAsync(connection, previous.Mode, token).ConfigureAwait(false);
            if (!enabled && previous.Enabled)
                await WriteDynamicSensitivityEnabledCoreAsync(connection, true, token).ConfigureAwait(false);
            enabled = await ReadDynamicSensitivityEnabledCoreAsync(connection, token).ConfigureAwait(false);
            mode = await ReadDynamicSensitivityModeCoreAsync(connection, token).ConfigureAwait(false);
            if (enabled != previous.Enabled || mode != previous.Mode)
                throw new RazerReportMismatchException("Dynamic sensitivity rollback readback did not match the previous state and mode.");
        }, cancellationToken);
    }

    public Task SetDynamicSensitivityAsync(
        RazerHidDeviceConnection connection,
        RazerHidDynamicSensitivity state,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(state);
        var ratios = state.Enabled && state.Mode == RazerDynamicSensitivityProtocol.CustomMode
            ? state.CustomCurve?.ToArray()
            : null;
        // Zero input speed has no ratio; the table stores output 0 there.
        if (ratios is not null) ratios[0] = RazerDynamicSensitivityProtocol.CurveMinimumRatio;
        var desired = state.Enabled && state.Mode == RazerDynamicSensitivityProtocol.CustomMode
            ? state with { CustomCurve = ratios }
            : state;
        RazerDynamicSensitivityProtocol.Validate(desired);
        var table = ratios is null ? null : RazerDynamicSensitivityProtocol.ToSensorAccelerations(ratios);
        return RunExclusiveAsync(connection, async token =>
        {
            RequireDynamicSensitivity(connection);
            await WriteDynamicSensitivityEnabledCoreAsync(connection, desired.Enabled, token).ConfigureAwait(false);
            if (!desired.Enabled)
            {
                try
                {
                    if (await ReadDynamicSensitivityEnabledCoreAsync(connection, token).ConfigureAwait(false))
                        throw new RazerReportMismatchException("Dynamic sensitivity is still enabled after disabling it.");
                }
                catch (Exception error) when (IsTransientReadbackError(error))
                {
                    // Synapse does not read back after the off write; a device that is
                    // slow to answer must not turn a successful write into a failure.
                    WriteDiagnostic(connection.Definition.ProductId,
                        $"dynamic sensitivity off readback unavailable; write acknowledged: {error.GetType().Name}: {error.Message}");
                }
                return;
            }

            await WriteDynamicSensitivityModeCoreAsync(connection, desired.Mode, token).ConfigureAwait(false);
            if (desired.Mode == RazerDynamicSensitivityProtocol.CustomMode)
            {
                for (var offset = 0; offset < table!.Length; offset += RazerDynamicSensitivityProtocol.PointsPerPacket)
                {
                    var count = Math.Min(RazerDynamicSensitivityProtocol.PointsPerPacket, table.Length - offset);
                    await ExecuteWithoutResultAsync(connection,
                        new RazerHidRequest("razer_proximity_sensor_set_acceleration_curve_data",
                            RazerDynamicSensitivityProtocol.CreateSetCurveDataRequest(
                                MiddlewareTransactionId, offset, table.AsSpan(offset, count))), token).ConfigureAwait(false);
                    if (count == RazerDynamicSensitivityProtocol.PointsPerPacket)
                        await Task.Delay(15, token).ConfigureAwait(false);
                }
            }

            RazerHidDynamicSensitivity actual;
            try
            {
                actual = await ReadDynamicSensitivityCoreAsync(connection, allowPartialCurve: false, token).ConfigureAwait(false);
            }
            catch (Exception error) when (IsTransientReadbackError(error))
            {
                // Same rule as Synapse: the writes above were acknowledged, so a slow
                // readback is logged instead of rolling back a completed setting.
                WriteDiagnostic(connection.Definition.ProductId,
                    $"dynamic sensitivity readback unavailable after write; assuming applied: {error.GetType().Name}: {error.Message}");
                return;
            }
            if (!RazerDynamicSensitivityProtocol.SameDynamicSensitivity(desired, actual))
                throw new RazerReportMismatchException("Dynamic sensitivity readback did not match the requested settings.");
        }, cancellationToken);
    }

    private static void RequireDynamicSensitivity(RazerHidDeviceConnection connection)
    {
        RequireReady(connection);
        if (!SupportsDynamicSensitivity(connection.Definition.ProductId))
            throw new NotSupportedException("This device has no verified dynamic sensitivity protocol.");
    }

    private static bool IsTransientReadbackError(Exception error) =>
        error is not RazerReportMismatchException &&
        (error is Win32Exception or IOException or COMException or InvalidOperationException or
            NotSupportedException or InvalidDataException or TimeoutException);

    private async Task<bool> ReadDynamicSensitivityEnabledCoreAsync(RazerHidDeviceConnection connection, CancellationToken token)
    {
        RequireDynamicSensitivity(connection);
        var request = RazerDynamicSensitivityProtocol.CreateGetStateRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_proximity_sensor_get_acceleration_state", request), token).ConfigureAwait(false);
        return RazerDynamicSensitivityProtocol.ParseEnabled(response, request);
    }

    private async Task<RazerHidDynamicSensitivity> ReadDynamicSensitivityCoreAsync(
        RazerHidDeviceConnection connection, bool allowPartialCurve, CancellationToken token)
    {
        var enabled = await ReadDynamicSensitivityEnabledCoreAsync(connection, token).ConfigureAwait(false);
        var mode = await ReadDynamicSensitivityModeCoreAsync(connection, token).ConfigureAwait(false);
        if (mode != RazerDynamicSensitivityProtocol.CustomMode) return new(enabled, mode);

        try
        {
            var table = new float[RazerDynamicSensitivityProtocol.CustomCurvePointCount];
            for (var offset = 0; offset < table.Length; offset += RazerDynamicSensitivityProtocol.PointsPerPacket)
            {
                var count = Math.Min(RazerDynamicSensitivityProtocol.PointsPerPacket, table.Length - offset);
                var request = RazerDynamicSensitivityProtocol.CreateGetCurveDataRequest(MiddlewareTransactionId, offset, count);
                var response = await ExecuteAsync(connection,
                    new RazerHidRequest("razer_proximity_sensor_get_acceleration_curve_data", request), token).ConfigureAwait(false);
                RazerDynamicSensitivityProtocol.ParseCurveData(response, request).CopyTo(table, offset);
            }
            var ratios = RazerDynamicSensitivityProtocol.FromSensorAccelerations(table);
            if (ratios is null)
            {
                WriteDiagnostic(connection.Definition.ProductId,
                    $"dynamic sensitivity returned an implausible output table; enabled={enabled}, mode={mode}");
                if (allowPartialCurve && enabled)
                {
                    // beta19 and earlier wrote the editor ratio as the output-speed table,
                    // leaving the pointer at roughly 1 count/ms. Turning the feature off
                    // restores normal movement without touching the retained curve.
                    try
                    {
                        await WriteDynamicSensitivityEnabledCoreAsync(connection, false, token).ConfigureAwait(false);
                        enabled = false;
                        WriteDiagnostic(connection.Definition.ProductId,
                            "dynamic sensitivity disabled to recover from an implausible retained curve");
                    }
                    catch (Exception repairError) when (IsTransientReadbackError(repairError))
                    {
                        WriteDiagnostic(connection.Definition.ProductId,
                            $"dynamic sensitivity recovery write failed: {repairError.GetType().Name}: {repairError.Message}");
                    }
                }
                return new(enabled, mode);
            }
            return new(enabled, mode, ratios);
        }
        catch (Exception error) when (allowPartialCurve && (error is Win32Exception or IOException or COMException or
            InvalidOperationException or NotSupportedException or InvalidDataException or TimeoutException))
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"dynamic sensitivity curve read failed; enabled={enabled}, mode={mode} retained: {error.GetType().Name}: {error.Message}");
            return new(enabled, mode);
        }
    }

    private async Task<byte> ReadDynamicSensitivityModeCoreAsync(RazerHidDeviceConnection connection, CancellationToken token)
    {
        var request = RazerDynamicSensitivityProtocol.CreateGetModeRequest(MiddlewareTransactionId);
        var response = await ExecuteAsync(connection,
            new RazerHidRequest("razer_proximity_sensor_get_acceleration_mode", request), token).ConfigureAwait(false);
        return RazerDynamicSensitivityProtocol.ParseMode(response, request);
    }

    private Task WriteDynamicSensitivityEnabledCoreAsync(RazerHidDeviceConnection connection, bool enabled, CancellationToken token) =>
        ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_proximity_sensor_set_acceleration_state",
                RazerDynamicSensitivityProtocol.CreateSetStateRequest(MiddlewareTransactionId, enabled)), token);

    private Task WriteDynamicSensitivityModeCoreAsync(RazerHidDeviceConnection connection, byte mode, CancellationToken token) =>
        ExecuteWithoutResultAsync(connection,
            new RazerHidRequest("razer_proximity_sensor_set_acceleration_mode",
                RazerDynamicSensitivityProtocol.CreateSetModeRequest(MiddlewareTransactionId, mode)), token);

    internal async Task<bool> ProbeDynamicSensitivityAsync(
        RazerHidDeviceDefinition definition, string devicePath, CancellationToken cancellationToken)
    {
        if (definition.Category != DeviceCategory.Mouse || !SupportsDynamicSensitivity(definition.ProductId)) return false;
        var stateRequest = RazerDynamicSensitivityProtocol.CreateGetStateRequest(MiddlewareTransactionId);
        if (!await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "mouse.dynamicSensitivity.state", stateRequest, response =>
                {
                    _ = RazerDynamicSensitivityProtocol.ParseEnabled(response, stateRequest);
                    return true;
                }, cancellationToken).ConfigureAwait(false)) return false;

        var modeRequest = RazerDynamicSensitivityProtocol.CreateGetModeRequest(MiddlewareTransactionId);
        return await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
            "mouse.dynamicSensitivity.mode", modeRequest, response =>
            {
                _ = RazerDynamicSensitivityProtocol.ParseMode(response, modeRequest);
                return true;
            }, cancellationToken).ConfigureAwait(false);
    }
}
