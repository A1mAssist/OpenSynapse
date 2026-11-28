using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.Windows.Protocols;

public static class BladeFunctionRowState
{
    public static async Task<bool> ReadPrimaryAsync(
        IRazerFeatureSession session,
        Action<string>? diagnostic,
        CancellationToken cancellationToken) =>
        await TryReadPrimaryAsync(session, diagnostic, cancellationToken).ConfigureAwait(false) ?? true;

    internal static async Task<bool?> TryReadPrimaryAsync(
        IRazerFeatureSession session,
        Action<string>? diagnostic,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        var request = BladeSynapsePolicyProtocol.CreateGetFnKeyStateRequest();
        try
        {
            var response = await session.QueryAsync(
                    request[2],
                    request[6],
                    request[7],
                    request[8],
                    request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
                    TimeSpan.FromMilliseconds(20),
                    responseReportId: 0,
                    cancellationToken)
                .ConfigureAwait(false);
            var primary = !BladeSynapsePolicyProtocol
                .ParseFnKeyState(response, request)
                .MultiFunctionPrimary;
            diagnostic?.Invoke($"fn row primary={primary} (EC 02:86)");
            return primary;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Older Blade families expose the same setting through the 07:8B swap
            // command instead of the 02:86 live profile.
            var swapRequest = BladeSynapsePolicyProtocol.CreateGetFnKeySwapRequest();
            try
            {
                var swapResponse = await session.QueryAsync(
                        swapRequest[2],
                        swapRequest[6],
                        swapRequest[7],
                        swapRequest[8],
                        swapRequest.AsMemory(RazerFeatureReport.ArgumentsOffset, swapRequest[6]),
                        TimeSpan.FromMilliseconds(20),
                        responseReportId: 0,
                        cancellationToken)
                    .ConfigureAwait(false);
                var primary = !BladeSynapsePolicyProtocol
                    .ParseFnKeySwap(swapResponse, swapRequest)
                    .MultiFunctionPrimary;
                diagnostic?.Invoke($"fn row primary={primary} (EC 07:8B swap)");
                return primary;
            }
            catch (Exception swapException) when (swapException is not OperationCanceledException)
            {
                // The shipped graph is function-primary; an unreadable Fn state keeps it.
                diagnostic?.Invoke(
                    $"fn row mode unavailable: {exception.Message}; swap: {swapException.Message}");
                return null;
            }
        }
    }

    internal static async Task<bool> ReassertPrimaryAsync(
        IRazerFeatureSession session,
        ushort productId,
        bool? functionPrimary,
        CancellationToken cancellationToken)
    {
        // Never write the mapping fallback when the device's actual state is unknown.
        if (functionPrimary is not { } primary) return false;
        var manifest = RazerDeviceRegistry.BuiltIn.Find(0x1532, productId);
        if (manifest is null) return false;
        var swap = manifest.Capabilities.ContainsKey(CapabilityIds.FnKeySwapSet);
        if (!manifest.Capabilities.TryGetValue(swap ? CapabilityIds.FnKeySwapSet : CapabilityIds.FnKeySet, out var setter) ||
            !manifest.Capabilities.TryGetValue(swap ? CapabilityIds.FnKeySwapGet : CapabilityIds.FnKeyGet, out var getter))
            return false;

        var built = swap
            ? BladeSynapsePolicyProtocol.CreateSetFnKeySwapRequest(!primary)
            : BladeSynapsePolicyProtocol.CreateSetFnKeyStateRequest(!primary);
        var request = setter.CreateRequest(built.AsSpan(RazerFeatureReport.ArgumentsOffset, built[6]), built[6]);
        var response = await QueryAsync(setter, request).ConfigureAwait(false);
        if (!RazerFeatureReport.IsSuccessfulResponse(request, response, minimumArguments: 0,
                allowRemainingPacketsMismatch: setter.AllowRemainingPacketsMismatch))
            throw new InvalidOperationException("Blade Fn lighting synchronization was rejected.");

        var readRequest = getter.CreateRequest();
        var readResponse = await QueryAsync(getter, readRequest).ConfigureAwait(false);
        var actual = swap
            ? BladeSynapsePolicyProtocol.ParseFnKeySwap(readResponse, readRequest)
            : BladeSynapsePolicyProtocol.ParseFnKeyState(readResponse, readRequest);
        if (actual.MultiFunctionPrimary != !primary)
            throw new InvalidOperationException(
                $"Blade Fn lighting readback mismatch: requested multimedia={!primary}, actual={actual.MultiFunctionPrimary}.");
        return true;

        Task<byte[]> QueryAsync(RazerRequestDescriptor descriptor, byte[] report) =>
            session.QueryAsync(report[2], report[6], report[7], report[8],
                report.AsMemory(RazerFeatureReport.ArgumentsOffset, report[6]),
                descriptor.Wait, responseReportId: 0, cancellationToken, descriptor.AllowRemainingPacketsMismatch);
    }
}
