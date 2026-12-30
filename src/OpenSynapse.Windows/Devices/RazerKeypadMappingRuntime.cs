using OpenSynapse.Core.Macros;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>Device-scoped mappings for normal-mode keypad filter input.</summary>
public sealed partial class RazerKeypadMappingRuntime : IAsyncDisposable
{
    private readonly string _instanceId;
    public ushort ProductId { get; }
    private readonly IMacroInputSink _sink;
    private readonly HostMappingRuntimeOptions _options;
    private readonly Action<MacroInput, bool, bool>? _inputCallback;
    private readonly Action<IReadOnlyCollection<MacroInput>>? _heldOutputsChanged;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<byte, Press> _pressed = [];
    private readonly Dictionary<OutputKey, HeldOutput> _outputs = [];
    private volatile Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment> _assignments = [];
    private Dictionary<string, Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>> _keymapAssignments =
        new(StringComparer.Ordinal) { [DefaultKeymapId] = [] };
    private volatile IReadOnlyList<RazerKeypadKeymapInfo> _keymapInfos =
        [new(DefaultKeymapId, "Keymap 1")];
    private volatile string _activeKeymapId = DefaultKeymapId;
    private volatile bool _hyperShiftHeld;
    private int _hyperShiftOwners;
    private int _keymapChangeVersion;
    private int _notifiedKeymapVersion;
    private int _keymapStructureVersion;
    private int _notifiedKeymapStructureVersion;
    private bool _releasePending;
    private bool _disposed;
    private readonly bool _useAnalogInput;
    private readonly byte[] _analogLevels = new byte[RazerKeypadInputCatalog.AnalogKeyCount];
    private uint _analogPressed;

    public RazerKeypadMappingRuntime(
        string instanceId,
        IMacroInputSink sink,
        Action<MacroInput, bool, bool>? inputCallback = null,
        Action<IReadOnlyCollection<MacroInput>>? heldOutputsChanged = null,
        ushort productId = RazerKeypadInputCatalog.ProductId,
        bool useAnalogInput = false,
        IRazerVirtualGamepadOutput? virtualGamepad = null)
        : this(instanceId, sink, KeypadOptions(productId, instanceId), inputCallback, heldOutputsChanged, productId)
    {
        if (!RazerKeypadInputCatalog.UsesHostMapping(productId))
            throw new ArgumentOutOfRangeException(nameof(productId), productId, "This keypad uses a different mapping protocol.");
        if (useAnalogInput && productId != RazerKeypadInputCatalog.ProductId)
            throw new ArgumentException("Only Tartarus Pro uses analog report 6.", nameof(useAnalogInput));
        if (virtualGamepad is not null &&
            (!useAnalogInput || productId != RazerKeypadInputCatalog.ProductId))
        {
            throw new ArgumentException(
                "Virtual gamepad output is only available on Tartarus Pro analog input.",
                nameof(virtualGamepad));
        }
        _useAnalogInput = useAnalogInput;
        if (useAnalogInput && productId == RazerKeypadInputCatalog.ProductId)
        {
            if (virtualGamepad is null)
            {
                _initialVirtualGamepadStatus = RazerVirtualGamepadStatus.Unavailable(
                    RazerVirtualGamepadUnavailableReason.NoBackend,
                    "No virtual gamepad backend was provided.");
            }
            else
            {
                _virtualGamepad = new RazerVirtualGamepadPump(virtualGamepad);
                _initialVirtualGamepadStatus = _virtualGamepad.Status;
                _virtualGamepad.StatusChanged += status =>
                {
                    try { VirtualGamepadStatusChanged?.Invoke(status); }
                    catch { /* A status observer must not break output delivery. */ }
                };
            }
        }
        else
        {
            _initialVirtualGamepadStatus = RazerVirtualGamepadStatus.Unsupported;
        }
    }

    internal RazerKeypadMappingRuntime(
        string instanceId,
        IMacroInputSink sink,
        HostMappingRuntimeOptions options,
        Action<MacroInput, bool, bool>? inputCallback = null,
        Action<IReadOnlyCollection<MacroInput>>? heldOutputsChanged = null,
        ushort productId = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ProductId = productId;
        _instanceId = instanceId;
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _inputCallback = inputCallback;
        _heldOutputsChanged = heldOutputsChanged;
        _initialVirtualGamepadStatus = RazerVirtualGamepadStatus.Unsupported;
        if (options.Seed is { Count: > 0 } seed) _assignments = new(seed);
        _keymapAssignments[DefaultKeymapId] = new(_assignments);
        _keymapGamepadBindings[DefaultKeymapId] = [];
    }

    public bool IsHyperShiftHeld => _hyperShiftHeld || (Volatile.Read(ref _keyboardFn) & 1) != 0;
    public string ActiveKeymapId => _activeKeymapId;
    public event Action<string>? ActiveKeymapChanged;
    public event Action? KeymapsChanged;
    public event Action? StateChanged;
    internal Task Completion => _completion.Task;

    public RazerHidButtonAssignment GetAssignment(byte buttonId, byte mode = 0)
    {
        _options.ValidateButton(buttonId, mode);
        return _assignments.TryGetValue((buttonId, mode), out var assignment)
            ? Clone(assignment)
            : _options.DefaultAssignment(buttonId, mode);
    }

    public async Task SetAssignmentAsync(
        RazerHidButtonAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        var copy = CloneValidated(assignment);
        var resetGamepad = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var previous = GetAssignment(copy.ButtonId, copy.Mode);
            var updated = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>(_assignments)
            {
                [(copy.ButtonId, copy.Mode)] = copy with { Actuation = copy.Actuation ?? previous.Actuation },
            };
            _assignments = updated;
            _keymapAssignments[_activeKeymapId] = new(updated);
            var key = (copy.ButtonId, copy.Mode);
            var hadBinding = _keymapGamepadBindings[_activeKeymapId].TryGetValue(key, out var previousBinding);
            var nextBinding = BindingForAssignmentCore(copy, _activeKeymapId);
            if (nextBinding is not null && hadBinding &&
                MatchesGamepadAssignment(previousBinding!, copy))
            {
                nextBinding = previousBinding;
            }
            var bindingsChanged = nextBinding is null
                ? hadBinding
                : !hadBinding || !MatchesGamepadAssignment(previousBinding!, copy);
            if (bindingsChanged)
            {
                var bindings = new Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>(
                    _keymapGamepadBindings[_activeKeymapId]);
                if (nextBinding is null) bindings.Remove(key);
                else bindings[key] = nextBinding;
                _keymapGamepadBindings[_activeKeymapId] = bindings;
                resetGamepad = true;
            }

            if (resetGamepad)
            {
                _ = ResetGamepadCore(disconnect: true);
            }
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        if (resetGamepad)
            await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
    }

    /// <summary>Replaces all overrides; omitted inputs regain their defaults.</summary>
    public async Task ReplaceAssignmentsAsync(
        IEnumerable<RazerHidButtonAssignment> assignments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var replacement = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>();
        foreach (var assignment in assignments)
        {
            var copy = CloneValidated(assignment);
            if (!replacement.TryAdd((copy.ButtonId, copy.Mode), copy))
            {
                throw new ArgumentException("A keypad input has more than one assignment in the same layer.", nameof(assignments));
            }
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            await ReleaseAllCoreAsync().ConfigureAwait(false);
            _assignments = replacement;
            _keymapAssignments[_activeKeymapId] = new(replacement);
            var preservedGamepadBindings = _keymapGamepadBindings[_activeKeymapId].Values
                .Where(binding =>
                    replacement.TryGetValue((binding.ButtonId, binding.Mode), out var replacementAssignment) &&
                    MatchesGamepadAssignment(binding, replacementAssignment))
                .ToArray();
            _keymapGamepadBindings[_activeKeymapId] = NormalizeGamepadBindingsCore(
                _activeKeymapId, replacement, preservedGamepadBindings);
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
    }

    public async Task<bool> ProcessInputAsync(
        BladeMappingInputEvent input,
        CancellationToken cancellationToken = default)
    {
        if (!RazerKeypadInputCatalog.TryResolveInput(input, out var buttonId, ProductId))
        {
            return false;
        }

        // Report 6 owns the Pro's main keys. Filter notifications only suppress their
        // ordinary output; processing both paths would execute one press twice.
        if (_useAnalogInput && RazerKeypadInputCatalog.IsAnalogButton(buttonId)) return true;
        var count = input.Kind == BladeMappingInputKind.MouseWheel
            ? Math.Max(1, Math.Abs((long)input.Code) / 120)
            : 1;
        for (long tick = 0; tick < count; tick++)
        {
            await ProcessButtonAsync(buttonId, input.IsDown, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    // Host-mapped input arrives through the filter driver or analog HID stream,
    // not the low-level hook, so the idle watchdog has to see these edges itself.
    private void NotePhysicalInput()
    {
        if (RazerLegacyMouseMappingCatalog.Find(ProductId) is not null)
            PhysicalInputTracker.NoteMouse();
        else
            PhysicalInputTracker.NoteKeyboard();
    }

    public Task ProcessButtonAsync(
        byte buttonId,
        bool isDown,
        CancellationToken cancellationToken = default) =>
        ProcessButtonCoreAsync(buttonId, isDown, _options.IsWheel(buttonId), cancellationToken);

    // A tilt switch shares its assignment with horizontal wheel pulses but
    // has a real release edge, so it can own a held output or a turbo timer.
    internal Task ProcessTiltEdgeAsync(byte buttonId, bool isDown) =>
        ProcessButtonCoreAsync(buttonId, isDown, isPulse: false, CancellationToken.None);

    private async Task ProcessButtonCoreAsync(
        byte buttonId, bool isDown, bool isPulse, CancellationToken cancellationToken)
    {
        _options.ValidateButton(buttonId, 0);
        NotePhysicalInput();
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try
            {
                if (_releasePending)
                {
                    await ReleaseAllCoreAsync().ConfigureAwait(false);
                }
                // A compatibility wheel packet must not release a held tilt.
                if (isPulse && _pressed.ContainsKey(buttonId)) return;
                if (isDown)
                {
                    await PressAsync(buttonId, cancellationToken, isPulse).ConfigureAwait(false);
                    if (isPulse)
                    {
                        await ReleaseAsync(buttonId).ConfigureAwait(false);
                    }
                    PublishGamepadStateCore();
                }
                else
                {
                    await ReleaseAsync(buttonId).ConfigureAwait(false);
                    PublishGamepadStateCore();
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
            NotifyKeymapChangedIfNeeded();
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
        await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        RazerVirtualGamepadPump? pump;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            _disposed = true;
            // Failed releases remain tracked, so disposal can be retried.
            await ReleaseAllCoreAsync().ConfigureAwait(false);
            _completion.TrySetResult();
            pump = _virtualGamepad;
        }
        finally
        {
            _gate.Release();
        }
        if (pump is not null)
            await pump.DisposeAsync().ConfigureAwait(false);
    }

    private async Task PressAsync(byte buttonId, CancellationToken cancellationToken, bool isPulse = false)
    {
        if (_pressed.TryGetValue(buttonId, out var previous))
        {
            foreach (var key in previous.Outputs)
            {
                var output = _outputs[key].Input;
                if (output.Kind == MacroInputKind.Keyboard && !output.IsModifierKey)
                {
                    await SendAsync(output, true, cancellationToken).ConfigureAwait(false);
                }
            }
            return;
        }

        var layer = IsHyperShiftHeld;
        var assignment = GetAssignment(buttonId, layer ? (byte)1 : (byte)0);
        var press = new Press(
            _options.Trigger(buttonId),
            layer,
            assignment.FunctionId == RazerHidMappingFunctions.ModeButtonkey);
        // Keep matching the saved wheel direction, but pair a physical tilt with its own release.
        if (!isPulse && press.Trigger is { Kind: MacroInputKind.MouseWheel, WheelHorizontal: true })
            press.Trigger.MouseButton = buttonId;
        _pressed.Add(buttonId, press);
        if (RazerKeypadInputCatalog.IsKeymapSwitchFunction(assignment.FunctionId))
        {
            await SwitchKeymapFromPressCoreAsync(assignment.FunctionId).ConfigureAwait(false);
            return;
        }
        if (press.HyperShift)
        {
            _hyperShiftOwners++;
            _hyperShiftHeld = true;
        }

        // Mark before invoking: a callback can perform its action and then throw.
        press.CallbackDown = true;
        var consumed = _options.TryHandleInput?.Invoke(press.Trigger.Clone(), true, layer) == true;
        _inputCallback?.Invoke(press.Trigger.Clone(), true, layer);
        if (consumed) return;
        if (assignment.FunctionId is RazerHidMappingFunctions.TurboModeButton or RazerHidMappingFunctions.TurboModeKey)
        {
            await StartTurboAsync(buttonId, press, assignment, isPulse, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (_options.NativeAction is not null && !CanExpress(assignment.FunctionId))
        {
            press.NativeAssignment = assignment;
            await _options.NativeAction(assignment, true, cancellationToken).ConfigureAwait(false);
            return;
        }
        if (assignment.FunctionId == RazerHidMappingFunctions.DoubleClick)
        {
            for (var click = 0; click < 2; click++)
            {
                await HoldAsync(press, new MacroInput { Kind = MacroInputKind.MouseButton, MouseButton = 1 }, cancellationToken)
                    .ConfigureAwait(false);
                await ReleaseOutputsAsync(press).ConfigureAwait(false);
            }
            return;
        }

        if (assignment.FunctionId == RazerKeypadInputCatalog.HostGamepadButtonFunction &&
            RazerKeypadGamepadActions.TryDecodeButtonAssignment(
                assignment.FunctionId, assignment.Data, out var gamepadButton, out _))
        {
            press.GamepadButton = gamepadButton;
            _gamepadButtonOwners[gamepadButton] =
                _gamepadButtonOwners.TryGetValue(gamepadButton, out var owners) ? owners + 1 : 1;
            return;
        }
        if (assignment.FunctionId == RazerKeypadInputCatalog.HostGamepadAxisFunction)
        {
            return;
        }

        foreach (var output in CreateOutputs(assignment))
        {
            if (output.Kind == MacroInputKind.MouseWheel)
            {
                await SendAsync(output, false, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await HoldAsync(press, output, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private async Task HoldAsync(Press press, MacroInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var key = OutputKey.From(input);
        if (press.Outputs.Contains(key))
        {
            return;
        }
        if (_outputs.TryGetValue(key, out var held))
        {
            held.Owners++;
        }
        else
        {
            held = new HeldOutput(input);
            _outputs.Add(key, held);
            press.Outputs.Add(key);
            // Journal the candidate before injection so a crash cannot strand it.
            PublishHeldOutputs();
            // A sink can accept the input before reporting a failure.
            held.Injected = true;
            await SendAsync(input, true, cancellationToken).ConfigureAwait(false);
            return;
        }
        press.Outputs.Add(key);
    }

    private async Task ReleaseAsync(byte buttonId)
    {
        if (!_pressed.TryGetValue(buttonId, out var press))
        {
            return;
        }
        StopTurbo(press);
        if (press.HyperShift)
        {
            press.HyperShift = false;
            _hyperShiftHeld = --_hyperShiftOwners != 0;
        }
        if (press.CallbackDown)
        {
            _options.TryHandleInput?.Invoke(press.Trigger.Clone(), false, press.Layer);
            _inputCallback?.Invoke(press.Trigger.Clone(), false, press.Layer);
            press.CallbackDown = false;
        }
        await ReleaseOutputsAsync(press).ConfigureAwait(false);
        if (press.GamepadButton is { } gamepadButton)
        {
            if (_gamepadButtonOwners.TryGetValue(gamepadButton, out var owners))
            {
                if (owners <= 1) _gamepadButtonOwners.Remove(gamepadButton);
                else _gamepadButtonOwners[gamepadButton] = owners - 1;
            }
        }
        if (press.NativeAssignment is { } native)
        {
            await _options.NativeAction!(native, false, CancellationToken.None).ConfigureAwait(false);
            press.NativeAssignment = null;
        }
        _pressed.Remove(buttonId);
    }

    private async Task ReleaseOutputsAsync(Press press)
    {
        for (var index = press.Outputs.Count - 1; index >= 0; index--)
        {
            var key = press.Outputs[index];
            var held = _outputs[key];
            if (held.Owners == 1)
            {
                await SendAsync(held.Input, false, CancellationToken.None).ConfigureAwait(false);
                _outputs.Remove(key);
                press.Outputs.RemoveAt(index);
                PublishHeldOutputs();
            }
            else
            {
                held.Owners--;
                press.Outputs.RemoveAt(index);
            }
        }
    }

    private async Task ReleaseAllCoreAsync()
    {
        List<Exception>? errors = null;
        _releasePending = true;
        _hyperShiftOwners = 0;
        _hyperShiftHeld = false;
        Interlocked.And(ref _keyboardFn, FilterFn);
        foreach (var (buttonId, press) in _pressed.ToArray())
        {
            StopTurbo(press);
            press.HyperShift = false;
            try
            {
                if (press.CallbackDown)
                {
                    _options.TryHandleInput?.Invoke(press.Trigger.Clone(), false, press.Layer);
                    _inputCallback?.Invoke(press.Trigger.Clone(), false, press.Layer);
                    press.CallbackDown = false;
                }
                if (press.NativeAssignment is { } native)
                {
                    // A cancelled press releases its clutch without firing a profile-switch release action.
                    if (native.FunctionId == RazerHidMappingFunctions.Dpi && native.Data.Count == 5 && native.Data[0] == 5)
                        await _options.NativeAction!(native, false, CancellationToken.None).ConfigureAwait(false);
                    press.NativeAssignment = null;
                }
                _pressed.Remove(buttonId);
            }
            catch (Exception exception)
            {
                (errors ??= []).Add(exception);
            }
        }
        foreach (var (key, held) in _outputs.Reverse().ToArray())
        {
            try
            {
                if (held.Injected)
                {
                    await SendAsync(held.Input, false, CancellationToken.None).ConfigureAwait(false);
                }
                _outputs.Remove(key);
                PublishHeldOutputs();
            }
            catch (Exception exception)
            {
                (errors ??= []).Add(exception);
            }
        }
        try
        {
            PublishHeldOutputs();
        }
        catch (Exception exception)
        {
            (errors ??= []).Add(exception);
        }
        _ = ResetGamepadCore(disconnect: true);
        if (errors is not null)
        {
            throw new AggregateException("Some keypad inputs could not be released.", errors);
        }
        _releasePending = false;
    }

    private void PublishHeldOutputs() =>
        _heldOutputsChanged?.Invoke(_outputs.Values.Select(held => held.Input.Clone()).ToArray());

    private Task SendAsync(MacroInput input, bool isDown, CancellationToken cancellationToken) =>
        _sink.SendAsync(new MacroStep
        {
            Kind = MacroStepKind.Input,
            Input = input.Clone(),
            IsDown = isDown,
            AutoRelease = false,
        }, cancellationToken);

    private RazerHidButtonAssignment CloneValidated(RazerHidButtonAssignment assignment)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(assignment.Data);
        var copy = Clone(assignment);
        _options.ValidateAssignment(copy);
        if (copy.Actuation is { } actuation)
        {
            if (ProductId != 0x0244 || !RazerKeypadInputCatalog.IsAnalogButton(copy.ButtonId))
                throw new NotSupportedException("This input does not have an analog actuation point.");
            OpenSynapse.Core.Devices.RazerAnalogActuationCatalog.Validate(ProductId, actuation);
        }
        return copy;
    }

    private void NotifyKeymapChangedIfNeeded()
    {
        var changed = false;
        var structureVersion = Volatile.Read(ref _keymapStructureVersion);
        if (structureVersion != Volatile.Read(ref _notifiedKeymapStructureVersion))
        {
            Volatile.Write(ref _notifiedKeymapStructureVersion, structureVersion);
            changed = true;
            try { KeymapsChanged?.Invoke(); }
            catch
            {
                // An observer must not break key processing or strand held outputs.
            }
        }

        var version = Volatile.Read(ref _keymapChangeVersion);
        if (version != Volatile.Read(ref _notifiedKeymapVersion))
        {
            Volatile.Write(ref _notifiedKeymapVersion, version);
            changed = true;
            try { ActiveKeymapChanged?.Invoke(_activeKeymapId); }
            catch
            {
                // An observer must not break key processing or strand held outputs.
            }
        }

        if (changed)
        {
            try { StateChanged?.Invoke(); }
            catch
            {
                // Persistence observers must not break key processing or strand held outputs.
            }
        }
    }

    private void MarkKeymapChanged()
    {
        Interlocked.Increment(ref _keymapChangeVersion);
    }

    private void MarkKeymapStructureChanged()
    {
        Interlocked.Increment(ref _keymapStructureVersion);
    }

    private static RazerHidButtonAssignment Clone(RazerHidButtonAssignment assignment) =>
        assignment with { Data = assignment.Data.ToArray() };

    private sealed class Press(MacroInput trigger, bool layer, bool hyperShift)
    {
        public MacroInput Trigger { get; } = trigger;
        public bool Layer { get; } = layer;
        public bool HyperShift { get; set; } = hyperShift;
        public bool CallbackDown { get; set; }
        public RazerHidButtonAssignment? NativeAssignment { get; set; }
        public RazerVirtualGamepadButton? GamepadButton { get; set; }
        public CancellationTokenSource? TurboCancellation { get; set; }
        public List<OutputKey> Outputs { get; } = [];
    }

    private sealed class HeldOutput(MacroInput input)
    {
        public MacroInput Input { get; } = input;
        public int Owners { get; set; } = 1;
        public bool Injected { get; set; }
    }

    private readonly record struct OutputKey(MacroInputKind Kind, int Code, bool Extended)
    {
        public static OutputKey From(MacroInput input) => new(
            input.Kind,
            input.Kind == MacroInputKind.MouseButton ? input.MouseButton :
                input.ScanCode == 0 ? input.VirtualKey : input.ScanCode | 0x10000,
            input.Extended);
    }
}
