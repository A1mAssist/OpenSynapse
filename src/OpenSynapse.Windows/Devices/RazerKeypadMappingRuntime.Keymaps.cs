using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerKeypadKeymapInfo(string Id, string Name);

public sealed record RazerKeypadKeymapDefinition(
    string Id,
    string? Name,
    IReadOnlyList<RazerHidButtonAssignment> Assignments,
    IReadOnlyList<RazerKeypadGamepadBinding>? GamepadBindings = null);

public sealed record RazerKeypadKeymapSet(
    IReadOnlyList<RazerKeypadKeymapDefinition> Keymaps,
    string? ActiveKeymapId);

public sealed partial class RazerKeypadMappingRuntime
{
    public const string DefaultKeymapId = "keymap-1";
    public const int MaxKeymaps = 32;

    public IReadOnlyList<RazerKeypadKeymapInfo> GetKeymaps() => _keymapInfos.ToArray();

    public RazerKeypadKeymapSet SnapshotKeymaps()
    {
        _gate.Wait();
        try
        {
            var definitions = _keymapInfos
                .Select(info => new RazerKeypadKeymapDefinition(
                    info.Id,
                    info.Name,
                    _keymapAssignments[info.Id].Values.Select(Clone).ToArray(),
                    _keymapGamepadBindings.TryGetValue(info.Id, out var bindings)
                        ? bindings.Values.Select(binding => binding.Copy() with { KeymapId = info.Id }).ToArray()
                        : []))
                .ToArray();
            return new RazerKeypadKeymapSet(definitions, _activeKeymapId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<RazerKeypadKeymapInfo> AddKeymapAsync(
        string? name = null,
        bool copyActive = true,
        CancellationToken cancellationToken = default) =>
        AddKeymapCoreAsync(name, copyActive, cancellationToken);

    private async Task<RazerKeypadKeymapInfo> AddKeymapCoreAsync(
        string? name,
        bool copyActive,
        CancellationToken cancellationToken)
    {
        RazerKeypadKeymapInfo result;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_keymapInfos.Count >= MaxKeymaps)
            {
                throw new InvalidOperationException($"A keypad supports at most {MaxKeymaps} keymaps.");
            }

            var ordinal = 1;
            string id;
            do
            {
                id = $"keymap-{ordinal++}";
            } while (_keymapAssignments.ContainsKey(id));

            var displayName = string.IsNullOrWhiteSpace(name)
                ? $"Keymap {_keymapInfos.Count + 1}"
                : name.Trim();
            if (displayName.Length > 64)
            {
                throw new ArgumentOutOfRangeException(nameof(name), "Keymap names carry at most 64 characters.");
            }

            await ReleaseForKeymapSwitchCoreAsync().ConfigureAwait(false);
            _keymapAssignments[id] = copyActive ? new(_assignments) : [];
            _keymapGamepadBindings[id] = copyActive
                ? _keymapGamepadBindings[_activeKeymapId].Values
                    .Select(binding => binding.Copy() with { KeymapId = id })
                    .ToDictionary(binding => (binding.ButtonId, binding.Mode))
                : [];
            var info = new RazerKeypadKeymapInfo(id, displayName);
            _keymapInfos = [.. _keymapInfos, info];
            _activeKeymapId = id;
            _assignments = new(_keymapAssignments[id]);
            MarkKeymapStructureChanged();
            MarkKeymapChanged();
            result = info;
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
        return result;
    }

    public async Task<bool> RenameKeymapAsync(
        string id,
        string name,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var trimmed = name.Trim();
        if (trimmed.Length > 64)
        {
            throw new ArgumentOutOfRangeException(nameof(name), "Keymap names carry at most 64 characters.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var current = _keymapInfos.ToArray();
            var index = Array.FindIndex(current, item => string.Equals(item.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new ArgumentException($"Unknown keymap '{id}'.", nameof(id));
            }

            if (string.Equals(current[index].Name, trimmed, StringComparison.Ordinal))
            {
                return false;
            }

            current[index] = current[index] with { Name = trimmed };
            _keymapInfos = current;
            MarkKeymapStructureChanged();
            return true;
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
    }

    public async Task<string> RemoveKeymapAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        string result;
        bool gamepadReset = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var current = _keymapInfos.ToArray();
            var index = Array.FindIndex(current, item => string.Equals(item.Id, id, StringComparison.Ordinal));
            if (index < 0)
            {
                throw new ArgumentException($"Unknown keymap '{id}'.", nameof(id));
            }
            if (current.Length <= 1)
            {
                throw new InvalidOperationException("A keypad keeps at least one keymap.");
            }

            var wasActive = string.Equals(_activeKeymapId, id, StringComparison.Ordinal);
            if (wasActive)
            {
                await ReleaseForKeymapSwitchCoreAsync().ConfigureAwait(false);
                gamepadReset = true;
            }
            _keymapAssignments.Remove(id);
            _keymapGamepadBindings.Remove(id);
            var remaining = current.Where(item => !string.Equals(item.Id, id, StringComparison.Ordinal)).ToArray();
            _keymapInfos = remaining;
            MarkKeymapStructureChanged();
            if (wasActive)
            {
                var next = remaining[Math.Min(index, remaining.Length - 1)];
                _activeKeymapId = next.Id;
                _assignments = new(_keymapAssignments[next.Id]);
                MarkKeymapChanged();
            }
            result = _activeKeymapId;
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        if (gamepadReset)
            await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
        return result;
    }

    public async Task SelectKeymapAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        var switched = false;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            switched = !string.Equals(_activeKeymapId, id.Trim(), StringComparison.Ordinal);
            await SelectKeymapCoreAsync(id).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        if (switched)
            await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
    }

    public async Task ReplaceKeymapsAsync(
        IReadOnlyList<RazerKeypadKeymapDefinition> keymaps,
        string? activeKeymapId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(keymaps);
        if (keymaps.Count is 0 or > MaxKeymaps)
        {
            throw new ArgumentException($"A keypad needs between 1 and {MaxKeymaps} keymaps.", nameof(keymaps));
        }

        var players = new Dictionary<string, Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>>(
            StringComparer.Ordinal);
        var gamepadPlayers = new Dictionary<string, Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>>(
            StringComparer.Ordinal);
        var infos = new List<RazerKeypadKeymapInfo>(keymaps.Count);
        foreach (var definition in keymaps)
        {
            ArgumentNullException.ThrowIfNull(definition);
            ArgumentException.ThrowIfNullOrWhiteSpace(definition.Id);
            var id = definition.Id.Trim();
            if (id.Length > 64)
            {
                throw new ArgumentOutOfRangeException(nameof(keymaps), "Keymap ids carry at most 64 characters.");
            }
            var assignments = ValidateKeymapAssignments(definition.Assignments);
            if (!players.TryAdd(id, assignments))
            {
                throw new ArgumentException($"Keymap id '{id}' appears more than once.", nameof(keymaps));
            }
            gamepadPlayers.Add(id, NormalizeGamepadBindingsCore(
                id, assignments, definition.GamepadBindings));
            var name = string.IsNullOrWhiteSpace(definition.Name) ? $"Keymap {infos.Count + 1}" : definition.Name.Trim();
            if (name.Length > 64)
            {
                throw new ArgumentOutOfRangeException(nameof(keymaps), "Keymap names carry at most 64 characters.");
            }
            infos.Add(new RazerKeypadKeymapInfo(id, name));
        }

        var active = string.IsNullOrWhiteSpace(activeKeymapId) ? infos[0].Id : activeKeymapId.Trim();
        if (!players.ContainsKey(active))
        {
            throw new ArgumentException($"Active keymap '{active}' is not in the supplied keymap list.", nameof(activeKeymapId));
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var changed = !IsSameKeymapSet(infos, players, gamepadPlayers, active);
            await ReleaseAllCoreAsync().ConfigureAwait(false);
            _keymapAssignments = players;
            _keymapGamepadBindings.Clear();
            foreach (var (id, bindings) in gamepadPlayers)
                _keymapGamepadBindings[id] = bindings;
            _keymapInfos = infos;
            _activeKeymapId = active;
            _assignments = new(players[active]);
            if (changed)
            {
                MarkKeymapStructureChanged();
                MarkKeymapChanged();
            }
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
    }

    private bool IsSameKeymapSet(
        IReadOnlyList<RazerKeypadKeymapInfo> infos,
        Dictionary<string, Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>> maps,
        Dictionary<string, Dictionary<(byte Button, byte Mode), RazerKeypadGamepadBinding>> gamepadMaps,
        string active)
    {
        if (!string.Equals(_activeKeymapId, active, StringComparison.Ordinal) ||
            _keymapInfos.Count != infos.Count ||
            _keymapAssignments.Count != maps.Count)
        {
            return false;
        }

        for (var index = 0; index < infos.Count; index++)
        {
            var current = _keymapInfos[index];
            var next = infos[index];
            if (!string.Equals(current.Id, next.Id, StringComparison.Ordinal) ||
                !string.Equals(current.Name, next.Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        foreach (var (id, nextAssignments) in maps)
        {
            if (!_keymapAssignments.TryGetValue(id, out var currentAssignments) ||
                currentAssignments.Count != nextAssignments.Count)
            {
                return false;
            }

            foreach (var (key, next) in nextAssignments)
            {
                if (!currentAssignments.TryGetValue(key, out var current) ||
                    current.FunctionId != next.FunctionId ||
                    current.Actuation != next.Actuation ||
                    !current.Data.SequenceEqual(next.Data))
                {
                    return false;
                }
            }

            if (!_keymapGamepadBindings.TryGetValue(id, out var currentBindings) ||
                !gamepadMaps.TryGetValue(id, out var nextBindings) ||
                !SameGamepadBindings(currentBindings, nextBindings))
            {
                return false;
            }
        }

        return true;
    }

    private Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment> ValidateKeymapAssignments(
        IReadOnlyList<RazerHidButtonAssignment>? assignments)
    {
        var result = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>();
        foreach (var assignment in assignments ?? [])
        {
            var copy = CloneValidated(assignment);
            if (!result.TryAdd((copy.ButtonId, copy.Mode), copy))
            {
                throw new ArgumentException(
                    "A keymap input has more than one assignment in the same layer.",
                    nameof(assignments));
            }
        }
        return result;
    }

    private async Task SelectKeymapCoreAsync(string id)
    {
        if (string.Equals(_activeKeymapId, id, StringComparison.Ordinal))
        {
            return;
        }
        if (!_keymapAssignments.TryGetValue(id, out var assignments))
        {
            throw new ArgumentException($"Unknown keymap '{id}'.", nameof(id));
        }

        await ReleaseForKeymapSwitchCoreAsync().ConfigureAwait(false);
        _activeKeymapId = id;
        _assignments = new(assignments);
        MarkKeymapChanged();
    }

    private Task SwitchKeymapFromPressCoreAsync(byte functionId) =>
        _keymapInfos.Count <= 1
            ? Task.CompletedTask
            : SelectKeymapCoreAsync(NextKeymapId(functionId));

    private string NextKeymapId(byte functionId)
    {
        var keymaps = _keymapInfos;
        var index = -1;
        for (var candidate = 0; candidate < keymaps.Count; candidate++)
        {
            if (string.Equals(keymaps[candidate].Id, _activeKeymapId, StringComparison.Ordinal))
            {
                index = candidate;
                break;
            }
        }
        if (index < 0)
        {
            throw new InvalidOperationException("The active keymap is not present in the runtime keymap list.");
        }

        var delta = functionId == RazerKeypadInputCatalog.HostNextKeymapFunction ? 1 : -1;
        return keymaps[(index + delta + keymaps.Count) % keymaps.Count].Id;
    }

    /// <summary>
    /// Releases outputs owned by ordinary presses while leaving a held HyperShift key
    /// in place. This keeps the next keymap's two layers independent without losing
    /// the physical modifier that is still down during a keymap switch.
    /// </summary>
    private async Task ReleaseForKeymapSwitchCoreAsync()
    {
        if (_releasePending)
        {
            await ReleaseAllCoreAsync().ConfigureAwait(false);
            return;
        }

        List<Exception>? errors = null;
        foreach (var (buttonId, press) in _pressed.ToArray())
        {
            if (press.HyperShift)
            {
                continue;
            }

            StopTurbo(press);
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
                    if (native.FunctionId == RazerHidMappingFunctions.Dpi &&
                        native.Data.Count == 5 && native.Data[0] == 5)
                    {
                        await _options.NativeAction!(native, false, CancellationToken.None).ConfigureAwait(false);
                    }
                    press.NativeAssignment = null;
                }
                await ReleaseOutputsAsync(press).ConfigureAwait(false);
                _pressed.Remove(buttonId);
            }
            catch (Exception exception)
            {
                (errors ??= []).Add(exception);
            }
        }

        _hyperShiftOwners = _pressed.Values.Count(press => press.HyperShift);
        _hyperShiftHeld = _hyperShiftOwners > 0;
        PublishHeldOutputs();
        _ = ResetGamepadCore(disconnect: true);
        if (errors is not null)
        {
            throw new AggregateException("Some keypad outputs could not be released while switching keymaps.", errors);
        }
    }

    public async Task ReplaceGamepadBindingsAsync(
        string keymapId,
        IReadOnlyList<RazerKeypadGamepadBinding> bindings,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keymapId);
        ArgumentNullException.ThrowIfNull(bindings);
        if (ProductId != RazerKeypadInputCatalog.ProductId || !_useAnalogInput)
        {
            throw new NotSupportedException(
                "Continuous virtual gamepad mappings are only available on Tartarus Pro.");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var id = keymapId.Trim();
            if (!_keymapAssignments.TryGetValue(id, out var assignments))
                throw new ArgumentException($"Unknown keymap '{id}'.", nameof(keymapId));
            var replacement = NormalizeGamepadBindingsCore(id, assignments, bindings);
            var changed = !SameGamepadBindings(_keymapGamepadBindings[id], replacement);
            if (changed)
            {
                _keymapGamepadBindings[id] = replacement;
                _ = ResetGamepadCore(disconnect: true);
                MarkKeymapStructureChanged();
            }
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
        await FlushVirtualGamepadResetAsync().ConfigureAwait(false);
    }
}
