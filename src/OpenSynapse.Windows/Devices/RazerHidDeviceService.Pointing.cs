using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Diagnostics;
using OpenSynapse.Windows.Protocols;
using Polling = OpenSynapse.Windows.Protocols.RazerHidMouseProtocol.PollingData;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    public static bool SupportsDpiMatcher(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x00C0 && productId is 0x00C0 or 0x00C1;

    public async Task<int> GetPollingRateAsync(RazerHidDeviceConnection connection, CancellationToken cancellationToken = default)
    {
        if (connection.Definition.Category == DeviceCategory.Keyboard)
            return await GetKeyboardPollingRateAsync(connection, cancellationToken).ConfigureAwait(false);
        var definition = connection.Definition;
        var highRate = connection.PollingRateUsesHighRate ??
            RazerHidMouseProtocol.PrefersHighRate(definition);
        var profileId = await ReadActiveProfileIdAsync(connection, cancellationToken).ConfigureAwait(false) ?? 0x00;
        try
        {
            var response = await ExecuteAsync(connection,
                RazerHidMouseProtocol.GetPollingRate(definition, profileId, highRate), cancellationToken).ConfigureAwait(false);
            connection.PollingRateUsesHighRate = highRate;
            return RazerHidMouseProtocol.ParsePollingRate(response, highRate);
        }
        // RazerHidRequestExecutor maps a device rejection (0x05) to NotSupportedException
        // and leaves a silent, non-busy timeout as RazerDeviceTimeoutException. Both mean
        // "this family is not implemented here", so both must fall back.
        catch (Exception exception) when (
            (exception is NotSupportedException or RazerDeviceTimeoutException { IsRetryableBusy: false }) &&
            definition.Transactions.ContainsKey(Polling.Select(!highRate).Get.Name))
        {
            // A dual-link dongle answers the high-speed pair only while docked; the same
            // device on its plain receiver answers the legacy pair.
            highRate = !highRate;
            var response = await ExecuteAsync(connection,
                RazerHidMouseProtocol.GetPollingRate(definition, profileId, highRate), cancellationToken).ConfigureAwait(false);
            connection.PollingRateUsesHighRate = highRate;
            return RazerHidMouseProtocol.ParsePollingRate(response, highRate);
        }
    }

    /// <summary>
    /// Writes the polling rate and reports the rate the firmware holds afterwards. The
    /// device answers a successful write without echoing the payload, so the value read
    /// back is the only evidence that the setting landed.
    /// </summary>
    /// <returns>The reported rate, or null when the device cannot be read back.</returns>
    public async Task<int?> SetPollingRateAsync(RazerHidDeviceConnection connection, int hertz, CancellationToken cancellationToken = default)
    {
        if (connection.Definition.Category == DeviceCategory.Keyboard)
            return await SetKeyboardPollingRateAsync(connection, hertz, cancellationToken).ConfigureAwait(false);
        RazerMousePollingPolicy.ValidateRate(connection, hertz);
        var definition = connection.Definition;
        // Rates above 1000 Hz only exist in the high-speed ladder. A legacy fallback that
        // happened during a read must not make this write throw on EncodePollingRate.
        var highRate = hertz > Polling.StandardCeiling ||
            (connection.PollingRateUsesHighRate ?? RazerHidMouseProtocol.PrefersHighRate(definition));
        var profileId = await ReadActiveProfileIdAsync(connection, cancellationToken).ConfigureAwait(false) ?? 0x00;
        try
        {
            await WritePollingRateAsync(connection, hertz, profileId, highRate, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            (exception is NotSupportedException or RazerDeviceTimeoutException { IsRetryableBusy: false }) &&
            CanFallBack(definition, hertz, highRate))
        {
            highRate = !highRate;
            await WritePollingRateAsync(connection, hertz, profileId, highRate, cancellationToken).ConfigureAwait(false);
        }
        connection.PollingRateUsesHighRate = highRate;

        if (!connection.Capabilities.Contains(RazerHidBackendCapability.PollingRateRead))
        {
            return null;
        }

        try
        {
            return await GetPollingRateAsync(connection, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RazerDeviceTimeoutException or InvalidDataException or
            RazerCommandRejectedException)
        {
            // The write already landed. A device that cannot answer the read-back must not
            // turn a completed write into a failure.
            return null;
        }
    }

    private async Task WritePollingRateAsync(
        RazerHidDeviceConnection connection,
        int hertz,
        byte profileId,
        bool highRate,
        CancellationToken cancellationToken)
    {
        foreach (var request in RazerHidMouseProtocol.SetPollingRate(
                     connection.Definition, hertz, profileId, highRate))
        {
            await ExecuteWithoutResultAsync(connection, request, cancellationToken).ConfigureAwait(false);
        }
    }

    private static bool CanFallBack(RazerHidDeviceDefinition device, int hertz, bool highRate) =>
        highRate
            // The legacy table has no code for the high-speed-only ladders.
            ? hertz <= Polling.StandardCeiling && device.Transactions.ContainsKey(Polling.Standard.Set.Name)
            : device.Transactions.ContainsKey(Polling.Extended.Set.Name) ||
              device.CommandSequences.ContainsKey(Polling.Extended.Set.Name);

    private async Task<byte?> ReadActiveProfileIdAsync(
        RazerHidDeviceConnection connection,
        CancellationToken cancellationToken)
    {
        var request = RazerHidMouseProtocol.GetActiveProfile(connection.Definition);
        if (request is null) return null;
        if (SingleOnboardProfileProducts.Contains(connection.Definition.ProductId) && !UsesAltProfileClass(connection))
            return RazerHidMappingProtocol.ProfileId;

        try
        {
            var response = await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false);
            return response[RazerFeatureReport.ArgumentsOffset];
        }
        catch (Exception exception) when (exception is RazerDeviceTimeoutException or RazerCommandRejectedException or NotSupportedException or InvalidDataException)
        {
            // The write can still be attempted with the default profile; a read failure
            // must not turn a working polling-rate write into a no-op.
            return null;
        }
    }

    internal void LogDpi(RazerHidDeviceConnection mouse, string source, byte slot, byte? active, int? stages,
        (int X, int Y)? dpi, string outcome)
    {
        if (_diagnosticLog is null) return;
        var pid = mouse.Definition.ProductId;
        if (slot == 0 && SingleOnboardProfileProducts.Contains(pid)) slot = RazerHidMappingProtocol.ProfileId;
        var detail = $"source={source} slot={(slot == 0 ? "?" : slot.ToString())} active={active} stages={stages} x={dpi?.X} y={dpi?.Y} {outcome}";
        if (detail == mouse.LastDpiReplaySkip) return;
        mouse.LastDpiReplaySkip = outcome.StartsWith("replay=skipped", StringComparison.Ordinal) ? detail : null;
        WriteDiagnostic(pid, $"[dpi] pid={pid:X4} connection={mouse.DpiTransport} instance={mouse.InstanceId} {detail}");
    }

    public async Task<(int X, int Y)> GetDpiAsync(RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default, byte? profileId = null, bool log = true)
    {
        if (!connection.EffectiveCapabilities.Contains(RazerHidBackendCapability.DpiRead))
            throw new NotSupportedException("The mouse has no independent DPI read command.");
        var generation = GetCalibrationConnectionGeneration(connection);
        var storage = await ResolveDpiStorageAsync(connection, cancellationToken, profileId).ConfigureAwait(false);
        var actual = await ReadDpiCoreAsync(connection, storage, cancellationToken).ConfigureAwait(false);
        await CheckDpiLinkAsync(connection, generation, cancellationToken);
        connection.ForgetDpi();
        if (log && LocalDiagnosticLog.TraceSuccessfulHidRequests) LogDpi(connection, "read", storage, null, null, actual, "via=device");
        return actual;
    }

    private async Task<(int X, int Y)> ReadDpiCoreAsync(RazerHidDeviceConnection connection, byte storage, CancellationToken token)
    {
        var definition = connection.Definition;
        var response = await ExecuteAsync(connection, RazerHidMouseProtocol.GetDpi(definition, storage), token).ConfigureAwait(false);
        var dpi = definition.UsesP1DpiScale ? RazerHidStandardProtocol.ParseP1Dpi(response) :
            RazerHidMouseProtocol.ParseDpi(response, RazerHidMouseProtocol.UsesScaledDpi(definition));
        return dpi.X > 0 && dpi.Y > 0 ? dpi : throw new InvalidDataException("The DPI response contained no values.");
    }

    /// <returns>The reported DPI, or null when a successful write cannot be read back.</returns>
    public async Task<(int X, int Y)?> SetDpiAsync(RazerHidDeviceConnection connection, int x, int y,
        CancellationToken cancellationToken = default, byte? profileId = null)
    {
        var generation = GetCalibrationConnectionGeneration(connection);
        if (!connection.Definition.SupportsIndependentDpi) y = x;
        var storage = await ResolveDpiStorageAsync(connection, cancellationToken, profileId).ConfigureAwait(false);
        await ExecuteWithoutResultAsync(connection, RazerHidMouseProtocol.SetDpi(connection.Definition, x, y, storage),
            cancellationToken, () => CheckDpiLinkAsync(connection, generation, cancellationToken)).ConfigureAwait(false);
        await CheckDpiLinkAsync(connection, generation, cancellationToken);
        connection.NoteDpiWrite(profileId ?? storage, x, y);
        if (profileId is null) LogDpi(connection, "direct", storage, null, null, (x, y), "write=acknowledged");
        if (!connection.EffectiveCapabilities.Contains(RazerHidBackendCapability.DpiRead)) return null;

        try
        {
            var reported = await ReadDpiCoreAsync(connection, storage, cancellationToken).ConfigureAwait(false);
            await CheckDpiLinkAsync(connection, generation, cancellationToken);
            if (reported != (x, y)) connection.ForgetDpi();
            return reported;
        }
        catch (Exception e) when (e is RazerCommandUnsupportedException or
            RazerDeviceTimeoutException { WirelessLinkDown: false } or InvalidDataException)
        {
            if (e is RazerCommandUnsupportedException) connection.ExcludeUnsupportedRead(RazerHidBackendCapability.DpiRead);
            return null;
        }
    }

    public async Task SetDpiStagesAsync(RazerHidDeviceConnection connection, RazerHidDpiStages state,
        CancellationToken cancellationToken = default, byte? profileId = null)
    {
        var generation = GetCalibrationConnectionGeneration(connection);
        var storage = await ResolveDpiStorageAsync(connection, cancellationToken, profileId,
            RazerFeatureReport.Operations.SetStages.Name).ConfigureAwait(false);
        await ExecuteWithoutResultAsync(connection, RazerHidMouseProtocol.SetDpiStages(connection.Definition, state, storage),
            cancellationToken, () => CheckDpiLinkAsync(connection, generation, cancellationToken)).ConfigureAwait(false);
        await CheckDpiLinkAsync(connection, generation, cancellationToken);
        connection.ForgetDpi();
    }

    private Task CheckDpiLinkAsync(RazerHidDeviceConnection connection, long generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (connection.IsDisconnected || IsCalibrationLinkDown(connection) || generation != GetCalibrationConnectionGeneration(connection))
            throw new RazerDeviceTimeoutException("DPI connection changed.", wirelessLinkDown: true);
        return Task.CompletedTask;
    }

    public async Task<RazerHidDpiStages> GetDpiStagesAsync(RazerHidDeviceConnection connection,
        CancellationToken cancellationToken = default, bool log = true, byte? profileId = null)
    {
        var generation = GetCalibrationConnectionGeneration(connection);
        var storage = await ResolveDpiStorageAsync(connection, cancellationToken, profileId,
            RazerFeatureReport.Operations.GetStages.Name).ConfigureAwait(false);
        var request = RazerHidMouseProtocol.GetDpiStages(connection.Definition, storage);
        var response = await ExecuteAsync(connection, request, cancellationToken).ConfigureAwait(false);
        await CheckDpiLinkAsync(connection, generation, cancellationToken);
        try
        {
            var table = RazerHidMouseProtocol.ParseDpiStages(connection.Definition, response);
            connection.ObserveDpiStage(table);
            if (log && LocalDiagnosticLog.TraceSuccessfulHidRequests)
                LogDpi(connection, "read", storage, table.ActiveStage, table.Stages.Count, (table.Active.X, table.Active.Y), "via=stage");
            return table;
        }
        catch (InvalidDataException exception)
        {
            WriteDiagnostic(connection.Definition.ProductId,
                $"DPI stages response rejected: {exception.Message}; report={Convert.ToHexString(response)}");
            throw;
        }
    }

    // Fixed stage storage wins. The live builder's 00 is a placeholder except on the original Viper.
    private Task<byte> ResolveDpiStorageAsync(RazerHidDeviceConnection connection, CancellationToken token,
        byte? profileId = null, string? stageBuilder = null)
    {
        var fixedId = stageBuilder is not null ? connection.Definition.GetFixedArgumentOrNull(stageBuilder, 0) :
            connection.Definition.ProductId == ViperProduct184Protocol.ProductId ? (byte?)0 : null;
        return (fixedId ?? profileId) is byte slot ? Task.FromResult(slot) : ResolveActiveProfileIdAsync(connection, token);
    }
}
