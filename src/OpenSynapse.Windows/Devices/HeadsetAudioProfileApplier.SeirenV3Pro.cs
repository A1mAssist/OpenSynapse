using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class HeadsetAudioProfileApplier
{
    internal static async Task ApplySeirenV3ProAsync(
        RazerHeadsetAudioService service,
        HeadsetProfileSettings profile,
        List<ProfileSettingApplyResult> results,
        CancellationToken cancellationToken)
    {
        const string key = "headset.parametric-eq";
        var saved = profile.SeirenParametricEq;
        if (saved is null)
        {
            return;
        }

        try
        {
            if (saved.PresetId is not { } rawPresetId ||
                rawPresetId is < byte.MinValue or > byte.MaxValue ||
                !RazerSeirenV3ProProtocol.IsPreset((byte)rawPresetId))
            {
                throw new InvalidDataException(
                    "Seiren parametric EQ profile has a missing or unsupported preset.");
            }

            var presetId = (byte)rawPresetId;
            if (saved.Bands is not { Count: RazerSeirenV3ProProtocol.BandCount } savedBands)
            {
                throw new InvalidDataException(
                    "Seiren parametric EQ profile requires eight saved bands.");
            }

            var bandsByIndex = new SeirenParametricEqBandProfile[RazerSeirenV3ProProtocol.BandCount];
            foreach (var band in savedBands)
            {
                if (band is null)
                {
                    throw new InvalidDataException(
                        "Seiren parametric EQ profile bands must not contain null entries.");
                }

                if (band.Index is < 0 or >= RazerSeirenV3ProProtocol.BandCount)
                {
                    throw new InvalidDataException(
                        $"Seiren parametric EQ band index {band.Index} is outside 0..{RazerSeirenV3ProProtocol.BandCount - 1}.");
                }

                if (band.Frequency is < RazerSeirenV3ProProtocol.MinimumFrequency or >
                    RazerSeirenV3ProProtocol.MaximumFrequency)
                {
                    throw new InvalidDataException(
                        "Seiren parametric EQ profile contains an out-of-range frequency.");
                }

                if (band.GainTenths is < RazerSeirenV3ProProtocol.MinimumGainTenths or >
                    RazerSeirenV3ProProtocol.MaximumGainTenths)
                {
                    throw new InvalidDataException(
                        "Seiren parametric EQ profile contains an out-of-range gain.");
                }

                if (band.QFactorTenths is < RazerSeirenV3ProProtocol.MinimumQTenths or >
                    RazerSeirenV3ProProtocol.MaximumQTenths)
                {
                    throw new InvalidDataException(
                        "Seiren parametric EQ profile contains an out-of-range Q factor.");
                }

                if (band.FilterType is not (3 or 4 or 5))
                {
                    throw new InvalidDataException(
                        "Seiren parametric EQ profile contains an unsupported filter type.");
                }

                if (bandsByIndex[band.Index] is not null)
                {
                    throw new InvalidDataException(
                        $"Duplicate Seiren parametric EQ band {band.Index}.");
                }

                bandsByIndex[band.Index] = band;
            }

            if (bandsByIndex.Any(band => band is null))
            {
                throw new InvalidDataException(
                    "Seiren parametric EQ bands must cover indices 0..7.");
            }

            if (saved.Statuses is not { Count: RazerSeirenV3ProProtocol.StatusCount } savedStatuses)
            {
                throw new InvalidDataException(
                    "Seiren parametric EQ profile requires ten saved status entries.");
            }

            var statuses = new byte[RazerSeirenV3ProProtocol.StatusCount];
            for (var index = 0; index < savedStatuses.Count; index++)
            {
                if (savedStatuses[index] is not (0 or 1))
                {
                    throw new InvalidDataException(
                        "Seiren parametric EQ profile statuses must contain only 0 or 1.");
                }

                statuses[index] = (byte)savedStatuses[index];
            }

            if (saved.HighPassEnabled is not { } highPassEnabled)
            {
                throw new InvalidDataException(
                    "Seiren parametric EQ profile requires an explicit high-pass filter state.");
            }

            if (saved.HighPassValue is not { } rawHighPassValue ||
                rawHighPassValue is < 0 or > 5)
            {
                throw new InvalidDataException(
                    "Seiren high-pass filter value must be between 0 and 5.");
            }

            var highPassValue = (byte)rawHighPassValue;
            RazerSeirenV3ProProtocol.ValidateHighPass(highPassEnabled, highPassValue);
            var preset = RazerSeirenV3ProProtocol.PresetFor(presetId);
            var hardwareProfile = RazerSeirenV3ProProtocol.ProfileIdFor(preset);
            var bands = new RazerParametricEqBand[RazerSeirenV3ProProtocol.BandCount];
            for (var index = 0; index < bands.Length; index++)
            {
                var band = bandsByIndex[index]!;
                if (statuses[index] != (band.Enabled ? 1 : 0))
                {
                    throw new InvalidDataException(
                        $"Seiren parametric EQ status {index} does not match its saved band.");
                }

                bands[index] = new RazerParametricEqBand(
                    hardwareProfile,
                    0,
                    (byte)index,
                    band.Enabled ? (byte)1 : (byte)0,
                    (ushort)band.Frequency,
                    (sbyte)band.GainTenths,
                    (byte)band.QFactorTenths,
                    (byte)band.FilterType);
            }

            RazerSeirenV3ProProtocol.ValidateBands(bands);

            await service.SetSeirenV3ProStateAsync(
                presetId,
                bands,
                highPassEnabled,
                highPassValue,
                cancellationToken,
                statuses).ConfigureAwait(false);
            results.Add(new(key, ProfileSettingApplyStatus.Applied));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            results.Add(new(key, ProfileSettingApplyStatus.Failed, exception.Message));
        }
    }
}
