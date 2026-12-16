using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeypadMappingRuntime
{
    private readonly Dictionary<string, Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>>
        _keymapGamepadBindings = new(StringComparer.Ordinal) { [DefaultKeymapId] = [] };
    private readonly Dictionary<RazerVirtualGamepadButton, int> _gamepadButtonOwners = [];
    private readonly byte[] _analogAxisLayer = new byte[RazerKeypadInputCatalog.AnalogKeyCount];
    private uint _analogAxisEligible;
    private readonly RazerVirtualGamepadPump? _virtualGamepad;
    private readonly RazerVirtualGamepadStatus _initialVirtualGamepadStatus;
    private RazerVirtualGamepadState _lastGamepadState = RazerVirtualGamepadState.Neutral;

    public RazerVirtualGamepadStatus VirtualGamepadStatus =>
        _virtualGamepad?.Status ?? _initialVirtualGamepadStatus;

    public event Action<RazerVirtualGamepadStatus>? VirtualGamepadStatusChanged;

    internal Task FlushVirtualGamepadAsync() =>
        _virtualGamepad?.WaitForDeliveryAsync() ?? Task.CompletedTask;

    internal Task FlushVirtualGamepadResetAsync(bool disconnect = true) =>
        _virtualGamepad?.FlushAsync(disconnect) ?? Task.CompletedTask;

    private Task ResetGamepadCore(bool disconnect)
    {
        _gamepadButtonOwners.Clear();
        _analogAxisEligible = 0;
        _lastGamepadState = RazerVirtualGamepadState.Neutral;
        return _virtualGamepad?.FlushAsync(disconnect) ?? Task.CompletedTask;
    }

    private void PublishGamepadStateCore()
    {
        if (_virtualGamepad is null) return;
        var state = ComputeGamepadStateCore();
        if (state == _lastGamepadState) return;
        _lastGamepadState = state;
        _virtualGamepad.Publish(state);
    }

    private RazerVirtualGamepadState ComputeGamepadStateCore()
    {
        ushort buttons = 0;
        foreach (var (button, owners) in _gamepadButtonOwners)
        {
            if (owners > 0) buttons |= (ushort)button;
        }

        byte leftTrigger = 0;
        byte rightTrigger = 0;
        byte leftXPositive = 0, leftXNegative = 0;
        byte leftYPositive = 0, leftYNegative = 0;
        byte rightXPositive = 0, rightXNegative = 0;
        byte rightYPositive = 0, rightYNegative = 0;

        if (_useAnalogInput &&
            _analogAxisEligible != 0 &&
            _keymapGamepadBindings.TryGetValue(_activeKeymapId, out var bindings))
        {
            for (var index = 0; index < _analogLevels.Length; index++)
            {
                if ((_analogAxisEligible & (1u << index)) == 0) continue;
                var level = _analogLevels[index];
                if (level == 0) continue;
                var input = RazerKeypadInputCatalog.AnalogButton(index);
                if (!bindings.TryGetValue((input, _analogAxisLayer[index]), out var binding) ||
                    !binding.Axis.HasValue)
                {
                    continue;
                }

                var output = RazerAnalogCurve.Evaluate(
                    binding.CurveMode, binding.Points, level, binding.DeadZonePercent);
                if (output == 0) continue;
                switch (binding.Axis.Value)
                {
                    case RazerVirtualGamepadAxis.LeftTrigger:
                        leftTrigger = Math.Max(leftTrigger, output);
                        break;
                    case RazerVirtualGamepadAxis.RightTrigger:
                        rightTrigger = Math.Max(rightTrigger, output);
                        break;
                    case RazerVirtualGamepadAxis.LeftStickX:
                        if (binding.Direction == RazerAnalogAxisDirection.Positive)
                            leftXPositive = Math.Max(leftXPositive, output);
                        else
                            leftXNegative = Math.Max(leftXNegative, output);
                        break;
                    case RazerVirtualGamepadAxis.LeftStickY:
                        if (binding.Direction == RazerAnalogAxisDirection.Positive)
                            leftYPositive = Math.Max(leftYPositive, output);
                        else
                            leftYNegative = Math.Max(leftYNegative, output);
                        break;
                    case RazerVirtualGamepadAxis.RightStickX:
                        if (binding.Direction == RazerAnalogAxisDirection.Positive)
                            rightXPositive = Math.Max(rightXPositive, output);
                        else
                            rightXNegative = Math.Max(rightXNegative, output);
                        break;
                    case RazerVirtualGamepadAxis.RightStickY:
                        if (binding.Direction == RazerAnalogAxisDirection.Positive)
                            rightYPositive = Math.Max(rightYPositive, output);
                        else
                            rightYNegative = Math.Max(rightYNegative, output);
                        break;
                }
            }
        }

        return new RazerVirtualGamepadState(
            leftTrigger,
            rightTrigger,
            MixStickAxis(leftXPositive, leftXNegative),
            MixStickAxis(leftYPositive, leftYNegative),
            MixStickAxis(rightXPositive, rightXNegative),
            MixStickAxis(rightYPositive, rightYNegative),
            buttons);
    }

    private static short MixStickAxis(byte positive, byte negative)
    {
        var net = positive - negative;
        if (net == 0) return 0;
        return RazerAnalogCurve.ToSignedAxis((byte)Math.Abs(net), net > 0);
    }

    private RazerKeypadGamepadBinding? CreateDefaultGamepadBindingCore(
        RazerHidButtonAssignment assignment,
        string keymapId)
    {
        if (assignment.FunctionId is not
            (RazerKeypadInputCatalog.HostGamepadAxisFunction or
             RazerKeypadInputCatalog.HostGamepadButtonFunction))
        {
            return null;
        }

        return RazerKeypadGamepadActions.FromAssignment(assignment, keymapId);
    }

    private static bool MatchesGamepadAssignment(
        RazerKeypadGamepadBinding binding,
        RazerHidButtonAssignment assignment) =>
        binding.ButtonId == assignment.ButtonId &&
        binding.Mode == assignment.Mode &&
        RazerKeypadGamepadActions.MatchesAssignment(binding, assignment);

    private static bool SameGamepadBindings(
        IReadOnlyDictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding> current,
        IReadOnlyDictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding> next)
    {
        if (current.Count != next.Count) return false;
        foreach (var (key, left) in current)
        {
            if (!next.TryGetValue(key, out var right) ||
                left.KeymapId != right.KeymapId ||
                left.Axis != right.Axis ||
                left.Direction != right.Direction ||
                left.Button != right.Button ||
                left.CurveMode != right.CurveMode ||
                Math.Abs(left.DeadZonePercent - right.DeadZonePercent) > 0.0001 ||
                !(left.Points ?? []).SequenceEqual(right.Points ?? []))
            {
                return false;
            }
        }

        return true;
    }

    private Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>
        NormalizeGamepadBindingsCore(
            string keymapId,
            IReadOnlyDictionary<(byte Button, byte Mode), RazerHidButtonAssignment> assignments,
            IReadOnlyList<RazerKeypadGamepadBinding>? configured)
    {
        var provided = new Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>();
        foreach (var binding in configured ?? [])
        {
            var copy = binding?.Copy() ?? throw new ArgumentException("A gamepad binding cannot be null.");
            if (string.IsNullOrWhiteSpace(copy.KeymapId))
                copy = copy with { KeymapId = keymapId };
            else if (!string.Equals(copy.KeymapId, keymapId, StringComparison.Ordinal))
                throw new ArgumentException(
                    $"Gamepad binding keymap '{copy.KeymapId}' does not match keymap '{keymapId}'.");
            RazerKeypadGamepadProfiles.ValidateBinding(copy);
            var key = (copy.ButtonId, copy.Mode);
            if (!provided.TryAdd(key, copy))
                throw new ArgumentException(
                    $"Keymap '{keymapId}' has more than one virtual gamepad binding for input 0x{copy.ButtonId:X2} layer {copy.Mode}.");
        }

        var result = new Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>();
        foreach (var (key, assignment) in assignments)
        {
            if (!RazerKeypadInputCatalog.IsHostGamepadFunction(assignment.FunctionId)) continue;
            if (provided.TryGetValue(key, out var binding))
            {
                if (!MatchesGamepadAssignment(binding, assignment))
                {
                    throw new ArgumentException(
                        $"Gamepad binding for input 0x{key.Button:X2} layer {key.Mode} does not match its assignment.");
                }
                result[key] = binding;
            }
            else
            {
                result[key] = CreateDefaultGamepadBindingCore(assignment, keymapId)
                    ?? throw new ArgumentException("Unsupported virtual gamepad assignment.");
            }
        }

        foreach (var (key, binding) in provided)
        {
            if (!assignments.TryGetValue(key, out var assignment) ||
                !RazerKeypadInputCatalog.IsHostGamepadFunction(assignment.FunctionId))
            {
                throw new ArgumentException(
                    $"Gamepad binding for input 0x{key.Button:X2} layer {key.Mode} has no matching gamepad assignment.");
            }

            if (!result.ContainsKey(key)) result[key] = binding;
        }

        return result;
    }

    private static RazerKeypadGamepadBinding? BindingForAssignmentCore(
        RazerHidButtonAssignment assignment,
        string keymapId) =>
        assignment.FunctionId is
            (RazerKeypadInputCatalog.HostGamepadAxisFunction or
             RazerKeypadInputCatalog.HostGamepadButtonFunction)
            ? RazerKeypadGamepadActions.FromAssignment(assignment, keymapId)
            : null;
}
