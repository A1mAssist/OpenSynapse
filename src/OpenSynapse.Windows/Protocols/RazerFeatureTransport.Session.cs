using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using static OpenSynapse.Windows.Protocols.RazerFeatureReport;

namespace OpenSynapse.Windows.Protocols;

public sealed partial class RazerFeatureTransport
{
    private static readonly ConcurrentDictionary<string, (Task Worker, long Since)> _pendingCalls =
        new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsNativeCallPending(string devicePath) =>
        _pendingCalls.TryGetValue(devicePath, out var pending) && !pending.Worker.IsCompleted;

    // Hold the endpoint gate while the old transfer drains. All GETs share one deadline per worker.
    internal static async ValueTask WaitForLeviathanReadAsync(string devicePath, CancellationToken cancellationToken)
    {
        if (!_pendingCalls.TryGetValue(devicePath, out var pending) || pending.Worker.IsCompleted) return;
        var remaining = Reply.LeviathanDrainMs - (Environment.TickCount64 - pending.Since);
        if (remaining > 0)
        {
            // Only completion matters here; the original caller owns its failure.
            await pending.Worker.WaitAsync(TimeSpan.FromMilliseconds(remaining), cancellationToken)
                .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (IsNativeCallPending(devicePath)) throw new RazerHidReadPendingException();
    }

    internal static void ThrowIfNativeCallPending(string devicePath)
    {
        if (IsNativeCallPending(devicePath))
            throw new IOException("The previous HID operation is still unwinding; reconnect after it completes.");
    }

    internal static void TrackPendingCall(string devicePath, Task task)
    {
        var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
        var pending = (Worker: task, Since: Environment.TickCount64);
        _pendingCalls[devicePath] = pending;
        _ = task.ContinueWith(_ =>
        {
            _pendingCalls.TryRemove(new(devicePath, pending));
            maintenance.Dispose();
        }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private static void DisposeHandleAfterCall(SafeFileHandle handle, Task? pending)
    {
        if (pending is null || pending.IsCompleted) handle.Dispose();
        else _ = pending.ContinueWith(_ => handle.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    internal sealed class RazerFeatureSession(
        SafeFileHandle handle,
        SemaphoreSlim gate,
        string devicePath,
        ushort? logicalProductId,
        Func<CancellationToken, Task<SafeFileHandle>>? openHandle = null,
        FeatureIo? featureIo = null,
        Action<byte[], string>? diagnostic = null) : IRazerFeatureSession
    {
        private readonly object _transactionSync = new();
        private byte _transactionId;
        private int _dockTransactionSequence = -1;
        private int _disposed;
        private Task? _pendingCall;
        private bool _needsReopen;

        private async Task EnsureUsableAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            cancellationToken.ThrowIfCancellationRequested();
            ThrowIfNativeCallPending(devicePath);
            if (!_needsReopen) return;
            DisposeHandleAfterCall(handle, _pendingCall);
            handle = await (openHandle is null
                ? OpenHandleAsync(devicePath, cancellationToken)
                : openHandle(cancellationToken)).ConfigureAwait(false);
            _pendingCall = null;
            _dockTransactionSequence = -1;
            _needsReopen = false;
        }

        private void InvalidateHandle()
        {
            _needsReopen = true;
            DisposeHandleAfterCall(handle, _pendingCall);
        }

        private void OnPending(Task task)
        {
            _pendingCall = task;
            _needsReopen = true;
            TrackPendingCall(devicePath, task);
        }

        public byte NextTransactionId()
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            lock (_transactionSync)
            {
                var current = _transactionId;
                _transactionId = current + 1 == Routing.Count ? (byte)0 : (byte)(current + 1);
                return current;
            }
        }

        public async Task SendAsync(
            ReadOnlyMemory<byte> request,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (request.Length != RazerFeatureReport.Length)
            {
                throw new ArgumentException("A Razer feature report must be 91 bytes.", nameof(request));
            }

            var report = request.ToArray();
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await EnsureUsableAsync(cancellationToken).ConfigureAwait(false);
                PrepareSessionTransaction(devicePath, logicalProductId, report, ref _dockTransactionSequence);
                var result = await CancellableNativeCall.RunAsync(() =>
                {
                    if (featureIo is not null) return featureIo(handle, report, true);
                    var success = NativeMethods.HidD_SetFeature(handle, report, report.Length);
                    return (Success: success, Error: Marshal.GetLastWin32Error());
                }, NativeCallTimeout, cancellationToken, OnPending).ConfigureAwait(false);
                if (!result.Success)
                {
                    throw new Win32Exception(result.Error, "Razer feature session handshake failed.");
                }
            }
            finally
            {
                gate.Release();
            }
        }

        public async Task SendBatchAsync(
            IReadOnlyList<byte[]> requests,
            TimeSpan rowDelay,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ArgumentNullException.ThrowIfNull(requests);
            if (requests.Count == 0 || requests.Any(request => request.Length != RazerFeatureReport.Length))
            {
                throw new ArgumentException("A Razer feature report batch must contain at least one 91-byte report.", nameof(requests));
            }

            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
            foreach (var request in requests)
            {
                await QueryAsync(
                    request[Frame.TransactionOffset],
                    request[DataSizeOffset],
                    request[CommandClassOffset],
                    request[CommandIdOffset],
                    request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[DataSizeOffset]),
                    rowDelay,
                    request[0],
                    cancellationToken,
                    allowRemainingPacketsMismatch: true).ConfigureAwait(false);
            }
        }

        public Task<byte[]> QueryAsync(
            byte transactionId,
            byte dataSize,
            byte commandClass,
            byte commandId,
            ReadOnlyMemory<byte> arguments,
            TimeSpan deviceWait,
            byte responseReportId,
            CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            var request = RazerFeatureReport.CreateRequest(
                transactionId,
                dataSize,
                commandClass,
                commandId,
                arguments.Span);
            return QueryCoreAsync(
                request,
                deviceWait,
                responseReportId,
                cancellationToken,
                allowRemainingPacketsMismatch,
                directIo: false);
        }

        public Task<byte[]> QueryPreparedFastAsync(
            ReadOnlyMemory<byte> request,
            TimeSpan deviceWait,
            byte responseReportId,
            CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            if (request.Length != RazerFeatureReport.Length)
            {
                throw new ArgumentException("A Razer feature report must be 91 bytes.", nameof(request));
            }

            return QueryCoreAsync(
                request.ToArray(),
                deviceWait,
                responseReportId,
                cancellationToken,
                allowRemainingPacketsMismatch,
                directIo: true);
        }

        public async Task SendBatchFastAsync(
            IReadOnlyList<byte[]> requests,
            TimeSpan deviceWait,
            CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            ArgumentNullException.ThrowIfNull(requests);
            if (requests.Count == 0 ||
                requests.Any(request => request.Length != RazerFeatureReport.Length))
            {
                throw new ArgumentException(
                    "A Razer feature report batch must contain at least one 91-byte report.",
                    nameof(requests));
            }

            // A timed-out native call can still own these buffers after the pump returns.
            requests = requests.Select(request => request.ToArray()).ToArray();

            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await EnsureUsableAsync(cancellationToken).ConfigureAwait(false);
                // One bounded worker owns the whole frame, without a pool hop for every row.
                await CancellableNativeCall.RunAsync(token => SendFrameAsync(token).GetAwaiter().GetResult(),
                    NativeCallTimeout, cancellationToken, OnPending).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is RazerReportMismatchException or
                RazerDeviceTimeoutException { RequiresSessionReopen: true })
            {
                InvalidateHandle();
                throw;
            }
            finally
            {
                gate.Release();
            }

            async Task<bool> SendFrameAsync(CancellationToken frameToken)
            {
                var pacedKeyboard = logicalProductId is { } productId &&
                    RazerHidLightingProtocol.RequiresRowPacing(productId);
                for (var index = 0; index < requests.Count - 1; index++)
                {
                    var request = requests[index];
                    PrepareSessionTransaction(devicePath, logicalProductId, request, ref _dockTransactionSequence);
                    var result = await SetFeatureAsync(handle, request, directIo: true, frameToken, featureIo: featureIo)
                        .ConfigureAwait(false);
                    if (!result.Success)
                    {
                        throw new Win32Exception(result.Error, "A Razer frame report was rejected.");
                    }
                    // rzDevice25.setChromaFrameLightingEngine spaces consecutive rows by 1 ms.
                    if (pacedKeyboard)
                        await WaitAsync(Reply.RowDelay, directIo: true, frameToken).ConfigureAwait(false);
                }

                var last = requests[^1];
                PrepareSessionTransaction(devicePath, logicalProductId, last, ref _dockTransactionSequence);
                await ExecuteOnHandleAsync(
                    handle,
                    last,
                    deviceWait,
                    last[0],
                    frameToken,
                    allowRemainingPacketsMismatch: true,
                    usesLeviathanReportId: false,
                    usesMouseDockLinker: UsesMouseDockLinker(devicePath),
                    directIo: true, featureIo: featureIo).ConfigureAwait(false);
                return true;
            }
        }

        private async Task<byte[]> QueryCoreAsync(
            byte[] request,
            TimeSpan deviceWait,
            byte responseReportId,
            CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch,
            bool directIo)
        {
            using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(devicePath);
            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await EnsureUsableAsync(cancellationToken).ConfigureAwait(false);
                PrepareSessionTransaction(devicePath, logicalProductId, request, ref _dockTransactionSequence);
                if (directIo)
                    return await CancellableNativeCall.RunAsync(token => ExecuteOnHandleAsync(
                        handle, request, deviceWait, responseReportId, token,
                        allowRemainingPacketsMismatch, false, UsesMouseDockLinker(devicePath),
                        directIo: true, featureIo: featureIo).GetAwaiter().GetResult(), NativeCallTimeout, cancellationToken,
                        OnPending).ConfigureAwait(false);
                return await ExecuteOnHandleAsync(
                    handle,
                    request,
                    deviceWait,
                    responseReportId,
                    cancellationToken,
                    allowRemainingPacketsMismatch,
                    usesLeviathanReportId: false,
                    usesMouseDockLinker: UsesMouseDockLinker(devicePath),
                    directIo: false, onPending: OnPending, featureIo: featureIo).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is RazerReportMismatchException or
                RazerDeviceTimeoutException { RequiresSessionReopen: true })
            {
                InvalidateHandle();
                diagnostic?.Invoke(request, $"session invalidated: {exception.GetType().Name}: {exception.Message}");
                throw;
            }
            finally
            {
                gate.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try { DisposeHandleAfterCall(handle, _pendingCall); }
                finally { gate.Release(); }
            }
        }
    }

    internal static void PrepareSessionTransaction(
        string devicePath, ushort? logicalProductId, byte[] request, ref int sequence)
    {
        if (!DeviceIdParser.TryParse(devicePath, out var vendorId, out var productId) ||
            vendorId != RazerHidDeviceDefinition.VendorId)
        {
            return;
        }

        var isHost = RazerDualDongleCatalog.CanHost(productId);
        var transactionProductId = RazerProductAliases.Canonical(logicalProductId ?? productId);
        var definition = RazerHidDeviceCatalog.BuiltIn.Find(vendorId, transactionProductId);
        if (UsesRzDevice25KeyboardCounter(transactionProductId, request[CommandClassOffset]) ||
            definition?.UsesDynamicTransactions == true ||
            definition?.Category == DeviceCategory.Mouse ||
            RazerGamepadService.IsSupported(transactionProductId))
        {
            // Keep batch frames on the same rolling sequence as single-command writes.
            PrepareStandardTransaction(devicePath, request, logicalProductId ?? transactionProductId);
        }
        else if (isHost && logicalProductId is { } childProductId && childProductId != productId)
        {
            // Linked children share their rolling counter with single queries across HID opens.
            PrepareStandardTransaction(devicePath, request, childProductId);
        }
        else if (productId == RazerDockPowerProtocol.ProductId || Routing.Linkers.Contains(productId) ||
            Routing.RollingKeyboards.Contains(productId) || isHost && Routing.IsLinker(request[CommandClassOffset], request[CommandIdOffset]))
        {
            request[Frame.TransactionOffset] = PrepareTransactionId(
                devicePath, request[Frame.TransactionOffset], request[CommandClassOffset], request[CommandIdOffset], ref sequence, logicalProductId);
        }
    }
}
