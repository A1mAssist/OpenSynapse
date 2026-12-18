using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private void ApplyEqBands(IReadOnlyList<byte> bands)
    {
        if (IsCarol) _carolBands = bands.ToArray();
        var frequencies = bands.Count == 10
            ? RazerHeadsetAudioProtocol.TenBandFrequencies
            : RazerHeadsetAudioProtocol.EightBandFrequencies;
        var odessa = _connection.ProductId is 0x0565 or 0x056E;
        var (minimum, maximum, step) = IsGip ? RazerGipHeadsetProtocol.EqRange(_connection.ProductId)
            : IsProtocol40 || RazerHeadsetEqCatalog.UsesSignedBands(_connection.ProductId)
            ? (odessa ? -9d : -12d, odessa ? 6d : 12d, 1d)
            : _connection.Transport switch
        {
            RazerHeadsetAudioTransport.Feature91 when IsMarciAudio => (-12.8d, 12.7d, 0.1d),
            RazerHeadsetAudioTransport.ValkyrieT3Feature64 or RazerHeadsetAudioTransport.Jolie64 =>
                (-6d, 6d, 1d),
            RazerHeadsetAudioTransport.Mxic64 =>
                (RazerHeadsetEqScale.MinimumDb, RazerHeadsetEqScale.MaximumDb, RazerHeadsetEqScale.StepDb),
            RazerHeadsetAudioTransport.Gip60 => (-12d, 12d, 1d),
            RazerHeadsetAudioTransport.Valkyrie64 or RazerHeadsetAudioTransport.Billie64 =>
                (-12d, 12d, 1d),
            RazerHeadsetAudioTransport.Protocol25Feature65 => IsCarol ? (-12.8d, 12.7d, 0.1d) : (-12d, 12d, 1d),
            _ => (0d, 100d, 1d),
        };
        EqBands.Clear();
        for (var index = 0; index < bands.Count; index++)
        {
            var label = bands.Count == 5 ? AppStrings.Text(FiveBandLabelKeys[index])
                : frequencies[index] >= 1000 ? $"{frequencies[index] / 1000d:0.#} kHz" : $"{frequencies[index]} Hz";
            EqBands.Add(new RazerHeadsetEqBandViewModel(
                label,
                minimum,
                maximum,
                step,
                decibels: IsMarciAudio || _connection.Transport != RazerHeadsetAudioTransport.Feature91)
            {
                Level = FromFirmwareBand(bands[index]),
            });
        }

        _hasEqBands = true;
        OnPropertyChanged(nameof(EqBandsVisibility));
        AcceptEqReadback();
    }

    private async Task RefreshEqBandsAsync(CancellationToken cancellationToken)
    {
        try
        {
            var state = _connection.Transport switch
            {
                RazerHeadsetAudioTransport.Mxic64 or
                    RazerHeadsetAudioTransport.ValkyrieT3Feature64 or
                    RazerHeadsetAudioTransport.Jolie64 or
                    RazerHeadsetAudioTransport.Gip60 => await ReadMxicStateAsync(cancellationToken),
                RazerHeadsetAudioTransport.Valkyrie64 or RazerHeadsetAudioTransport.Billie64 =>
                    await ReadValkyrieStateAsync(cancellationToken),
                _ => await OpenService().ReadStateAsync(cancellationToken),
            };
            if (state.EqBands is { Count: 5 or 8 or 10 } bands)
            {
                ApplyEqBands(bands);
            }
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"refresh EQ bands: {exception.Message}");
        }
    }

    private static readonly string[] FiveBandLabelKeys =
        ["AudioEqLow", "AudioEqLowMid", "AudioEqMid", "AudioEqMidHigh", "AudioEqHigh"];
}
