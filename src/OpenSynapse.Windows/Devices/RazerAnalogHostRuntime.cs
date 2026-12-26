using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

// In driver mode the 0266 reports depth for the whole keyboard, not just keys with RT enabled.
internal sealed class RazerAnalogHostRuntime : IAsyncDisposable
{
    private const ushort ProductId = RazerAnalogHostOptions.ProductId;
    private const byte Fn = 59;
    private readonly RazerAnalogHostEngine _switches;
    private readonly RazerAnalogHostEngine _normal;
    private readonly RazerAnalogHostEngine _shifted;
    private readonly RazerKeypadMappingRuntime _outputs;
    private readonly Dictionary<byte, ushort> _depths = [];
    private readonly Dictionary<byte, ushort> _shiftedDepths = [];
    private readonly Dictionary<byte, bool> _heldLayers = [];
    private readonly Dictionary<byte, byte> _secondary = [];
    private readonly bool[] _consumed = new bool[256];
    private readonly bool[] _travelLayer = new bool[256];
    private readonly ushort[] _lastDepth = new ushort[256];

    internal Task Completion => _outputs.Completion;

    internal RazerAnalogHostRuntime(string instanceId, IEnumerable<ButtonMappingProfile> mappings,
        IMacroInputSink sink, Action<IReadOnlyCollection<MacroInput>>? heldOutputsChanged = null,
        Func<MacroInput, bool, bool, bool>? onInput = null)
    {
        var rows = new Dictionary<(byte, byte), ButtonMappingProfile>();
        foreach (var row in mappings)
        {
            if (!RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(ProductId, row.ButtonId, row.Extra, out var id) ||
                !RazerHuntsmanV3ProKeys.TryGetHidUsage(id, out _))
            {
                if (row.AnalogHost.HasValue || row.AnalogActuationThreshold.HasValue || row.AnalogReleaseThreshold.HasValue)
                    throw new InvalidDataException("Unknown analog key.");
                continue;
            }
            if (row.Mode > 1 || row.AnalogHost.HasValue && (row.Mode == 1 || id == Fn) ||
                row.AnalogActuationThreshold.HasValue != row.AnalogReleaseThreshold.HasValue ||
                row.AnalogHost.HasValue && !row.AnalogActuationThreshold.HasValue ||
                !rows.TryAdd((id, row.Mode ?? 0), row))
                throw new InvalidDataException("Invalid or duplicate analog key mapping.");
        }

        var switches = new List<RazerAnalogHostKeySettings>();
        var normal = new List<RazerAnalogHostKeySettings>();
        var shifted = new List<RazerAnalogHostKeySettings>();
        var actions = new List<ButtonMappingProfile>();
        // Give each second stage a distinct owner in the shared key hold/release table.
        using var freeIds = Enumerable.Range(1, 255).Select(value => (byte)value)
            .Except(RazerHuntsmanV3ProKeys.All.Values)
            .Except(RazerKeyboardExtraKeyCatalog.ExtraButtonIds(ProductId)).GetEnumerator();
        foreach (var (usage, id) in RazerHuntsmanV3ProKeys.All)
        {
            rows.TryGetValue((id, 0), out var row);
            rows.TryGetValue((id, 1), out var fnRow);
            var options = row?.AnalogHost ?? default;
            var primary = options.ForKey(id, Band(row));
            var alternate = default(RazerAnalogHostOptions).ForKey(id, Band(fnRow));
            var action = ActionFor(id, usage, 0, row);
            var fnAction = ActionFor(id, usage, 1, fnRow);
            if (action.FunctionId == RazerHidMappingFunctions.ModeButtonkey && fnRow?.FunctionId is null)
            {
                fnAction.FunctionId = action.FunctionId;
                fnAction.FunctionData = [1];
            }
            actions.Add(action);
            actions.Add(fnAction);
            if (action.FunctionId == RazerHidMappingFunctions.ModeButtonkey ||
                fnAction.FunctionId == RazerHidMappingFunctions.ModeButtonkey)
                switches.Add(primary);
            else
            {
                normal.Add(primary);
                shifted.Add(alternate);
            }
            if (options.SecondUsage == 0) continue;
            if (!freeIds.MoveNext() || RazerHidMappingActions.KeyOptionIndex(options.SecondUsage) < 0)
                throw new InvalidDataException("Invalid second-stage keyboard output.");
            _secondary.Add(id, freeIds.Current);
            // Stage two belongs to the original press, even if Fn changes before it fires.
            for (byte layer = 0; layer <= 1; layer++)
                actions.Add(new() { ButtonId = freeIds.Current, Mode = layer,
                    FunctionId = RazerHidMappingFunctions.KeyCode, FunctionData = [0, options.SecondUsage] });
        }

        // Validate the entire snapshot (including turbo data) before taking over the keyboard.
        var assignments = RazerKeypadMappingRuntime.ToMouseAssignments(actions, out var unsupported);
        if (unsupported.Count != 0)
            throw new NotSupportedException($"Unsupported analog host actions on keys: {string.Join(", ", unsupported)}.");
        _switches = new(switches);
        _normal = new(normal);
        _shifted = new(shifted);
        var journaled = false;
        var modifiers = new Dictionary<int, MacroInput>();
        _outputs = new RazerKeypadMappingRuntime(instanceId, sink, new HostMappingRuntimeOptions(
            ValidateButton: static (_, _) => { }, IsWheel: static _ => false,
            DefaultAssignment: static (_, _) => throw new InvalidDataException("Unknown analog input."),
            ValidateAssignment: static _ => { }, Trigger: Trigger, Seed: assignments,
            TryHandleInput: HandleInput), heldOutputsChanged: heldOutputsChanged is null && onInput is null ? null : Publish,
            productId: ProductId);

        void Publish(IReadOnlyCollection<MacroInput> held)
        {
            // A failed start can dispose the runtime before recovery has been armed.
            if (!journaled && held.Count == 0) return;
            journaled = true;
            heldOutputsChanged?.Invoke(held);
            if (onInput is null) return;

            // SendInput bypasses the physical hook. Track modifiers by shared output
            // ownership so playback cannot restore Ctrl after its last owner let go.
            foreach (var previous in modifiers.Values.ToArray())
            {
                if (held.Any(key => key.IsModifierKey && key.VirtualKey == previous.VirtualKey)) continue;
                onInput(previous.Clone(), false, false);
                modifiers.Remove(previous.VirtualKey);
            }
            foreach (var key in held)
            {
                if (!key.IsModifierKey || modifiers.ContainsKey(key.VirtualKey)) continue;
                var modifier = key.Clone();
                modifier.DeviceId = ProductId;
                modifier.InstanceId = instanceId;
                modifiers.Add(key.VirtualKey, modifier);
                onInput(modifier.Clone(), true, false);
            }
        }

        MacroInput Trigger(byte id)
        {
            // Resolve once, on down. The shared renderer keeps the exact trigger for up/cancellation.
            if (onInput is null || id == Fn || !RazerHuntsmanV3ProKeys.TryGetHidUsage(id, out var usage) ||
                RazerKeyboardMacroTriggerResolver.Resolve(id, ProductId) is not { Kind: MacroInputKind.Keyboard } key)
                return new MacroInput();
            key.DeviceId = ProductId;
            key.InstanceId = instanceId;
            key.KeyboardUsage = usage;
            return key;
        }

        bool HandleInput(MacroInput input, bool down, bool shift)
        {
            if (onInput is null || !RazerHuntsmanV3ProKeys.TryGetFirmwareKeyId(input.KeyboardUsage, out var id))
                return false;
            // A software binding keeps the physical key's native keystroke. Off, remapped
            // keys and synthetic second-stage owners must never fire that source macro.
            var assignment = assignments[(id, shift ? (byte)1 : (byte)0)];
            if (assignment.FunctionId != RazerHidMappingFunctions.KeyCode ||
                assignment.Data is not [0, var hid] || hid != input.KeyboardUsage) return false;
            var consumed = onInput(input, down, shift);
            _consumed[id] = down && consumed;
            return consumed;
        }
    }

    // Keyboard.Matches compares only VK/E0. A device binding must also belong
    // to this keyboard, layer and firmware key. Unscoped hotkeys remain global.
    internal static bool MatchesBinding(MacroDefinition macro, MacroTrigger trigger, MacroInput input)
    {
        if (!string.IsNullOrEmpty(trigger.DeviceId) ||
            trigger.Input.DeviceId is not (0 or ProductId) ||
            !MatchesInstance(trigger.Input.InstanceId)) return false;
        var binding = trigger.SoftwareBinding ??
            (ReferenceEquals(trigger, macro.Trigger) ? macro.SoftwareBinding : null);
        return binding is null || binding.ProductId == ProductId && MatchesInstance(binding.InstanceId) &&
            binding.Layer == (trigger.HyperShiftLayer ? 1 : 0) &&
            (binding.ButtonId == 0 || RazerHuntsmanV3ProKeys.TryGetHidUsage(binding.ButtonId, out var hid) &&
                hid == input.KeyboardUsage);

        bool MatchesInstance(string? owner) => string.IsNullOrWhiteSpace(owner) ||
            StringComparer.OrdinalIgnoreCase.Equals(owner, input.InstanceId);
    }

    private static RazerAnalogActuation Band(ButtonMappingProfile? row) =>
        new(row?.AnalogActuationThreshold ?? 106, row?.AnalogReleaseThreshold ?? 99);

    private static ButtonMappingProfile ActionFor(byte id, byte usage, byte layer, ButtonMappingProfile? row)
    {
        var native = RazerMappingDefaults.Get(ProductId, true, id, layer);
        var function = row?.FunctionId ?? native?.FunctionId ?? RazerHidMappingFunctions.KeyCode;
        var data = row?.FunctionId is not null
            ? RazerHidMappingActions.NormalizeKeyData(function, row.FunctionData ?? [], ProductId)
            : native?.Data.ToArray() ?? [0, usage];
        // The generic table labels the physical Fn position as Right GUI.
        if (id == Fn || function == RazerHidMappingFunctions.RazerKey && data is [1 or 89])
        {
            function = RazerHidMappingFunctions.ModeButtonkey;
            data = [1];
        }
        else if (layer == 1 && id is 120 or 121 or 122 or 123 or 126 or 129 &&
                 native is not null && native.FunctionId == function && native.Data.SequenceEqual(data))
        {
            // Factory Fn shortcuts (record, game mode, brightness, sleep, profile) are
            // device functions, not F keys or macro triggers on the host.
            function = RazerHidMappingFunctions.Off;
            data = [];
        }
        else if (function is RazerHidMappingFunctions.KeyCode or RazerHidMappingFunctions.TurboModeKey &&
                 data is [_, 50, ..])
        {
            // ISO Non-US # and US backslash share the Windows 0x2B scan code.
            data[1] = 49;
        }
        return new() { ButtonId = id, Mode = layer, FunctionId = function, FunctionData = [.. data] };
    }

    internal async Task ProcessAsync(ReadOnlyMemory<byte> report, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var samples = RazerAnalogDepthReport.ParseAnalogV1(report.Span);
            _depths.Clear();
            foreach (var sample in samples) _depths.Add(sample.KeyId, sample.Depth);

            // Settle Fn/HyperShift first, including releases in the same report as a new key.
            var switches = _switches.Process(_depths);
            if (switches.Count != 0) await DispatchAsync(switches, token).ConfigureAwait(false);

            // A held key keeps its original actuation band, trigger and second stage.
            _shiftedDepths.Clear();
            var shifted = _outputs.IsHyperShiftHeld;
            foreach (var (id, depth) in samples)
            {
                var layer = _heldLayers.GetValueOrDefault(id, shifted);
                // A lower threshold on the other layer cannot by itself start a
                // new press while a finger is stationary or still moving up.
                if (layer != _travelLayer[id] && depth <= _lastDepth[id])
                {
                    _depths.Remove(id);
                    continue;
                }
                _travelLayer[id] = layer;
                if (!layer) continue;
                _depths.Remove(id);
                _shiftedDepths.Add(id, depth);
            }
            Array.Clear(_lastDepth);
            foreach (var (id, depth) in samples) _lastDepth[id] = depth;
            var normalEdges = _normal.Process(_depths);
            var shiftedEdges = _shifted.Process(_shiftedDepths);
            if (normalEdges.Count + shiftedEdges.Count != 0)
                await DispatchAsync(normalEdges.Concat(shiftedEdges), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
        }
        catch (Exception error)
        {
            // Parsing and cancellation between stages happen outside the renderer's own cleanup.
            try { await ReleaseAsync().ConfigureAwait(false); }
            catch (Exception cleanup) { throw new AggregateException(error, cleanup); }
            throw;
        }
    }

    private async Task DispatchAsync(IEnumerable<RazerAnalogHostTransition> edges, CancellationToken token)
    {
        foreach (var edge in edges.OrderBy(EdgeOrder))
        {
            token.ThrowIfCancellationRequested();
            var id = edge.KeyId;
            if (edge.Stage == RazerAnalogHostTransition.SecondaryStage)
            {
                if (edge.Down && (_heldLayers[id] || _consumed[id])) continue;
                id = _secondary[id];
            }
            else if (edge.Down) _heldLayers.Add(id, _outputs.IsHyperShiftHeld);
            else _heldLayers.Remove(id);
            await _outputs.ProcessButtonAsync(id, edge.Down, token).ConfigureAwait(false);
        }
    }

    private int EdgeOrder(RazerAnalogHostTransition edge)
    {
        // Release old chords in reverse order before pressing new ones, modifiers first.
        if (edge.Stage == RazerAnalogHostTransition.SecondaryStage) return edge.Down ? 6 : 0;
        if (edge.KeyId == Fn) return edge.Down ? 3 : 2;
        var shifted = _heldLayers.GetValueOrDefault(edge.KeyId, _outputs.IsHyperShiftHeld);
        var action = _outputs.GetAssignment(edge.KeyId, shifted ? (byte)1 : (byte)0);
        var modifier = action.FunctionId == RazerHidMappingFunctions.KeyCode &&
            action.Data is [_, 0 or >= 224 and <= 231];
        return edge.Down ? (modifier ? 4 : 5) : (modifier ? 2 : 1);
    }

    internal Task ReleaseAsync()
    {
        _switches.Reset();
        _normal.Reset();
        _shifted.Reset();
        _heldLayers.Clear();
        Array.Clear(_consumed);
        Array.Clear(_lastDepth);
        Array.Clear(_travelLayer);
        return _outputs.ReleaseAllAsync();
    }

    public ValueTask DisposeAsync() => _outputs.DisposeAsync();
}
