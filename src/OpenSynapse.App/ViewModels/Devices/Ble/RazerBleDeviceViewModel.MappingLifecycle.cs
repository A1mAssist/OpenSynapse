using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerBleDeviceViewModel
{
    // The mapping view can read directly, without going through the device commands.
    private sealed class LifetimeMappingTransport(RazerBleDeviceService service, RazerBleLifetime lifetime) : IRazerMappingTransport
    {
        private readonly RazerBleMappingTransport _transport = new(service);
        public bool SupportsHyperShift => _transport.SupportsHyperShift;

        public int? KnownEditionId => _transport.KnownEditionId;

        public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default) =>
            RunAsync(token => _transport.GetButtonIdsAsync(token), cancellationToken);

        public Task<RazerMappingAssignment> GetAssignmentAsync(byte buttonId, byte mode, CancellationToken cancellationToken = default) =>
            RunAsync(token => _transport.GetAssignmentAsync(buttonId, mode, token), cancellationToken);

        public Task SetAssignmentAsync(byte buttonId, byte mode, byte functionId, IReadOnlyList<byte> data,
            CancellationToken cancellationToken = default) =>
            RunAsync(async token => { await _transport.SetAssignmentAsync(buttonId, mode, functionId, data, token); return true; },
                cancellationToken);

        public Task RunInMappingModeAsync(Func<CancellationToken, Task> action, CancellationToken cancellationToken = default,
            bool forWrite = false) =>
            RunAsync(async token => { await _transport.RunInMappingModeAsync(action, token, forWrite); return true; }, cancellationToken);

        private async Task<T> RunAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken token)
        {
            T result = default!;
            if (!await lifetime.RunAsync(async linked => { result = await action(linked); return true; }, token))
                throw new OperationCanceledException("The BLE session has stopped.");
            return result;
        }
    }
}
