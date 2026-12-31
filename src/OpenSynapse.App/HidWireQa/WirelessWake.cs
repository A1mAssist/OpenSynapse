#if DEBUG
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

internal static partial class HidWireQa
{
    private static async Task VerifyWirelessWakeAsync()
    {
        var mouse = new DeviceDescriptor("qa-mouse", "Mouse", 0x1532, 0x00B8, DeviceAccessState.Available,
            DeviceCapabilityState.PendingValidation, 91, 1, 2, DeviceProtocolFamilies.Viper, DeviceCategory.Mouse, "a");
        var transport = new SleepingMouseTransport();
        var reader = new RazerDeviceTelemetryReader(transport, RazerDeviceRegistry.BuiltIn);
        var asleep = await reader.ReadAsync([mouse]);
        if (!asleep.ViperWirelessLinkDown || asleep.Errors.Count != 0 ||
            !transport.Commands.SequenceEqual(new byte[] { 0x80, 0x85, 0xBF }))
            throw new InvalidOperationException("Expected two timeouts and one receiver query.");

        transport.Commands.Clear();
        transport.Responsive = true;
        var other = await reader.ReadLiveAsync([mouse with { InstanceId = "b" }]);
        if (other.ViperWirelessLinkDown || other.ViperBatteryPercent != 100 || transport.Commands.Single() != 0x80)
            throw new InvalidOperationException("A sleeping receiver masked another mouse.");

        transport.Commands.Clear();
        var awake = await reader.ReadAsync([mouse]);
        if (awake.ViperWirelessLinkDown || awake.ViperBatteryPercent != 100 || transport.Commands.Contains(0xBF))
            throw new InvalidOperationException("A responsive mouse was gated by an idle link.");
    }

    private sealed class SleepingMouseTransport : IRazerFeatureTransport
    {
        internal readonly List<byte> Commands = [];
        internal bool Responsive;

        public Task<byte[]> QueryAsync(string devicePath, byte transactionId, byte dataSize, byte commandClass, byte commandId,
            ReadOnlyMemory<byte> arguments, TimeSpan deviceWait, CancellationToken cancellationToken,
            bool allowRemainingPacketsMismatch = false)
        {
            Commands.Add(commandId);
            byte[] data = (commandClass, commandId) switch
            {
                (0, 0xBF) => [1, 0, 0, 0xB8],
                (7, 0x80) when Responsive => [0, 255],
                _ => throw new RazerDeviceTimeoutException("No reply"),
            };
            var response = RazerFeatureReport.CreateRequest(transactionId, dataSize, commandClass, commandId, data).ToArray();
            response[1] = 2;
            return Task.FromResult(response);
        }
    }
}
#endif
