using System.Collections.Concurrent;
using System.ComponentModel;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Turns a resolved device manifest into feature-report requests. Readers never build a
/// request from raw command numbers or re-check manifest limits themselves.
/// </summary>
internal sealed class RazerCapabilityClient(IRazerFeatureTransport transport)
{
    private const long ContentionCooldownMilliseconds = 15_000;
    private readonly IRazerFeatureTransport _transport =
        transport ?? throw new ArgumentNullException(nameof(transport));
    private readonly ConcurrentDictionary<string, (long Until, string Message)> _contention =
        new(StringComparer.OrdinalIgnoreCase);

    public Task<byte[]> QueryAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        CancellationToken cancellationToken) =>
        QueryAsync(
            device,
            capabilityId,
            device.GetCapability(capabilityId).Arguments,
            cancellationToken);

    public Task<byte[]> QueryAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken,
        byte? dataSize = null)
    {
        var request = device.GetCapability(capabilityId);
        var actualDataSize = dataSize ?? request.MaximumDataSize;
        if (actualDataSize > request.MaximumDataSize || arguments.Length > actualDataSize)
        {
            throw new InvalidOperationException(
                $"Dynamic arguments for capability '{capabilityId}' exceed the manifest limit.");
        }

        return QueryTransportAsync(
            device.Descriptor.Id,
            request.TransactionId,
            actualDataSize,
            request.CommandClass,
            request.CommandId,
            arguments,
            request.Wait,
            cancellationToken,
            request.AllowRemainingPacketsMismatch);
    }

    public Task<byte[]> QueryBuiltRequestAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        byte[] builtRequest,
        CancellationToken cancellationToken)
    {
        var request = CreateConfiguredRequest(device, capabilityId, builtRequest);
        return QueryAsync(
            device,
            capabilityId,
            request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
            cancellationToken,
            request[6]);
    }

    public Task<byte[]> QueryCommandAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        CancellationToken cancellationToken,
        byte? dataSize = null)
    {
        var request = device.GetCapability(capabilityId);
        var actualDataSize = dataSize ?? request.MaximumDataSize;
        if (actualDataSize > request.MaximumDataSize || arguments.Length > actualDataSize)
        {
            throw new InvalidOperationException(
                $"Dynamic arguments for capability '{capabilityId}' exceed the manifest limit.");
        }

        return QueryTransportAsync(
            device.Descriptor.Id,
            request.TransactionId,
            actualDataSize,
            request.CommandClass,
            commandId,
            arguments,
            request.Wait,
            cancellationToken,
            request.AllowRemainingPacketsMismatch);
    }

    private async Task<byte[]> QueryTransportAsync(
        string deviceId,
        byte transactionId,
        byte dataSize,
        byte commandClass,
        byte commandId,
        ReadOnlyMemory<byte> arguments,
        TimeSpan deviceWait,
        CancellationToken cancellationToken,
        bool allowRemainingPacketsMismatch)
    {
        if (_contention.TryGetValue(deviceId, out var blocked) &&
            Environment.TickCount64 < blocked.Until)
        {
            throw new RazerEndpointContentionException(blocked.Message);
        }
        if (blocked.Message is not null)
        {
            _contention.TryRemove(deviceId, out _);
        }

        try
        {
            return await _transport.QueryAsync(
                deviceId,
                transactionId,
                dataSize,
                commandClass,
                commandId,
                arguments,
                deviceWait,
                cancellationToken,
                allowRemainingPacketsMismatch).ConfigureAwait(false);
        }
        catch (RazerEndpointContentionException exception)
        {
            // A full read probes several capabilities. Once the shared feature report is
            // being overwritten by a lighting pump, the rest fail the same way; fail them
            // fast instead of spending another full retry window on HID reads.
            _contention[deviceId] = (
                Environment.TickCount64 + ContentionCooldownMilliseconds,
                exception.Message);
            throw;
        }
    }

    internal bool IsContended(string deviceId) =>
        _contention.TryGetValue(deviceId, out var blocked) &&
        Environment.TickCount64 < blocked.Until;

    public static byte[] CreateRequest(ResolvedRazerDevice device, string capabilityId) =>
        device.GetCapability(capabilityId).CreateRequest();

    public static byte[] CreateConfiguredRequest(
        ResolvedRazerDevice device,
        string capabilityId,
        byte[] builtRequest)
    {
        if (builtRequest.Length != RazerFeatureReport.Length)
        {
            throw new InvalidOperationException(
                "The strongly typed builder returned an invalid feature-report length.");
        }

        return device.GetCapability(capabilityId).CreateRequest(
            builtRequest.AsSpan(RazerFeatureReport.ArgumentsOffset, builtRequest[6]),
            builtRequest[6]);
    }

    public static void EnsureDataSize(byte[] response, byte minimum, string query)
    {
        if (response[6] < minimum)
        {
            throw new InvalidOperationException(
                $"{query} response is too short: {response[6]} < {minimum}.");
        }
    }

    public static void EnsureValidated(string? validatedPath, string currentPath, string message)
    {
        if (!StringComparer.OrdinalIgnoreCase.Equals(validatedPath, currentPath))
        {
            throw new InvalidOperationException(message);
        }
    }

    public static bool IsExpectedHardwareException(Exception exception) =>
        exception is Win32Exception or IOException or UnauthorizedAccessException or
        InvalidOperationException or NotSupportedException or ArgumentException;
}
