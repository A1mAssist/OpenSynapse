using OpenSynapse.Windows.Protocols;
using Windows.Foundation;
using Windows.Gaming.Input;
using Windows.Gaming.Input.Custom;
using Windows.System;

namespace OpenSynapse.Windows.Devices;

internal static class WindowsGipHeadsetDiscovery
{
    private static readonly ushort[] SupportedProducts =
        [0x0A25, 0x0A27, 0x0A30, 0x0A32, 0x0A41, 0x0A4D, 0x0A50, 0x0A53, 0x0A69];
    // Windows retains registered factories for the process lifetime; register each PID only once.
    private static readonly Factory Controllers = new();
    private static readonly SemaphoreSlim RegistrationGate = new(1, 1);
    private static readonly HashSet<ushort> RegisteredProducts = [];

    internal static event Action DevicesChanged
    {
        add => Controllers.DevicesChanged += value;
        remove => Controllers.DevicesChanged -= value;
    }

    internal static async Task<IReadOnlyList<WindowsGipHeadsetEndpoint>> FindAsync(
        IReadOnlyList<ushort> productIds, CancellationToken cancellationToken)
    {
        await RegistrationGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var changed = Controllers.Changed;
            var registered = false;
            // A wireless Xbox receiver need not expose a Razer USB/HID node.
            foreach (var productId in SupportedProducts)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (RegisteredProducts.Contains(productId)) continue;
                GameControllerFactoryManager.RegisterCustomFactoryForHardwareId(Controllers, 0x1532, productId);
                RegisteredProducts.Add(productId);
                registered = true;
            }
            if (registered && productIds.Any(id => !Controllers.Snapshot().Any(item => item.ProductId == id)))
            {
                try { await changed.WaitAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false); }
                catch (TimeoutException) { }
            }
            return Controllers.Snapshot();
        }
        finally
        {
            RegistrationGate.Release();
        }
    }

    internal sealed class Factory : ICustomGameControllerFactory
    {
        private readonly object _gate = new();
        private readonly HashSet<Controller> _controllers = [];
        private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Changed { get { lock (_gate) return _changed.Task; } }
        internal event Action? DevicesChanged;

        internal WindowsGipHeadsetEndpoint[] Snapshot()
        {
            WindowsGipHeadsetEndpoint[] endpoints;
            lock (_gate) endpoints = _controllers.Select(item => item.Endpoint).ToArray();
            return endpoints.Where(item => item.IsConnected).ToArray();
        }

        public object CreateGameController(IGameControllerProvider provider)
        {
            if (provider is not GipGameControllerProvider gip || provider.HardwareVendorId != 0x1532 ||
                !RazerGipHeadsetProtocol.IsSupported(provider.HardwareProductId)) return null!;
            // SimoneDevice sends class 0 / message 0x0F; the 60-byte payload has no HID report-id prefix.
            return new Controller(new(provider.HardwareProductId,
                frame => gip.SendMessage(GipMessageClass.Command, RazerGipHeadsetProtocol.ReportId, frame),
                () => provider.IsConnected));
        }

        public void OnGameControllerAdded(IGameController value)
        {
            if (value is not Controller controller) return;
            lock (_gate)
            {
                if (!_controllers.Add(controller)) return;
                _changed.TrySetResult();
                _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            DevicesChanged?.Invoke();
        }

        public void OnGameControllerRemoved(IGameController value)
        {
            if (value is not Controller controller) return;
            lock (_gate)
            {
                if (!_controllers.Remove(controller)) return;
                _changed.TrySetResult();
                _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            controller.Endpoint.Disconnect();
            DevicesChanged?.Invoke();
        }
    }

    internal sealed class Controller(WindowsGipHeadsetEndpoint endpoint) : IGameController, IGipGameControllerInputSink
    {
        internal WindowsGipHeadsetEndpoint Endpoint { get; } = endpoint;

        public void OnMessageReceived(ulong timestamp, GipMessageClass messageClass, byte messageId,
            byte sequenceId, byte[] messageBuffer) => Endpoint.Receive(messageId, messageBuffer);

        public void OnKeyReceived(ulong timestamp, byte keyCode, bool isPressed) { }
        public void OnInputResumed(ulong timestamp) { }
        public void OnInputSuspended(ulong timestamp) { }

        // This private controller bridges audio commands; it does not publish game input or user events.
        public Headset Headset => null!;
        public bool IsWireless => true;
        public User User => null!;
        public event TypedEventHandler<IGameController, Headset> HeadsetConnected { add { } remove { } }
        public event TypedEventHandler<IGameController, Headset> HeadsetDisconnected { add { } remove { } }
        public event TypedEventHandler<IGameController, UserChangedEventArgs> UserChanged { add { } remove { } }
    }
}
