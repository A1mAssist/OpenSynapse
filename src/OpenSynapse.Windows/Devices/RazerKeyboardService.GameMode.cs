using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerKeyboardGameModeOptions(
    bool DisableWindowsKey,
    bool DisableAltTab,
    bool DisableAltF4);

public sealed partial class RazerKeyboardService
{
    /// <summary>
    /// Protocol-25 keyboards whose bundle declares gameMode.hasGameModeLED. The LED
    /// is an indicator, not the game-mode state; 0249/0277/02C4/02EB have no gameMode block.
    /// </summary>
    internal static readonly IReadOnlySet<ushort> GameModeLedProducts = new HashSet<ushort>
    {
        0x023E, 0x024F, 0x0250, 0x0251, 0x028E, 0x02B1, 0x02B3, 0x02CC,
        0x02D0, 0x02D1, 0x02D4, 0x02D8, 0x02E3, 0x02E4, 0x02E5, 0x02E6,
        0x02EA, 0x02F0, 0x02F4,
    };

    // The 02D0 bundle enables only hasGameModeLED; it never uses the shared 00/88
    // state command that other protocol-25 keyboards expose.
    private bool UsesGameModeLedOnly =>
        RazerProductAliases.Canonical(_productId) == 0x02D0 &&
        GameModeLedProducts.Contains(_productId);

    public async Task SetGameModeAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        var ledOnly = UsesGameModeLedOnly;
        bool? previousState = null;
        var stateSupported = !ledOnly;
        if (stateSupported)
        {
            try
            {
                var response = await QueryAsync(
                    RazerKeyboardProtocol.GetGameModeState, "read game mode", cancellationToken)
                    .ConfigureAwait(false);
                previousState = RazerKeyboardProtocol.ReadGameModeState(response).GameMode != 0;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                stateSupported = false;
                if (!GameModeLedProducts.Contains(_productId)) throw;
            }
        }

        var ledSupported = GameModeLedProducts.Contains(_productId);
        bool? previousLed = null;
        if (ledSupported)
        {
            try
            {
                previousLed = await ReadGameLedCoreAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                ledSupported = false;
            }
        }

        var previous = previousState ?? previousLed
            ?? throw new InvalidOperationException("The keyboard did not report a game-mode state.");
        if (previous == enabled &&
            (!stateSupported || previousState == enabled) &&
            (!ledSupported || previousLed == enabled))
        {
            return;
        }

        try
        {
            if (stateSupported)
                await QueryAsync(
                    transaction => RazerKeyboardProtocol.SetGameModeState(
                        transaction, enabled ? (byte)1 : (byte)0),
                    "set game mode",
                    cancellationToken).ConfigureAwait(false);
            if (ledSupported)
                await QueryAsync(
                    transaction => RazerKeyboardProtocol.SetGameLedState(transaction, enabled),
                    "set game mode indicator",
                    cancellationToken).ConfigureAwait(false);

            var actualState = stateSupported
                ? await ReadGameModeStateCoreAsync(cancellationToken).ConfigureAwait(false)
                : (bool?)null;
            var actualLed = ledSupported
                ? await ReadGameLedCoreAsync(cancellationToken).ConfigureAwait(false)
                : (bool?)null;
            if ((actualState ?? actualLed) != enabled ||
                (actualState is not null && actualState != enabled) ||
                (actualLed is not null && actualLed != enabled))
            {
                throw new InvalidOperationException(
                    $"Game mode readback was state={actualState?.ToString() ?? "n/a"}, " +
                    $"led={actualLed?.ToString() ?? "n/a"}, expected {enabled}.");
            }
        }
        catch (Exception failure)
        {
            try
            {
                if (stateSupported && previousState is { } state)
                    await QueryAsync(
                        transaction => RazerKeyboardProtocol.SetGameModeState(
                            transaction, state ? (byte)1 : (byte)0),
                        "restore game mode", CancellationToken.None).ConfigureAwait(false);
                if (ledSupported && previousLed is { } led)
                    await QueryAsync(
                        transaction => RazerKeyboardProtocol.SetGameLedState(transaction, led),
                        "restore game mode indicator", CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception recovery)
            {
                throw new IOException(
                    "Game-mode update failed and the previous state could not be restored.",
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }

    public async Task<bool?> ReadGameModeStateAsync(CancellationToken cancellationToken = default)
    {
        using var maintenance = OpenSynapse.Windows.Devices.RazerPeripheralFirmwareMaintenance
            .EnterEndpointOperation(_devicePath);
        return await ReadGameModeStateCoreAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<bool?> ReadGameModeStateCoreAsync(CancellationToken cancellationToken)
    {
        if (UsesGameModeLedOnly)
            return await ReadGameLedCoreAsync(cancellationToken).ConfigureAwait(false);

        Exception? stateFailure = null;
        try
        {
            var response = await QueryAsync(
                RazerKeyboardProtocol.GetGameModeState, "read game mode", cancellationToken)
                .ConfigureAwait(false);
            return RazerKeyboardProtocol.ReadGameModeState(response).GameMode != 0;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            stateFailure = exception;
        }

        if (!GameModeLedProducts.Contains(_productId)) throw stateFailure;
        try
        {
            return await ReadGameLedCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"game mode LED fallback failed: {exception.Message}");
            throw stateFailure;
        }
    }

    private async Task<bool> ReadGameLedCoreAsync(CancellationToken cancellationToken)
    {
        var response = await QueryAsync(
            RazerKeyboardProtocol.GetGameLedState, "read game mode indicator", cancellationToken)
            .ConfigureAwait(false);
        return RazerKeyboardProtocol.ReadGameLedState(response);
    }

    /// <summary>02D0 stores its standard gaming-mode switches in each profile's selection byte.</summary>
    internal static bool SupportsCustomGameModeOptions(ushort productId) =>
        RazerProductAliases.Canonical(productId) == 0x02D0;

    public async Task<RazerKeyboardGameModeOptions?> ReadGameModeOptionsAsync(
        CancellationToken cancellationToken = default)
    {
        if (!SupportsCustomGameModeOptions(_productId)) return null;
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        try
        {
            var profileId = await ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
            return (await ReadGameModeOptionsCoreAsync(profileId, cancellationToken).ConfigureAwait(false)).Options;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard game mode options unavailable: {exception.Message}");
            return null;
        }
    }

    public Task SetGameModeOptionsAsync(
        RazerKeyboardGameModeOptions options,
        CancellationToken cancellationToken = default) => SetGameModeOptionsAsync(options, cancellationToken, null);

    internal async Task SetGameModeOptionsAsync(
        RazerKeyboardGameModeOptions options, CancellationToken cancellationToken, byte? expectedProfileId)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!SupportsCustomGameModeOptions(_productId))
            throw new NotSupportedException("This keyboard does not expose game-mode options.");
        if (!options.DisableWindowsKey)
            throw new NotSupportedException("This keyboard always disables the Windows key while game mode is active.");

        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var profileId = await ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        EnsureWritableProfile(profileId, expectedProfileId);
        var state = await ReadGameModeOptionsCoreAsync(profileId, cancellationToken).ConfigureAwait(false);
        // Synapse writes PC switches in bits 0..3 and preserves the Mac selection in
        // bits 4..7. Windows and the reserved bit stay set for every profile update.
        var targetSelection = (byte)(
            (state.Selection.Selection & 0xF0) |
            0x03 |
            (options.DisableAltTab ? 0x04 : 0) |
            (options.DisableAltF4 ? 0x08 : 0));
        if (targetSelection == state.Selection.Selection) return;

        try
        {
            await WriteGameModeSelectionCoreAsync(
                profileId, targetSelection, cancellationToken).ConfigureAwait(false);
            var actual = await ReadGameModeSelectionCoreAsync(profileId, cancellationToken).ConfigureAwait(false);
            if (actual.Selection != targetSelection ||
                actual.Extension != state.Selection.Extension)
                throw new InvalidOperationException("The keyboard kept different game-mode options.");
        }
        catch (Exception failure)
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await WriteGameModeSelectionCoreAsync(
                    profileId, state.Selection.Selection, state.Selection.Extension, cleanup.Token)
                    .ConfigureAwait(false);
                var restored = await ReadGameModeSelectionCoreAsync(profileId, cleanup.Token).ConfigureAwait(false);
                if (restored != state.Selection)
                    throw new InvalidOperationException("The keyboard did not restore its previous game-mode options.");
            }
            catch (Exception recovery)
            {
                throw new IOException(
                    "Game-mode options update failed and the previous state could not be restored.",
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }

    private async Task<(
        RazerKeyboardGameModeOptions Options,
        RazerKeyboardProtocol.GameModeSelection Selection)> ReadGameModeOptionsCoreAsync(
        byte profileId, CancellationToken cancellationToken)
    {
        if (profileId == 0)
            throw new InvalidDataException("A verified onboard profile is required to read game-mode options.");
        var selection = await ReadGameModeSelectionCoreAsync(profileId, cancellationToken).ConfigureAwait(false);
        return (new RazerKeyboardGameModeOptions(
            true,
            (selection.Selection & 0x04) != 0,
            (selection.Selection & 0x08) != 0), selection);
    }

    private async Task<RazerKeyboardProtocol.GameModeSelection> ReadGameModeSelectionCoreAsync(
        byte profileId, CancellationToken cancellationToken) =>
        RazerKeyboardProtocol.ReadGameModeSelection(
            await QueryAsync(
                transaction => RazerKeyboardProtocol.GetGameModeSelection(transaction, profileId),
                "read game mode selection",
                cancellationToken).ConfigureAwait(false), profileId);

    private Task WriteGameModeSelectionCoreAsync(
        byte profileId, byte selection, CancellationToken cancellationToken) =>
        QueryAsync(
            transaction => RazerKeyboardProtocol.SetGameModeSelection(
                transaction, profileId, selection),
            "set game mode selection",
            cancellationToken);

    private Task WriteGameModeSelectionCoreAsync(
        byte profileId, byte selection, byte extension, CancellationToken cancellationToken) =>
        QueryAsync(
            transaction => RazerKeyboardProtocol.SetGameModeSelection(
                transaction, profileId, selection, extension),
            "set game mode selection",
            cancellationToken);
}
