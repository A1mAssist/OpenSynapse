using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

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
}
