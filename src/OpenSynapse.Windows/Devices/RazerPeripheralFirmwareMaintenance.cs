namespace OpenSynapse.Windows.Devices;

/// <summary>Drains and pauses commands for one physical peripheral while its official updater runs.</summary>
public static class RazerPeripheralFirmwareMaintenance
{
    private static readonly object Sync = new();
    private static readonly Dictionary<string, DeviceState> Devices = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Endpoints = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> RelatedInstances = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AsyncLocal<Operation?> CurrentOperation = new();

    /// <summary>Raised on the changing thread; UI subscribers must dispatch to their UI thread.</summary>
    public static event EventHandler? Changed;

    public static void RegisterEndpoint(ushort productId, string devicePath, string instanceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        lock (Sync)
        {
            var identity = ResolveIdentity(instanceId);
            if (Endpoints.TryGetValue(devicePath, out var physical) &&
                !StringComparer.OrdinalIgnoreCase.Equals(identity, ResolveIdentity(physical)))
                RelatedInstances[identity] = ResolveIdentity(physical);
            else Endpoints[devicePath] = identity;
        }
    }

    public static string GetInstanceId(ushort productId, string devicePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(devicePath);
        lock (Sync) return ResolveIdentity(devicePath);
    }

    public static bool IsMaintained(ushort productId, string instanceId) => Find(productId, instanceId) is not null;

    public static Session? Find(ushort productId, string instanceId)
    {
        lock (Sync) return Devices.TryGetValue(ResolveIdentity(instanceId), out var state) ? state.Session : null;
    }

    public static async Task<Session> BeginAsync(
        ushort productId, string instanceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        cancellationToken.ThrowIfCancellationRequested();
        if (StringComparer.OrdinalIgnoreCase.Equals(instanceId, $"1532:{productId:X4}"))
            throw new InvalidOperationException("A physical peripheral identity is required before starting firmware maintenance.");
        Session session;
        Task drained;
        lock (Sync)
        {
            var identity = ResolveIdentity(instanceId);
            var state = GetState(identity);
            if (state.Session is not null)
                throw new InvalidOperationException(
                    "This peripheral already has an active firmware maintenance session.");
            session = new Session(productId, identity, state);
            state.Session = session;
            drained = state.ActiveOperations == 0 ? Task.CompletedTask :
                (state.Drained ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
        }
        try
        {
            Changed?.Invoke(null, EventArgs.Empty);
            await drained.WaitAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            lock (Sync)
                if (!ReferenceEquals(session._state.Session, session))
                    throw new OperationCanceledException("Firmware maintenance was ended while waiting for the peripheral.");
            return session;
        }
        catch
        {
            session.Dispose();
            throw;
        }
    }

    // Enter synchronously so the admitted operation flows through all its read-back/rollback awaits.
    internal static IDisposable EnterOperation(ushort productId, string instanceId)
    {
        lock (Sync)
        {
            var identity = ResolveIdentity(instanceId);
            var state = GetState(identity);
            var inherited = CurrentOperation.Value;
            var admitted = false;
            for (var operation = inherited; operation is not null; operation = operation.Previous)
                if (!operation.Disposed && StringComparer.OrdinalIgnoreCase.Equals(operation.Identity, identity))
                {
                    admitted = true;
                    break;
                }
            if (state.Session is not null && !admitted)
                throw new RazerPeripheralFirmwareMaintenanceException(
                    "This peripheral is paused for its official firmware updater. Finish firmware maintenance before sending device commands.");
            state.ActiveOperations++;
            var scope = new Operation(identity, state, inherited);
            CurrentOperation.Value = scope;
            return scope;
        }
    }

    internal static IDisposable EnterEndpointOperation(string devicePath) => EnterOperation(0, devicePath);

    internal static IDisposable? TryEnterOperation(ushort productId, string instanceId)
    {
        try { return EnterOperation(productId, instanceId); }
        catch (RazerPeripheralFirmwareMaintenanceException) { return null; }
    }

    private static string ResolveIdentity(string identity)
    {
        if (Endpoints.TryGetValue(identity, out var registered)) identity = registered;
        while (RelatedInstances.TryGetValue(identity, out var related)) identity = related;
        return identity.StartsWith(@"\\?\hid#", StringComparison.OrdinalIgnoreCase)
            ? WindowsHidDiscovery.GetPhysicalDeviceKey(identity) : identity;
    }

    private static DeviceState GetState(string identity)
    {
        if (!Devices.TryGetValue(identity, out var state)) Devices[identity] = state = new DeviceState();
        return state;
    }

    internal sealed class DeviceState
    {
        internal int ActiveOperations;
        internal TaskCompletionSource? Drained;
        internal Session? Session;
    }

    private sealed class Operation(string identity, DeviceState state, Operation? previous) : IDisposable
    {
        internal string Identity { get; } = identity;
        internal Operation? Previous { get; } = previous;
        internal bool Disposed { get; private set; }

        public void Dispose()
        {
            lock (Sync)
            {
                if (Disposed) return;
                Disposed = true;
                if (ReferenceEquals(CurrentOperation.Value, this)) CurrentOperation.Value = Previous;
                if (--state.ActiveOperations == 0)
                {
                    state.Drained?.TrySetResult();
                    state.Drained = null;
                }
            }
        }
    }

    public sealed class Session : IDisposable
    {
        internal readonly DeviceState _state;
        private bool _disposed;

        internal Session(ushort productId, string instanceId, DeviceState state)
        {
            ProductId = productId;
            InstanceId = instanceId;
            _state = state;
        }

        public ushort ProductId { get; }
        public string InstanceId { get; }
        public string? InitialVersion { get; set; }
        public string? TargetVersion { get; set; }
        public bool CanCompareDeviceVersion { get; set; } = true;

        public void Dispose()
        {
            lock (Sync)
            {
                if (_disposed) return;
                _disposed = true;
                if (ReferenceEquals(_state.Session, this)) _state.Session = null;
            }
            Changed?.Invoke(null, EventArgs.Empty);
        }
    }
}

public sealed class RazerPeripheralFirmwareMaintenanceException(string message) : InvalidOperationException(message)
{
}
