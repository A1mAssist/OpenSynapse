using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Host-side dynamic keystroke playback for Huntsman V3 Pro Mini 8KHz (02D1).
/// Stage order matches Razer's middleware:
/// DownTop -> DownBottom -> UpBottom -> UpTop -> Idle.
/// Continuous slots are held over their first..last continuous stage range,
/// Once slots emit a 10 ms pulse, and interrupts release every active host
/// output for the gesture until the physical key is fully released.
/// </summary>
public sealed class RazerDynamicKeystrokeRuntime : IAsyncDisposable
{
    public const ushort ProductId = RazerDynamicKeystrokeConfiguration.SupportedProductId;
    private static readonly TimeSpan OncePulse = TimeSpan.FromMilliseconds(10);

    private readonly IMacroInputSink _sink;
    private readonly Action<string>? _log;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<byte, KeyRuntime> _keys = [];
    private readonly Dictionary<byte, ushort> _depths = [];
    private readonly Dictionary<OwnerKey, DynamicKeystrokeAction> _owners = [];
    private readonly Dictionary<OutputKey, HeldOutput> _outputs = [];
    private readonly Dictionary<OwnerKey, CancellationTokenSource> _pulses = [];
    private readonly HashSet<byte> _suppressedUntilRelease = [];
    private RazerDynamicKeystrokeConfiguration _configuration =
        new() { ProductId = ProductId, Enabled = false };
    private long _pulseSequence;
    private bool _disposed;

    public RazerDynamicKeystrokeRuntime(
        IMacroInputSink sink,
        Action<string>? log = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        ushort productId = ProductId)
    {
        if (productId != ProductId)
        {
            throw new NotSupportedException(
                "Dynamic keystroke playback is enabled only for Huntsman V3 Pro Mini 8KHz (02D1).");
        }
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _log = log;
        _delay = delay ?? (static (duration, token) => Task.Delay(duration, token));
    }

    public RazerDynamicKeystrokeConfiguration Configuration => _configuration.Clone();
    public bool HasActiveOutputs => _outputs.Count > 0 || _owners.Count > 0;

    public async Task ReplaceConfigurationAsync(
        RazerDynamicKeystrokeConfiguration configuration,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var normalized = configuration.NormalizeAndValidate(ProductId);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var heldKeys = _depths.Keys.ToArray();
            await ReleaseAllCoreAsync().ConfigureAwait(false);
            _configuration = normalized;
            _keys.Clear();
            foreach (var keyId in heldKeys)
            {
                // A key held across profile/config replacement must be released
                // before it can start the new gesture.
                _suppressedUntilRelease.Add(keyId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ProcessDepthReportAsync(
        ReadOnlyMemory<byte> report,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<RazerAnalogDepthSample> samples;
        try
        {
            samples = RazerAnalogDepthReport.Parse(report.Span);
        }
        catch (InvalidDataException exception)
        {
            _log?.Invoke($"dynamic keystroke report rejected: {exception.Message}");
            await FailSafeReleaseAsync().ConfigureAwait(false);
            throw;
        }

        var depths = new Dictionary<byte, ushort>(samples.Count);
        foreach (var sample in samples)
        {
            depths[sample.KeyId] = sample.Depth;
        }
        await ProcessDepthsAsync(depths, cancellationToken).ConfigureAwait(false);
    }

    public async Task ProcessDepthsAsync(
        IReadOnlyDictionary<byte, ushort> reportDepths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reportDepths);
        if (!AnalogKeyboardLayouts.TryGet(ProductId, out var layout))
        {
            throw new InvalidOperationException("The 02D1 keyboard layout is unavailable.");
        }
        var validKeys = layout.Keys.Select(key => key.KeyId).ToHashSet();
        foreach (var keyId in reportDepths.Keys)
        {
            if (!validKeys.Contains(keyId))
            {
                await ReleaseAllAsync(CancellationToken.None).ConfigureAwait(false);
                throw new InvalidDataException(
                    $"Analog depth input contains unknown firmware key 0x{keyId:X2}.");
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var next = new Dictionary<byte, ushort>();
            foreach (var keyId in validKeys)
            {
                next[keyId] = reportDepths.TryGetValue(keyId, out var depth) ? depth : (ushort)0;
            }

            var pressedNow = new HashSet<byte>();
            foreach (var (keyId, depth) in next)
            {
                var previous = _depths.GetValueOrDefault(keyId);
                if (previous == 0 && depth > 0)
                {
                    pressedNow.Add(keyId);
                }
            }

            try
            {
                if (_configuration.Enabled && _configuration.InterruptsEnabled && pressedNow.Count > 0)
                {
                    await ApplyInterruptsAsync(pressedNow).ConfigureAwait(false);
                }

                if (_configuration.Enabled)
                {
                    var configured = _configuration.Keys.OrderBy(key => key.KeyId).ToArray();
                    foreach (var key in configured)
                    {
                        await AdvanceKeyAsync(
                            key, _depths.GetValueOrDefault(key.KeyId), next[key.KeyId])
                            .ConfigureAwait(false);
                    }
                }

                foreach (var keyId in _suppressedUntilRelease.ToArray())
                {
                    if (next[keyId] == 0)
                    {
                        _suppressedUntilRelease.Remove(keyId);
                    }
                }
                _depths.Clear();
                foreach (var (keyId, depth) in next)
                {
                    if (depth > 0)
                    {
                        _depths[keyId] = depth;
                    }
                }
            }
            catch (Exception inputError)
            {
                try
                {
                    await ReleaseAllCoreAsync().ConfigureAwait(false);
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException(inputError, cleanupError);
                }
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task ReleaseAllAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ReleaseAllCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                await ReleaseAllCoreAsync().ConfigureAwait(false);
                return;
            }
            _disposed = true;
            await ReleaseAllCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task FailSafeReleaseAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var heldKeys = _depths.Keys.ToArray();
            await ReleaseAllCoreAsync().ConfigureAwait(false);
            foreach (var keyId in heldKeys)
            {
                // A malformed report cannot prove the key was released. Keep it
                // suppressed until a later valid report reports depth zero.
                _suppressedUntilRelease.Add(keyId);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task ApplyInterruptsAsync(HashSet<byte> pressedNow)
    {
        var dedicated = _configuration.InterruptKeyIds.ToHashSet();
        foreach (var (keyId, state) in _keys.ToArray())
        {
            var interrupted = pressedNow.Any(input =>
                input != keyId &&
                (_configuration.InterruptMode == DynamicKeystrokeInterruptMode.Any ||
                    dedicated.Contains(input)));
            if (!interrupted) continue;
            var gestureActive = _depths.GetValueOrDefault(keyId) > 0;
            var hasOutput = _owners.Keys.Any(owner => owner.KeyId == keyId) ||
                _pulses.Keys.Any(owner => owner.KeyId == keyId);
            if (!gestureActive && !hasOutput) continue;
            if (gestureActive)
            {
                state.Interrupted = true;
            }
            await ReleaseKeyOwnersAsync(keyId).ConfigureAwait(false);
            if (!gestureActive)
            {
                state.Interrupted = false;
                _keys.Remove(keyId);
            }
        }
    }

    private async Task AdvanceKeyAsync(
        RazerDynamicKeystrokeKey key, ushort previousDepth, ushort depth)
    {
        if (_suppressedUntilRelease.Contains(key.KeyId))
        {
            if (depth == 0)
            {
                _suppressedUntilRelease.Remove(key.KeyId);
            }
            return;
        }
        if (!_keys.TryGetValue(key.KeyId, out var state))
        {
            state = new KeyRuntime();
            _keys[key.KeyId] = state;
        }

        if (state.Interrupted)
        {
            if (depth == 0)
            {
                state.Interrupted = false;
                state.Stage = KeyStage.Idle;
                _keys.Remove(key.KeyId);
            }
            return;
        }

        if (depth > previousDepth)
        {
            if (previousDepth < key.DownTopThreshold && depth >= key.DownTopThreshold)
            {
                await EnterStageAsync(key, 0).ConfigureAwait(false);
                state.Stage = KeyStage.DownTop;
            }
            if (previousDepth < key.DownBottomThreshold && depth >= key.DownBottomThreshold)
            {
                await EnterStageAsync(key, 1).ConfigureAwait(false);
                state.Stage = KeyStage.DownBottom;
            }
        }
        else if (depth < previousDepth)
        {
            if (previousDepth > key.UpBottomThreshold && depth <= key.UpBottomThreshold)
            {
                await EnterStageAsync(key, 2).ConfigureAwait(false);
                state.Stage = KeyStage.UpBottom;
            }
            if (previousDepth > key.UpTopThreshold && depth <= key.UpTopThreshold)
            {
                await EnterStageAsync(key, 3).ConfigureAwait(false);
                state.Stage = KeyStage.UpTop;
            }
        }

        if (depth == 0)
        {
            await ReleaseContinuousKeyAsync(key.KeyId).ConfigureAwait(false);
            state.Stage = KeyStage.Idle;
            if (!state.Interrupted &&
                !_owners.Keys.Any(owner => owner.KeyId == key.KeyId) &&
                !_pulses.Keys.Any(owner => owner.KeyId == key.KeyId))
            {
                _keys.Remove(key.KeyId);
            }
        }
    }

    private async Task EnterStageAsync(RazerDynamicKeystrokeKey key, int stage)
    {
        var desired = new HashSet<byte>();
        var onceSlots = new List<byte>();
        for (byte slotIndex = 0; slotIndex < key.Slots.Count && slotIndex < 4; slotIndex++)
        {
            var slot = key.Slots[slotIndex];
            if (slot.Action.IsEmpty) continue;
            var first = -1;
            var last = -1;
            for (var index = 0; index < 4; index++)
            {
                if (slot.TriggerAt(index) != DynamicKeystrokeTrigger.Continuous) continue;
                if (first < 0) first = index;
                last = index;
            }
            if (first >= 0 && stage >= first && stage <= last)
            {
                desired.Add(slotIndex);
            }
            if (slot.TriggerAt(stage) == DynamicKeystrokeTrigger.Once)
            {
                onceSlots.Add(slotIndex);
            }
        }

        for (byte slotIndex = 0; slotIndex < key.Slots.Count && slotIndex < 4; slotIndex++)
        {
            var owner = OwnerKey.Continuous(key.KeyId, slotIndex);
            if (_owners.ContainsKey(owner) && !desired.Contains(slotIndex))
            {
                await ReleaseOwnerAsync(owner).ConfigureAwait(false);
            }
        }
        foreach (var slotIndex in desired.Order())
        {
            var owner = OwnerKey.Continuous(key.KeyId, slotIndex);
            if (!_owners.ContainsKey(owner))
            {
                await PressOwnerAsync(owner, key.Slots[slotIndex].Action, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        foreach (var slotIndex in onceSlots)
        {
            var owner = new OwnerKey(true, key.KeyId, slotIndex,
                Interlocked.Increment(ref _pulseSequence));
            await StartOncePulseAsync(owner, key.Slots[slotIndex].Action).ConfigureAwait(false);
        }
    }

    private async Task ReleaseKeyOwnersAsync(byte keyId)
    {
        foreach (var owner in _owners.Keys.Where(owner => owner.KeyId == keyId).ToArray())
        {
            await ReleaseOwnerAsync(owner).ConfigureAwait(false);
        }
        foreach (var (owner, cancellation) in _pulses.Where(pair => pair.Key.KeyId == keyId).ToArray())
        {
            _pulses.Remove(owner);
            cancellation.Cancel();
            await ReleaseOwnerAsync(owner).ConfigureAwait(false);
        }
    }

    private async Task ReleaseContinuousKeyAsync(byte keyId)
    {
        foreach (var owner in _owners.Keys
            .Where(owner => owner.KeyId == keyId && !owner.Once).ToArray())
        {
            await ReleaseOwnerAsync(owner).ConfigureAwait(false);
        }
    }

    private async Task StartOncePulseAsync(OwnerKey owner, DynamicKeystrokeAction action)
    {
        await PressOwnerAsync(owner, action, CancellationToken.None).ConfigureAwait(false);
        var cancellation = new CancellationTokenSource();
        _pulses[owner] = cancellation;
        _ = CompletePulseAsync(owner, cancellation);
    }

    private async Task CompletePulseAsync(OwnerKey owner, CancellationTokenSource cancellation)
    {
        try
        {
            await _delay(OncePulse, cancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _log?.Invoke($"dynamic keystroke pulse failed: {exception.Message}");
        }
        finally
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_pulses.Remove(owner))
                {
                    try
                    {
                        await ReleaseOwnerAsync(owner).ConfigureAwait(false);
                    }
                    catch (Exception exception)
                    {
                        _log?.Invoke($"dynamic keystroke pulse release failed: {exception.Message}");
                    }
                }
            }
            finally
            {
                cancellation.Dispose();
                _gate.Release();
            }
        }
    }

    private async Task PressOwnerAsync(
        OwnerKey owner,
        DynamicKeystrokeAction action,
        CancellationToken cancellationToken)
    {
        if (_owners.ContainsKey(owner)) return;
        var inputs = RazerKeypadMappingRuntime.KeyboardOutputsForHost(
            action.Modifiers, action.HidUsage).Select(input => input.Clone()).ToArray();
        if (inputs.Length == 0)
        {
            throw new InvalidDataException("Dynamic keystroke action does not encode any output.");
        }

        var acquired = new List<OutputKey>(inputs.Length);
        var injected = new List<OutputKey>(inputs.Length);
        try
        {
            foreach (var input in inputs)
            {
                var key = OutputKey.From(input);
                if (_outputs.TryGetValue(key, out var held))
                {
                    held.Owners++;
                    acquired.Add(key);
                }
                else
                {
                    _outputs[key] = new HeldOutput(input);
                    acquired.Add(key);
                    injected.Add(key);
                }
            }
            foreach (var key in injected)
            {
                await SendAsync(_outputs[key].Input, true, cancellationToken).ConfigureAwait(false);
            }
            _owners[owner] = action.Clone();
        }
        catch
        {
            for (var index = injected.Count - 1; index >= 0; index--)
            {
                var key = injected[index];
                if (!_outputs.Remove(key, out var held)) continue;
                try { await SendAsync(held.Input, false, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception exception) { _log?.Invoke($"dynamic keystroke rollback failed: {exception.Message}"); }
            }
            foreach (var key in acquired)
            {
                if (_outputs.TryGetValue(key, out var held) && held.Owners > 1)
                {
                    held.Owners--;
                }
            }
            throw;
        }
    }

    private async Task ReleaseOwnerAsync(OwnerKey owner)
    {
        if (!_owners.Remove(owner, out var action)) return;
        var errors = new List<Exception>();
        var inputs = RazerKeypadMappingRuntime.KeyboardOutputsForHost(
            action.Modifiers, action.HidUsage).Select(input => input.Clone()).ToArray();
        for (var index = inputs.Length - 1; index >= 0; index--)
        {
            var key = OutputKey.From(inputs[index]);
            if (!_outputs.TryGetValue(key, out var held)) continue;
            held.Owners--;
            if (held.Owners > 0) continue;
            try
            {
                await SendAsync(held.Input, false, CancellationToken.None).ConfigureAwait(false);
                _outputs.Remove(key);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }
        if (errors.Count > 0)
        {
            throw new AggregateException("Could not release dynamic keystroke output.", errors);
        }
    }

    private async Task ReleaseAllCoreAsync()
    {
        foreach (var cancellation in _pulses.Values)
        {
            cancellation.Cancel();
        }
        _pulses.Clear();
        _owners.Clear();
        _keys.Clear();
        _depths.Clear();
        _suppressedUntilRelease.Clear();

        var errors = new List<Exception>();
        foreach (var (key, held) in _outputs.Reverse().ToArray())
        {
            try
            {
                await SendAsync(held.Input, false, CancellationToken.None).ConfigureAwait(false);
                _outputs.Remove(key);
            }
            catch (Exception exception)
            {
                errors.Add(exception);
            }
        }
        if (errors.Count > 0)
        {
            throw new AggregateException("Could not release all dynamic keystroke outputs.", errors);
        }
    }

    private Task SendAsync(MacroInput input, bool isDown, CancellationToken cancellationToken) =>
        _sink.SendAsync(new MacroStep
        {
            Kind = MacroStepKind.Input,
            Input = input.Clone(),
            IsDown = isDown,
            AutoRelease = false,
        }, cancellationToken);

    private enum KeyStage
    {
        Idle,
        DownTop,
        DownBottom,
        UpBottom,
        UpTop,
    }

    private sealed class KeyRuntime
    {
        public KeyStage Stage;
        public bool Interrupted;
    }

    private sealed class HeldOutput(MacroInput input)
    {
        public MacroInput Input { get; } = input;
        public int Owners { get; set; } = 1;
    }

    private readonly record struct OwnerKey(bool Once, byte KeyId, byte Slot, long Sequence)
    {
        public static OwnerKey Continuous(byte keyId, byte slot) => new(false, keyId, slot, 0);
    }

    private readonly record struct OutputKey(MacroInputKind Kind, int Code, bool Extended)
    {
        public static OutputKey From(MacroInput input) => new(
            input.Kind,
            input.Kind == MacroInputKind.MouseButton
                ? input.MouseButton
                : input.ScanCode == 0
                    ? input.VirtualKey
                    : input.ScanCode | 0x10000,
            input.Extended);
    }
}
