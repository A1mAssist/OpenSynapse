#if DEBUG
using OpenSynapse.Windows.Devices;
using OpenSynapse.Core.Profiles;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHeadsetAudioViewModel
{
    private Func<byte, IReadOnlyList<byte>, CancellationToken, Task<RazerHeadsetEqSnapshot>>? _onboardEqQaWrite;
    private Func<byte, CancellationToken, Task>? _onboardEqQaSelect;

    internal async Task CheckOnboardEqQaAsync()
    {
        foreach (var productId in new ushort[] { 0x0555, 0x0567, 0x0568, 0x056B, 0x056C, 0x056E, 0x0565, 0x0574, 0x0587, 0x0588 })
        {
            var vm = new RazerHeadsetAudioViewModel(new("qa-no-hardware", productId, "EQ QA", 64,
                HasControlInterface: false, Transport: productId == 0x0555 ? RazerHeadsetAudioTransport.Mxic64 : RazerHeadsetAudioTransport.Billie64));
            if (vm.ToFirmwareBand(-5) != 0xFB || vm.ToFirmwareBand(0) != 0 || vm.ToFirmwareBand(12) != 12 ||
                vm.FromFirmwareBand(0xFB) != -5 || vm.FromFirmwareBand(0) != 0 || vm.FromFirmwareBand(12) != 12)
                throw new InvalidOperationException($"Incorrect dB encoding for {productId:X4}");
        }
        ApplyEqualizerReadback(new(250, new byte[10]));
        EqBands[0].Level = -7;
        var desired = EqBands.Select(band => ToFirmwareBand(band.Level)).ToArray();
        var apply = PrepareAutoApply(HeadsetAudioSetting.EqBands)
            ?? throw new InvalidOperationException("Missing EQ draft");
        // The second bank has the same curve as the queued edit: identity must still distinguish them.
        ApplyEqualizerReadback(new(251, desired));
        byte? written = null;
        _onboardEqQaWrite = (preset, bands, _) =>
        {
            written = preset;
            if (!bands.SequenceEqual(desired) || bands[0] != 0xF9 || bands[1] != 0)
                throw new InvalidOperationException("Queued curve changed or signed dB encoding is incorrect");
            return Task.FromResult(new RazerHeadsetEqSnapshot(251, preset, new byte[10]));
        };
        try
        {
            if (await apply(CancellationToken.None) is { } error) throw new InvalidOperationException(error);
            if (written != 250 || ActivePresets[SelectedEqPresetIndex].Value != 250 ||
                ResolveHeadsetProfileSettings()?.EqBandsByPreset is not { } banks ||
                banks.Count != 1 || banks["FA"]["0"] != -7)
                throw new InvalidOperationException("Queued EQ targeted the wrong bank or lost precision");
            ApplyEqualizerReadback(new(249, Enumerable.Repeat((byte)0xFD, 10).ToArray()));
            if (EqPresetOptions[SelectedEqPresetIndex] != "0xF9" || EqBands[0].Level != -3)
                throw new InvalidOperationException("Unknown hardware preset left stale UI");
            ApplyEqualizerReadback(new(250, desired));
            await CheckOnboardEqRecoveryQaAsync();
        }
        finally { _onboardEqQaWrite = null; }
    }

    private async Task CheckOnboardEqRecoveryQaAsync()
    {
        var save = _saveProfileAsync;
        var settings = ResolveHeadsetProfileSettings()!;
        var savedBanks = settings.EqBandsByPreset;
        byte selected = 250;
        byte[] previous = EqBands.Select(band => ToFirmwareBand(band.Level)).ToArray();
        var hardware = new Dictionary<byte, byte[]> { [250] = previous, [255] = new byte[10] };
        _onboardEqQaSelect = (preset, _) => { selected = preset; return Task.CompletedTask; };
        _onboardEqQaWrite = (preset, bands, _) =>
        {
            var snapshot = new RazerHeadsetEqSnapshot(selected, preset, hardware[preset]);
            hardware[preset] = bands.ToArray();
            selected = preset;
            return Task.FromResult(snapshot);
        };
        try
        {
            _saveProfileAsync = _ => Task.FromResult(false);
            EqBands[0].Level = -4;
            await ApplyOnboardEqBandsAsync(CancellationToken.None);
            if (!HasError || selected != 250 || !hardware[250].SequenceEqual(previous) ||
                EqBands[0].Level != -7 || !ReferenceEquals(savedBanks, settings.EqBandsByPreset))
                throw new InvalidOperationException("Failed profile save did not restore hardware, UI and saved banks");

            var replay = new HeadsetProfileSettings
            {
                EqBands = Enumerable.Range(0, 10).ToDictionary(i => i.ToString(), _ => -2),
                EqBandsByPreset = new() { ["FA"] = Enumerable.Range(0, 10).ToDictionary(i => i.ToString(), _ => -3d) },
            };
            await ApplyPersistedOnboardEqAsync(replay, CancellationToken.None);
            if (selected != 250 || hardware[255].Any(value => value != 0xFE) || hardware[250].Any(value => value != 0xFD))
                throw new InvalidOperationException("Legacy Custom or bank replay changed meaning");
            var write = _onboardEqQaWrite;
            _onboardEqQaWrite = (preset, bands, token) => preset == 250
                ? throw new IOException("QA replay failure") : write(preset, bands, token);
            try
            {
                await ApplyPersistedOnboardEqAsync(replay, CancellationToken.None);
                throw new InvalidOperationException("Replay failure was hidden");
            }
            catch (IOException) { }
            if (selected != 250) throw new InvalidOperationException("Failed replay left Custom selected");
            ErrorText = string.Empty;
            OperationStatusText = string.Empty;
        }
        finally
        {
            _saveProfileAsync = save;
            _onboardEqQaSelect = null;
        }
    }
}
#endif
