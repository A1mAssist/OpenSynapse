using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private bool _hasSensa;
    private int _sensaModeIndex;
    private double _sensaGain = 100;

    private bool IsSensaHaptics => _connection.ProductId == 0x059F;

    public Visibility SensaVisibility =>
        _hasSensa ? Visibility.Visible : Visibility.Collapsed;

    public IReadOnlyList<string> SensaModeOptions =>
    [
        "HD Haptics",
        "Audio to Haptics",
        "ERM Emulation",
        "HD + Audio to Haptics",
    ];

    public int SensaModeIndex
    {
        get => _sensaModeIndex;
        set => SetField(ref _sensaModeIndex, Math.Clamp(value, 0, 3));
    }

    public double SensaGain
    {
        get => _sensaGain;
        set
        {
            if (!SetField(ref _sensaGain, Math.Clamp(value, 0, 100))) return;
            OnPropertyChanged(nameof(SensaGainText));
        }
    }

    public string SensaGainText => $"{Math.Round(SensaGain)}";

    internal async Task LoadSensaAsync(CancellationToken cancellationToken)
    {
        if (!IsSensaHaptics) return;
        try
        {
            await using var service = await RazerSensaHapticsService
                .OpenAsync(_diagnostic, cancellationToken)
                .ConfigureAwait(false);
            if (service is null)
            {
                _hasSensa = false;
            }
            else
            {
                SensaModeIndex = await service.ReadModeAsync(cancellationToken).ConfigureAwait(false);
                _hasSensa = true;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            _diagnostic?.Invoke($"Sensa endpoint read failed: {exception.Message}");
            _hasSensa = false;
        }

        OnPropertyChanged(nameof(SensaVisibility));
        OnPropertyChanged(nameof(SensaGainText));
    }

    public Task ApplySensaAsync(CancellationToken cancellationToken = default) =>
        RunWriteCoreAsync(
            async token =>
            {
                await using var service = await RazerSensaHapticsService
                    .OpenAsync(_diagnostic, token)
                    .ConfigureAwait(false);
                if (service is null)
                {
                    throw new IOException("The Sensa haptics endpoint is not attached.");
                }

                var mode = (byte)SensaModeIndex;
                await service.SetModeAsync(mode, token).ConfigureAwait(false);
                await service
                    .SetGainAsync(mode, RazerSensaHapticsProtocol.AllBodyParts,
                        (ushort)Math.Round(SensaGain), token)
                    .ConfigureAwait(false);
            },
            cancellationToken);
}
