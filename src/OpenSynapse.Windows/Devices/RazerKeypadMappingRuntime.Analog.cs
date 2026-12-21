using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerKeypadMappingRuntime
{
    internal async Task<bool> ProcessAnalogReportAsync(
        ReadOnlyMemory<byte> report, CancellationToken cancellationToken = default)
    {
        if (!_useAnalogInput || report.IsEmpty || report.Span[0] != RazerKeypadInputCatalog.AnalogReportId)
            return false;
        if (report.Length < RazerKeypadInputCatalog.AnalogKeyCount + 1)
            throw new InvalidDataException("Tartarus Pro analog report is missing key levels.");

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var next = _analogPressed;
            var shiftOwners = _hyperShiftOwners;
            for (var index = 0; index < _analogLevels.Length; index++)
            {
                var button = RazerKeypadInputCatalog.AnalogButton(index);
                var level = report.Span[index + 1];
                if ((_analogPressed & (1u << index)) != 0)
                {
                    if (level < _analogLevels[index] && level <= _analogHeldActuation[index].Release &&
                        _pressed.TryGetValue(button, out var press) && press.HyperShift) shiftOwners--;
                }
                else if (GetAssignment(button, 0) is { FunctionId: RazerHidMappingFunctions.ModeButtonkey } shift &&
                    level > _analogLevels[index] && level >= (shift.Actuation ?? LegacyActuation).Press)
                    shiftOwners++;
            }
            // Continuous axes follow raw depth, including values below the digital
            // actuation point. Eligibility starts on a fresh physical press and is
            // cleared by keymap/profile replacement so a held key cannot activate a
            // newly selected mapping until it is released and pressed again.
            if (_useAnalogInput)
            {
                for (var index = 0; index < _analogLevels.Length; index++)
                {
                    var level = report.Span[index + 1];
                    var previous = _analogLevels[index];
                    var bit = 1u << index;
                    if (level == 0)
                    {
                        _analogAxisEligible &= ~bit;
                    }
                    else if (previous == 0)
                    {
                        _analogAxisEligible |= bit;
                        _analogAxisLayer[index] = shiftOwners > 0 ? (byte)1 : (byte)0;
                    }
                }
            }
            for (var index = 0; index < _analogLevels.Length; index++)
            {
                var level = report.Span[index + 1];
                var previous = _analogLevels[index];
                var bit = 1u << index;
                var held = (_analogPressed & bit) != 0;
                var button = RazerKeypadInputCatalog.AnalogButton(index);
                var normal = GetAssignment(button, 0);
                var actuation = held ? _analogHeldActuation[index] :
                    (normal.FunctionId == RazerHidMappingFunctions.ModeButtonkey ? normal :
                        GetAssignment(button, shiftOwners > 0 ? (byte)1 : (byte)0)).Actuation ?? LegacyActuation;
                if (!held && level > previous && level >= actuation.Press)
                {
                    next |= bit;
                    _analogHeldActuation[index] = actuation;
                }
                else if (held && level < previous && level <= actuation.Release) next &= ~bit;
                _analogLevels[index] = level;
            }
            var released = _analogPressed & ~next;
            var pressed = next & ~_analogPressed;
            if ((released | pressed) != 0) PhysicalInputTracker.NoteKeyboard();
            // Keep physical state through profile replacement: a held key must be
            // released before it can start an action from the new profile.
            _analogPressed = next;
            try
            {
                if (_releasePending) await ReleaseAllCoreAsync().ConfigureAwait(false);
                for (var index = 0; index < _analogLevels.Length; index++)
                    if ((released & (1u << index)) != 0)
                        await ReleaseAsync(RazerKeypadInputCatalog.AnalogButton(index)).ConfigureAwait(false);

                // A single report can press HyperShift and its target together.
                for (var index = 0; index < _analogLevels.Length; index++)
                {
                    var bit = 1u << index;
                    if ((pressed & bit) == 0) continue;
                    var button = RazerKeypadInputCatalog.AnalogButton(index);
                    if (GetAssignment(button).FunctionId != RazerHidMappingFunctions.ModeButtonkey) continue;
                    await PressAsync(button, cancellationToken).ConfigureAwait(false);
                    pressed &= ~bit;
                }
                for (var index = 0; index < _analogLevels.Length; index++)
                    if ((pressed & (1u << index)) != 0)
                        await PressAsync(RazerKeypadInputCatalog.AnalogButton(index), cancellationToken).ConfigureAwait(false);
                PublishGamepadStateCore();
            }
            catch (Exception inputError)
            {
                try { await ReleaseAllCoreAsync().ConfigureAwait(false); }
                catch (Exception cleanupError) { throw new AggregateException(inputError, cleanupError); }
                throw;
            }
            return true;
        }
        finally
        {
            _gate.Release();
            NotifyKeymapChangedIfNeeded();
        }
    }

    private static readonly RazerAnalogActuation LegacyActuation = new(
        RazerKeypadInputCatalog.AnalogActuation, RazerKeypadInputCatalog.AnalogActuation);
    private readonly RazerAnalogActuation[] _analogHeldActuation = new RazerAnalogActuation[RazerKeypadInputCatalog.AnalogKeyCount];

    public async Task SetActuationAsync(byte button, byte mode, RazerAnalogActuation actuation,
        CancellationToken cancellationToken = default)
    {
        if (!_useAnalogInput || !RazerKeypadInputCatalog.IsAnalogButton(button))
            throw new NotSupportedException("This input does not have an analog actuation point.");
        RazerAnalogActuationCatalog.Validate(ProductId, actuation);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var assignment = GetAssignment(button, mode) with { Actuation = actuation };
            var updated = new Dictionary<(byte Button, byte Mode), RazerHidButtonAssignment>(_assignments)
            {
                [(button, mode)] = assignment,
            };
            _assignments = updated;
            _keymapAssignments[_activeKeymapId] = new(updated);
        }
        finally { _gate.Release(); }
    }
}
