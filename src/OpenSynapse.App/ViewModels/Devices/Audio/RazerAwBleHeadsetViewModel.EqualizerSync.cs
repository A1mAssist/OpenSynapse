using Microsoft.UI.Xaml;
using OpenSynapse.Core.Audio;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerAwBleHeadsetViewModel
{
    private readonly EqualizerReadback _eqReadback = new();
    private string EqDraftPreset => $"{SelectedEqPresetIndex}:{CustomEqEnabled}";

    private void AcceptEqReadback() => _eqReadback.Accept(EqDraftPreset, CustomEqBands.Select(band => band.Level));

    internal async Task PollEqualizerAsync(Func<bool> isCurrent, CancellationToken cancellationToken)
    {
        if (_disposed || !isCurrent() || IsBusy || _service is not { } service || EqPresetVisibility != Visibility.Visible ||
            _eqReadback.Begin(EqDraftPreset, CustomEqBands.Select(band => band.Level)) is not { } revision) return;
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed || IsBusy || !isCurrent() || !ReferenceEquals(service, _service)) return;
            var preset = await service.ReadEqPresetAsync(cancellationToken);
            if (_disposed || IsBusy || !isCurrent() || !ReferenceEquals(service, _service)) return;
            var bands = CustomEqVisibility == Visibility.Visible || CustomEqEnabled
                ? await service.ReadCustomEqBandsAsync(cancellationToken) : null;
            var index = IndexOfPreset(preset);
            if (index < 0 || !isCurrent() || IsBusy || !ReferenceEquals(service, _service) ||
                !_eqReadback.CanApply(revision, EqDraftPreset, CustomEqBands.Select(band => band.Level))) return;
            SelectedEqPresetIndex = index;
            CustomEqEnabled = RazerAwBleProtocol.IsCustomEqPreset(preset);
            if (bands is not null) ApplyCustomEqBands(bands);
            AcceptEqReadback();
        }
        catch (Exception exception) when (IsExpected(exception) || exception is TimeoutException)
        {
            // A transient poll failure keeps the last good state and any draft.
        }
        finally { _sessionGate.Release(); }
    }
}
