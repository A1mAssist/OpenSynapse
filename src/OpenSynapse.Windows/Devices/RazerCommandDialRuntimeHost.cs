using System.Runtime.InteropServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Owns the 028D Command Dial host runtimes by device instance. Mouse horizontal
/// wheel frames are attributed by raw-input device path, and the physical dial
/// press is observed from the existing private-key reader. The host keeps running
/// across device-page selection and stops per instance on disconnect, profile
/// switch, or app shutdown.
/// </summary>
public sealed class RazerCommandDialRuntimeHost : IAsyncDisposable
{
    private const ushort RazerVendorId = 0x1532;
    private const ushort LeftKnobKeyCode = 96;
    private const ushort MouseHwheelFlag = 0x0800;

    private sealed record Entry(
        RazerCommandDialRuntime Runtime,
        string InstanceId,
        ushort ProductId,
        string? DevicePath,
        bool HasCustomModes);

    private readonly object _gate = new();
    private readonly object _subscriptionGate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _physicalKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Action<string>? _log;
    private readonly Func<ushort, IRazerCommandDialOutput>? _outputFactory;
    private readonly Func<bool> _isShiftDown;
    private IDisposable? _rawSubscription;
    private bool _privateKeySubscribed;
    private bool _paused;
    private bool _disposed;

    public RazerCommandDialRuntimeHost(
        Action<string>? log = null,
        Func<ushort, IRazerCommandDialOutput>? outputFactory = null,
        Func<bool>? isShiftDown = null)
    {
        _log = log;
        _outputFactory = outputFactory;
        _isShiftDown = isShiftDown ?? IsShiftPressed;
    }

    /// <summary>Raised when the physical Command Dial is pressed on a device with custom modes.</summary>
    public event Action<string, bool>? KnobPressed;
    public event Action<string>? StateChanged;

    public bool HasRuntime(string instanceId)
    {
        lock (_gate) return _entries.ContainsKey(instanceId);
    }

    public bool HasActiveHostOutput(string instanceId)
    {
        lock (_gate)
        {
            return _entries.TryGetValue(instanceId, out var entry) &&
                entry.Runtime.IsHostActive;
        }
    }

    public async Task ConfigureAsync(
        RazerHidDeviceConnection connection,
        RazerCommandDialSettings settings,
        IReadOnlyList<RazerKnobStage> builtInStages,
        IReadOnlyList<MacroDefinition> macros,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(settings);
        var productId = connection.Definition.ProductId;
        if (!RazerCommandDialProfile.Supports(productId))
            throw new NotSupportedException(
                "Custom Command Dial modes are enabled only for BlackWidow V4 Pro (028D).");
        var normalized = RazerCommandDialProfile.NormalizeAndValidate(settings, productId);
        var canonical = RazerProductAliases.Canonical(productId);
        RazerCommandDialRuntime runtime;
        var created = false;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_entries.TryGetValue(connection.InstanceId, out var existing))
            {
                runtime = existing.Runtime;
            }
            else
            {
                runtime = new RazerCommandDialRuntime(
                    canonical,
                    _outputFactory?.Invoke(canonical),
                    _log);
                created = true;
            }
            _entries[connection.InstanceId] = new Entry(
                runtime,
                connection.InstanceId,
                canonical,
                connection.DevicePath,
                normalized.CustomModes.Count > 0);
            if (!string.IsNullOrWhiteSpace(connection.DevicePath))
                _paths[connection.DevicePath] = connection.InstanceId;
        }

        try
        {
            await runtime.ConfigureAsync(
                new RazerCommandDialRuntimeConfiguration(
                    canonical,
                    normalized.ActiveModeUid,
                    normalized.CustomModes,
                    builtInStages ?? [],
                    macros ?? []),
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (created)
            {
                lock (_gate)
                {
                    if (_entries.TryGetValue(connection.InstanceId, out var current) &&
                        ReferenceEquals(current.Runtime, runtime))
                        _entries.Remove(connection.InstanceId);
                }
                await runtime.DisposeAsync().ConfigureAwait(false);
                UpdateSubscriptions();
            }
            throw;
        }

        UpdateSubscriptions();
        RaiseStateChanged(connection.InstanceId);
    }

    public async Task PauseAsync(CancellationToken cancellationToken = default)
    {
        RazerCommandDialRuntime[] runtimes;
        lock (_gate)
        {
            if (_disposed || _paused) return;
            _paused = true;
            runtimes = _entries.Values.Select(entry => entry.Runtime).Distinct().ToArray();
        }
        UpdateSubscriptions();
        foreach (var runtime in runtimes)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await runtime.PauseAsync().ConfigureAwait(false);
        }
    }

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RazerCommandDialRuntime[] runtimes;
        lock (_gate)
        {
            if (_disposed || !_paused) return Task.CompletedTask;
            _paused = false;
            runtimes = _entries.Values.Select(entry => entry.Runtime).Distinct().ToArray();
        }
        foreach (var runtime in runtimes) runtime.Resume();
        UpdateSubscriptions();
        return Task.CompletedTask;
    }

    public async Task RemoveAsync(
        string instanceId, CancellationToken cancellationToken = default)
    {
        Entry? removed;
        lock (_gate)
        {
            if (!_entries.Remove(instanceId, out removed)) return;
            RemovePaths(instanceId);
        }
        UpdateSubscriptions();
        if (removed is not null)
        {
            await removed.Runtime.DisposeAsync().ConfigureAwait(false);
            RaiseStateChanged(instanceId);
        }
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Stops runtimes whose device disappeared or is no longer ready. Existing
    /// instances keep their actions; a reconnect updates the device-path binding.
    /// </summary>
    public async Task PruneAsync(
        IReadOnlyCollection<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connections);
        var live = connections
            .Where(connection => connection.IsReady &&
                RazerCommandDialProfile.Supports(connection.Definition.ProductId))
            .GroupBy(connection => connection.InstanceId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var removed = new List<Entry>();
        var changed = false;
        lock (_gate)
        {
            if (_entries.Count == 0) return;
            foreach (var (instanceId, entry) in _entries.ToArray())
            {
                if (!live.TryGetValue(instanceId, out var connection))
                {
                    _entries.Remove(instanceId);
                    RemovePaths(instanceId);
                    removed.Add(entry);
                    continue;
                }
                if (!string.Equals(entry.DevicePath, connection.DevicePath, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(entry.DevicePath))
                        _paths.Remove(entry.DevicePath);
                    _entries[instanceId] = entry with { DevicePath = connection.DevicePath };
                    if (!string.IsNullOrWhiteSpace(connection.DevicePath))
                        _paths[connection.DevicePath] = instanceId;
                    changed = true;
                }
            }
        }
        if (removed.Count > 0 || changed) UpdateSubscriptions();
        foreach (var entry in removed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await entry.Runtime.DisposeAsync().ConfigureAwait(false);
            RaiseStateChanged(entry.InstanceId);
        }
    }

    /// <summary>Processes a raw mouse frame (used by RawInputRouter and tests).</summary>
    internal void ProcessRawFrame(RawInputFrame frame)
    {
        lock (_gate)
        {
            if (_disposed || _paused) return;
        }
        if (!frame.IsMouse ||
            (frame.MouseFlags & MouseHwheelFlag) == 0 ||
            frame.WheelDelta == 0)
            return;
        if (!DeviceIdParser.TryParse(frame.DevicePath, out var vendorId, out var productId) ||
            vendorId != RazerVendorId ||
            !RazerCommandDialProfile.Supports(productId))
            return;
        var runtime = ResolveRuntimeForPath(frame.DevicePath, out _);
        runtime?.HandleRotation(frame.WheelDelta);
    }

    /// <summary>
    /// Processes the physical Command Dial click (private key 96) on 028D.
    /// Only devices that have custom modes configured are intercepted, so a
    /// built-in-only keyboard keeps its original behavior untouched.
    /// </summary>
    internal bool ProcessPrivateKey(MacroInput input, bool isDown, bool reverse)
    {
        if (!isDown) return false;
        if (input.Kind != MacroInputKind.RazerKey ||
            input.RazerKeyCode != LeftKnobKeyCode ||
            input.DeviceId is <= 0 or > 0xFFFF ||
            !RazerCommandDialProfile.Supports((ushort)input.DeviceId))
            return false;
        string? instanceId = null;
        lock (_gate)
        {
            if (_disposed || _paused) return false;
            if (!string.IsNullOrWhiteSpace(input.InstanceId) &&
                _entries.TryGetValue(input.InstanceId, out var direct))
            {
                if (direct.Runtime.HasAnyCustomModes) instanceId = direct.InstanceId;
            }
            else
            {
                var candidates = _entries.Values
                    .Where(entry => entry.ProductId == RazerCommandDialProfile.SupportedProductId)
                    .ToArray();
                if (candidates.Length == 1 && candidates[0].Runtime.HasAnyCustomModes)
                    instanceId = candidates[0].InstanceId;
            }
        }
        if (instanceId is null) return false;
        try
        {
            KnobPressed?.Invoke(instanceId, reverse);
        }
        catch (Exception exception)
        {
            _log?.Invoke($"command dial knob press observer failed: {exception.Message}");
        }
        return true;
    }

    private void OnPrivateKeyObserved(MacroInput input, bool isDown) =>
        _ = ProcessPrivateKey(input, isDown, _isShiftDown());

    private void OnRawFrame(RawInputFrame frame) => ProcessRawFrame(frame);

    private RazerCommandDialRuntime? ResolveRuntimeForPath(
        string devicePath, out string? instanceId)
    {
        instanceId = null;
        if (string.IsNullOrWhiteSpace(devicePath)) return null;
        lock (_gate)
        {
            if (_paths.TryGetValue(devicePath, out var mapped) &&
                _entries.TryGetValue(mapped, out var direct))
            {
                instanceId = direct.InstanceId;
                return direct.Runtime;
            }
            var candidates = _entries.Values
                .Where(entry => entry.ProductId == RazerCommandDialProfile.SupportedProductId)
                .ToArray();
            if (candidates.Length == 1)
            {
                instanceId = candidates[0].InstanceId;
                return candidates[0].Runtime;
            }
            if (candidates.Length == 0) return null;
        }

        if (!_physicalKeys.TryGetValue(devicePath, out var physicalKey))
        {
            try { physicalKey = WindowsHidDiscovery.GetPhysicalDeviceKey(devicePath); }
            catch { physicalKey = string.Empty; }
            lock (_gate) _physicalKeys[devicePath] = physicalKey;
        }
        if (string.IsNullOrWhiteSpace(physicalKey)) return null;
        lock (_gate)
        {
            if (_entries.TryGetValue(physicalKey, out var matched))
            {
                instanceId = matched.InstanceId;
                return matched.Runtime;
            }
        }
        return null;
    }

    private void UpdateSubscriptions()
    {
        lock (_subscriptionGate)
        {
            bool needsInput;
            bool disposed;
            lock (_gate)
            {
                disposed = _disposed;
                needsInput = !disposed && !_paused && _entries.Values.Any(entry =>
                    entry.HasCustomModes || entry.Runtime.HasAnyCustomModes);
            }
            if (needsInput && _rawSubscription is null)
            {
                try
                {
                    _rawSubscription = RawInputRouter.Subscribe(
                        OnRawFrame, includeMouse: true);
                }
                catch (Exception exception)
                {
                    _log?.Invoke(
                        $"command dial raw input unavailable: {exception.Message}");
                }
            }
            else if (!needsInput && _rawSubscription is not null)
            {
                _rawSubscription.Dispose();
                _rawSubscription = null;
            }

            if (needsInput && !_privateKeySubscribed)
            {
                RazerPrivateKeyInput.Observed += OnPrivateKeyObserved;
                _privateKeySubscribed = true;
            }
            else if ((!needsInput || disposed) && _privateKeySubscribed)
            {
                RazerPrivateKeyInput.Observed -= OnPrivateKeyObserved;
                _privateKeySubscribed = false;
            }
        }
    }

    private void RemovePaths(string instanceId)
    {
        foreach (var pair in _paths.Where(pair =>
            string.Equals(pair.Value, instanceId, StringComparison.OrdinalIgnoreCase)).ToArray())
            _paths.Remove(pair.Key);
    }

    private void RaiseStateChanged(string instanceId)
    {
        try { StateChanged?.Invoke(instanceId); }
        catch (Exception exception)
        {
            _log?.Invoke($"command dial state observer failed: {exception.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<Entry> entries;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            entries = _entries.Values.ToList();
            _entries.Clear();
            _paths.Clear();
            _physicalKeys.Clear();
        }
        UpdateSubscriptions();
        foreach (var entry in entries)
        {
            try
            {
                await entry.Runtime.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                _log?.Invoke(
                    $"command dial shutdown failed for {entry.InstanceId}: {exception.Message}");
            }
        }
    }

    private static bool IsShiftPressed() => (GetAsyncKeyState(0x10) & 0x8000) != 0;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int virtualKey);
}
