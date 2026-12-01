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
            for (var index = 0; index < _analogLevels.Length; index++)
            {
                var level = report.Span[index + 1];
                var previous = _analogLevels[index];
                var bit = 1u << index;
                if (level > previous && level >= RazerKeypadInputCatalog.AnalogActuation) next |= bit;
                else if (level < previous && level <= RazerKeypadInputCatalog.AnalogActuation) next &= ~bit;
                _analogLevels[index] = level;
            }
            var released = _analogPressed & ~next;
            var pressed = next & ~_analogPressed;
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
            }
            catch (Exception inputError)
            {
                try { await ReleaseAllCoreAsync().ConfigureAwait(false); }
                catch (Exception cleanupError) { throw new AggregateException(inputError, cleanupError); }
                throw;
            }
            return true;
        }
        finally { _gate.Release(); }
    }
}
