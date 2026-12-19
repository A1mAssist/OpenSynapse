namespace OpenSynapse.Core.Audio;

/// <summary>
/// THX V3 headsets without a firmware-state switch keep their audible render EQ
/// and the hardware preset bank in separate stores. Razer's Synapse updates both
/// in one edit; this bridge performs the matching render-side write and rollback.
/// </summary>
public static class ThxRenderEqBridge
{
    public static bool SupportsFirmwareSync(ushort productId) =>
        productId is 0x0565 or 0x056E;

    public static string RenderPresetName(byte firmwarePreset) => firmwarePreset switch
    {
        0x07 => "Game Mode",
        0x08 => "Music Mode",
        0x09 => "Cinema Mode",
        0x00 or 0xFF => "Custom",
        _ => "Custom",
    };

    public static byte? FirmwarePresetForRender(string? presetId, string? displayName = null)
    {
        var named = false;
        foreach (var name in new[] { presetId, displayName })
        {
            var normalized = name?.Trim().ToLowerInvariant();
            if (string.IsNullOrEmpty(normalized)) continue;
            named = true;
            if (normalized is "game" or "game mode") return 0x07;
            if (normalized is "music" or "music mode") return 0x08;
            if (normalized is "movie" or "movie mode" or "cinema" or "cinema mode") return 0x09;
            if (normalized is "custom") return 0xFF;
        }
        // Razer's Odessa hook falls back to the custom firmware bank for extra THX presets.
        return named ? (byte)0xFF : null;
    }

    public static string ResolvePresetId(ThxAudioState state, byte firmwarePreset)
    {
        var expected = RenderPresetName(firmwarePreset);
        return state.Presets.FirstOrDefault(preset =>
            string.Equals(preset.Id, expected, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(preset.DisplayName, expected, StringComparison.OrdinalIgnoreCase))?.Id ?? expected;
    }

    public static ThxAudioState ValidateSnapshot(ThxAudioStatus status)
    {
        if (status.Availability != ThxAudioAvailability.Available ||
            status.State is not { CanEdit: true, SelectedPresetId: { Length: > 0 } } state ||
            state.EqualizerBands.Count != 10)
        {
            throw new IOException(status.Error ?? "THX render EQ state is unavailable.");
        }
        return state;
    }

    public static async Task<ThxAudioStatus> ApplyAsync(
        IThxAudioController controller,
        ThxAudioState state,
        byte firmwarePreset,
        IReadOnlyList<double> gainsDb,
        CancellationToken cancellationToken = default)
    {
        ValidateGains(gainsDb);
        var presetId = ResolvePresetId(state, firmwarePreset);
        var status = await controller.SelectPresetAsync(
            ThxAudioEndpoint.Headphones, presetId, gainsDb, cancellationToken).ConfigureAwait(false);
        return RequireApplied(status, $"THX rejected render EQ preset '{presetId}'.");
    }

    public static async Task<ThxAudioStatus> RestoreAsync(
        IThxAudioController controller,
        ThxAudioState state,
        CancellationToken cancellationToken = default)
    {
        if (state.SelectedPresetId is not { Length: > 0 } presetId ||
            state.EqualizerBands.Count != 10)
        {
            throw new InvalidDataException("THX render EQ snapshot is incomplete.");
        }
        var gains = state.EqualizerBands.Select(band => band.GainDb).ToArray();
        ValidateGains(gains);
        var status = await controller.SelectPresetAsync(
            ThxAudioEndpoint.Headphones, presetId, gains, cancellationToken).ConfigureAwait(false);
        return RequireApplied(status, "THX render EQ rollback failed.");
    }

    private static void ValidateGains(IReadOnlyList<double> gainsDb)
    {
        ArgumentNullException.ThrowIfNull(gainsDb);
        if (gainsDb.Count != 10 || gainsDb.Any(value => !double.IsFinite(value)))
        {
            throw new ArgumentException("THX render EQ must contain ten finite gains.", nameof(gainsDb));
        }
    }

    private static ThxAudioStatus RequireApplied(ThxAudioStatus status, string message)
    {
        if (status.Availability != ThxAudioAvailability.Available || status.State is null)
        {
            throw new IOException(status.Error ?? message);
        }
        return status;
    }
}
