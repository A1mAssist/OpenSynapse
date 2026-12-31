using System.ComponentModel;
using OpenSynapse.Core.Audio;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial record BlackSharkHeadsetConnection(
    string DevicePath,
    ushort ProductId,
    string Name,
    bool Wireless,
    int InputReportLength,
    string? ContainerId = null);

public sealed record BlackSharkHeadsetState(
    byte? BatteryPercent,
    bool? Charging,
    byte? Sidetone,
    bool? Thx,
    BlackSharkAncMode? AncMode,
    int? AncLevel,
    int? GameChatBalance,
    bool? LinkConnected = null)
{
    public byte? MicEqPreset { get; init; }
    public int[]? MicEqBands { get; init; }
    public BlackSharkHyperSpeedMode? HyperSpeedMode { get; init; }

    public bool HasHardwareResponse => BatteryPercent is not null || Charging is not null ||
        Sidetone is not null || AncMode is not null || GameChatBalance is not null ||
        MicEqPreset is not null || HyperSpeedMode is not null;
}

public sealed partial class BlackSharkHeadsetService : IAsyncDisposable
{
    private readonly BlackSharkHeadsetConnection _connection;
    private readonly BlackSharkHeadsetTransport _transport;
    private readonly Action<string>? _diagnostic;
    private readonly IThxAudioController? _speakerThx;
    private readonly bool? _linkConnected;

    private BlackSharkHeadsetService(
        BlackSharkHeadsetConnection connection,
        BlackSharkHeadsetTransport transport,
        Action<string>? diagnostic, IThxAudioController? speakerThx, bool? linkConnected = null)
    {
        _connection = connection;
        _transport = transport;
        _diagnostic = diagnostic;
        _speakerThx = speakerThx;
        _linkConnected = linkConnected;
    }

    public BlackSharkHeadsetConnection Connection => _connection;

    internal async Task<string?> ReadProfileSerialAsync(CancellationToken token)
    {
        var serial = await WindowsHidDiscovery.TryReadSerialNumberAsync(_connection.DevicePath, token).ConfigureAwait(false);
        if (ValidSerial(serial) is { } hidSerial) return hidSerial;
        if (!BlackSharkV3ProProtocol.SupportsSpeakerEq(_connection.ProductId)) return null;
        var reply = await ReadResponseAsync(BlackSharkWire.Encode("serial",
            _connection.Wireless), token).ConfigureAwait(false);
        if (reply is null) return null;
        var bytes = reply.Arguments.TakeWhile(value => value != 0).ToArray();
        return bytes.All(value => value is >= 32 and < 127) ? ValidSerial(System.Text.Encoding.ASCII.GetString(bytes)) : null;

        static string? ValidSerial(string? value)
        {
            var serial = value?.Trim();
            return WindowsHidDiscovery.IsUsableSerial(serial) &&
                !string.Equals(serial, "NOSERIALNUMBER", StringComparison.OrdinalIgnoreCase) ? serial : null;
        }
    }

    internal BlackSharkHeadsetService(
        BlackSharkHeadsetConnection connection, IRazerHeadsetHidTransport transport, Action<string>? diagnostic = null,
        IThxAudioController? speakerThx = null)
        : this(connection, new BlackSharkHeadsetTransport(transport, diagnostic), diagnostic, speakerThx)
    {
    }

    public static async Task<BlackSharkHeadsetConnection?> FindAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(BlackSharkWire.Vendor, cancellationToken)
            .ConfigureAwait(false);
        // The control shape is also used by other Razer headsets (Kraken V4 enumerates
        // FF13/FF14 with a 64-byte output report), so shape alone is not an identity
        // check. Require the BlackShark product name or one of the PIDs observed on the
        // V3 Pro; this keeps a Kraken from being shown in the BlackShark panel.
        var candidates = interfaces
            .Where(item => IsBlackSharkControlInterface(
                item.ProductId,
                item.ProductName,
                item.UsagePage,
                item.Usage,
                item.OutputReportByteLength))
            .ToArray();
        if (candidates.Length == 0)
        {
            diagnostic?.Invoke(
                $"BlackShark found no admitted 1532 control interface " +
                $"(BlackShark product name or observed PID, FF13/FF14, " +
                $"{BlackSharkV3ProProtocol.ReportLength}-byte output report); " +
                $"enumerated={string.Join(",", interfaces.Select(DescribeInterface))}");
            return null;
        }

        var chosen = candidates
            .Where(item => item.UsagePage == BlackSharkWire.Pages[0])
            .OrderByDescending(item => item.Access == DeviceAccessState.Available)
            .ThenBy(item => ProductPriority(item.ProductId))
            .FirstOrDefault()
            ?? candidates
                .OrderByDescending(item => item.Access == DeviceAccessState.Available)
                .ThenBy(item => ProductPriority(item.ProductId))
                .First();

        // The transport byte differs between the 2.4 GHz link and the wired cable. Only the pids
        // we have actually observed on hardware map to a direction; an unknown variant such as the
        // PlayStation build starts on the wireless byte, and the diagnostic below records the
        // choice so a failing link becomes evidence instead of another guess.
        var wireless = !BlackSharkV3ProProtocol.IsWiredProductId(chosen.ProductId);
        diagnostic?.Invoke(
            $"BlackShark selected vid_{chosen.VendorId:X4}&pid_{chosen.ProductId:X4} " +
            $"product='{chosen.ProductName}' usage=0x{chosen.UsagePage:X4}:0x{chosen.Usage:X4} " +
            $"out={chosen.OutputReportByteLength} in={chosen.InputReportByteLength} " +
            $"access={chosen.Access} direction={(wireless ? "wireless" : "wired")}; " +
            $"candidates={string.Join(",", candidates.Select(item => $"pid_{item.ProductId:X4}:0x{item.UsagePage:X4}:0x{item.Usage:X4}:out{item.OutputReportByteLength}"))}");
        return new BlackSharkHeadsetConnection(
            chosen.DevicePath,
            chosen.ProductId,
            BlackSharkV3ProProtocol.DescribeProduct(chosen.ProductId),
            wireless,
            chosen.InputReportByteLength,
            chosen.ContainerId)
        {
            PhysicalDeviceKey = chosen.PhysicalDeviceKey,
            SingleProfileCandidate = !candidates.Where(item => BlackSharkHeadsetConnection.ProfileProductId(item.ProductId) ==
                    BlackSharkHeadsetConnection.ProfileProductId(chosen.ProductId))
                .Any(item => !StringComparer.OrdinalIgnoreCase.Equals(item.PhysicalDeviceKey, chosen.PhysicalDeviceKey)),
        };
    }

    public static async Task<BlackSharkHeadsetService> OpenAsync(
        BlackSharkHeadsetConnection connection,
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var transport = new BlackSharkHeadsetTransport(connection.DevicePath, connection.InputReportLength, diagnostic);
        bool? linkConnected = null;
        try
        {
            try
            {
                await transport.WriteAsync(BlackSharkV3ProProtocol.CreateConnect(), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException)
            {
                diagnostic?.Invoke($"BlackShark connect query: {exception.Message}");
            }

            // Synapse switches the headset to driver mode before any state read. A unit left in
            // normal mode ignores the 64-byte command channel, so every query would time out.
            var mode = await transport.ReadDeviceModeAsync(cancellationToken).ConfigureAwait(false);
            diagnostic?.Invoke($"BlackShark device mode: {(mode is null ? "no response" : mode.Value.ToString())}");
            if (mode != BlackSharkV3ProProtocol.DeviceModeDriver)
            {
                var set = await transport.SetDeviceModeAsync(
                    BlackSharkV3ProProtocol.DeviceModeDriver, cancellationToken).ConfigureAwait(false);
                diagnostic?.Invoke($"BlackShark driver mode set: {set}");
            }

            if (connection.Wireless)
            {
                try
                {
                    var link = await transport.SendAsync(
                        BlackSharkV3ProProtocol.CreateGetWirelessConnectionStatus(), cancellationToken).ConfigureAwait(false);
                    if (link is { Arguments.Length: > 0 } && link.Status == BlackSharkV3ProProtocol.StatusOk)
                        linkConnected = link.Arguments[0] == 1;
                    diagnostic?.Invoke($"BlackShark wireless link: {linkConnected?.ToString() ?? "no response"}");
                }
                catch (Exception exception) when (exception is IOException or InvalidDataException)
                {
                    diagnostic?.Invoke($"BlackShark wireless link query: {exception.Message}");
                }
            }
        }
        catch
        {
            await transport.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        return new BlackSharkHeadsetService(connection, transport, diagnostic,
            BlackSharkV3ProProtocol.SupportsSpeakerEq(connection.ProductId)
                ? new WindowsThxHeadsetController(connection.ProductId, connection.ContainerId) : null,
            linkConnected);
    }

    public async Task<BlackSharkHeadsetState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        if (_linkConnected is false)
        {
            return new BlackSharkHeadsetState(null, null, null, null, null, null, null, false);
        }

        var battery = await ReadValueAsync(
            BlackSharkV3ProProtocol.CreateGetBattery(_connection.Wireless),
            cancellationToken).ConfigureAwait(false);
        var charging = await ReadValueAsync(
            BlackSharkV3ProProtocol.CreateGetCharging(_connection.Wireless),
            cancellationToken).ConfigureAwait(false);
        var sidetone = await ReadValueAsync(
            BlackSharkV3ProProtocol.CreateGetSidetone(_connection.Wireless),
            cancellationToken).ConfigureAwait(false);
        var anc = await ReadAncAsync(cancellationToken).ConfigureAwait(false);
        var gameChat = await ReadValueAsync(
            BlackSharkV3ProProtocol.CreateGetGameChat(_connection.Wireless),
            cancellationToken).ConfigureAwait(false);
        byte? micPreset = null;
        int[]? micBands = null;
        if (BlackSharkV3ProProtocol.SupportsMicEq(_connection.ProductId))
        {
            try
            {
                (micPreset, micBands) = await ReadMicEqualizerAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedReadFailure(exception))
            {
                _diagnostic?.Invoke($"BlackShark microphone EQ read: {exception.Message}");
            }
        }

        BlackSharkHyperSpeedMode? hyperSpeedMode = null;
        if (BlackSharkV3ProProtocol.SupportsHyperSpeedMode(_connection.ProductId))
        {
            try
            {
                hyperSpeedMode = await ReadHyperSpeedModeAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpectedReadFailure(exception))
            {
                _diagnostic?.Invoke($"BlackShark HyperSpeed mode read: {exception.Message}");
            }
        }

        return new BlackSharkHeadsetState(
            battery,
            charging is null ? null : charging != 0,
            sidetone,
            null, // THX Spatial belongs to the native audio component, not the preset-EQ HID command.
            anc.Mode,
            anc.Level,
            gameChat,
            _linkConnected)
        {
            MicEqPreset = micPreset,
            MicEqBands = micBands,
            HyperSpeedMode = hyperSpeedMode,
        };
    }

    private static bool IsExpectedReadFailure(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or TimeoutException;

    /// <summary>Reads only the battery level for the tray poll.</summary>
    public async Task<int?> TryReadBatteryPercentAsync(CancellationToken cancellationToken = default)
    {
        if (_linkConnected is false) return null;

        try
        {
            return await ReadValueAsync(
                BlackSharkV3ProProtocol.CreateGetBattery(_connection.Wireless),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is IOException or InvalidDataException or InvalidOperationException or
                Win32Exception or UnauthorizedAccessException)
        {
            _diagnostic?.Invoke($"BlackShark battery read failed: {exception.Message}");
            return null;
        }
    }

    public async Task SetSidetoneAsync(int level, CancellationToken cancellationToken = default)
    {
        var request = BlackSharkV3ProProtocol.CreateSetSidetone(level, _connection.Wireless);
        var previous = await ReadValueAsync(
            BlackSharkV3ProProtocol.CreateGetSidetone(_connection.Wireless),
            cancellationToken).ConfigureAwait(false);
        if (previous is null) throw new IOException("BlackShark sidetone could not be read before applying the setting.");
        try
        {
            await _transport.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            var actual = await ReadValueWithRetryAsync(
                BlackSharkV3ProProtocol.CreateGetSidetone(_connection.Wireless), level, cancellationToken).ConfigureAwait(false);
            if (actual is null) throw new IOException("BlackShark sidetone readback timed out.");
            if (actual != level)
            {
                throw new InvalidOperationException($"BlackShark sidetone readback was {actual?.ToString() ?? "empty"}, expected {level}.");
            }
        }
        catch
        {
            if (previous is byte restore)
            {
                await TryRestoreSidetoneAsync(restore).ConfigureAwait(false);
            }

            throw;
        }
    }

    public static async Task<ThxAudioStatus> ReadThxAsync(
        BlackSharkHeadsetConnection connection, CancellationToken cancellationToken = default)
    {
        await using var controller = new WindowsThxHeadsetController(connection.ProductId, connection.ContainerId);
        return await controller.ReadAsync(ThxAudioEndpoint.Headphones, cancellationToken).ConfigureAwait(false);
    }

    internal Task<ThxAudioStatus> ReadThxAsync(CancellationToken token) =>
        _speakerThx?.ReadAsync(ThxAudioEndpoint.Headphones, token) ??
        (BlackSharkV3ProProtocol.SupportsSpeakerEq(_connection.ProductId)
            ? Task.FromResult(new ThxAudioStatus(ThxAudioAvailability.ComponentsUnavailable, "ThxNativeMissing", null))
            : ReadThxAsync(_connection, token));

    public async Task SetThxAsync(bool enabled, CancellationToken cancellationToken = default)
    {
        if (BlackSharkV3ProProtocol.SupportsSpeakerEq(_connection.ProductId))
        {
            var output = await ApplySpeakerEqAsync(new(), cancellationToken, spatialEnabled: enabled);
            if (output.Thx?.State?.SpatialEnabled != enabled) throw new InvalidOperationException(CloudPresetStereoOnly);
        }
        else if (_speakerThx is not null) await SetThxAsync(_speakerThx, enabled, cancellationToken);
        else await SetThxAsync(_connection, enabled, cancellationToken);
    }

    internal const string CloudPresetStereoOnly = "The active cloud EQ preset requires stereo playback.";

    public static async Task SetThxAsync(
        BlackSharkHeadsetConnection connection, bool enabled, CancellationToken cancellationToken = default)
    {
        if (BlackSharkV3ProProtocol.SupportsSpeakerEq(connection.ProductId))
        {
            await using var service = await OpenAsync(connection, cancellationToken: cancellationToken);
            await service.SetThxAsync(enabled, cancellationToken);
            return;
        }
        await using var controller = new WindowsThxHeadsetController(connection.ProductId, connection.ContainerId);
        await SetThxAsync(controller, enabled, cancellationToken).ConfigureAwait(false);
    }

    private static async Task SetThxAsync(IThxAudioController controller, bool enabled, CancellationToken cancellationToken)
    {
        var previous = await controller.ReadAsync(ThxAudioEndpoint.Headphones, cancellationToken).ConfigureAwait(false);
        if (!previous.IsAvailable || previous.State is not { } previousState)
            throw new InvalidOperationException(previous.Error ?? "THX Spatial Audio is unavailable.");
        if (previousState.SpatialEnabled == enabled) return;
        try
        {
            await SetSpatialVerifiedAsync(controller, enabled, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            try
            {
                await SetSpatialVerifiedAsync(controller, previousState.SpatialEnabled, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException($"{exception.Message} THX restore failed: {restoreException.Message}", exception);
            }
            throw;
        }
    }

    private static async Task<ThxAudioStatus> SetSpatialVerifiedAsync(IThxAudioController controller, bool enabled, CancellationToken token)
    {
        var actual = await controller.SetSpatialAsync(ThxAudioEndpoint.Headphones, enabled, token).ConfigureAwait(false);
        if (!actual.IsAvailable || actual.State?.SpatialEnabled != enabled)
            throw new InvalidOperationException(actual.Error ?? "THX Spatial Audio readback did not match the requested state.");
        return actual;
    }

    public async Task SetAncAsync(
        BlackSharkAncMode mode,
        int level,
        CancellationToken cancellationToken = default)
    {
        var request = BlackSharkV3ProProtocol.CreateSetAnc(mode, level, _connection.Wireless);
        var previous = await ReadAncAsync(cancellationToken).ConfigureAwait(false);
        if (previous.Mode is null) throw new IOException("BlackShark ANC could not be read before applying the setting.");
        try
        {
            await _transport.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            var actual = await ReadAncWithRetryAsync(mode, level, cancellationToken).ConfigureAwait(false);
            if (actual.Mode is null) throw new IOException("BlackShark ANC readback timed out.");
            if (actual.Mode != mode || (mode == BlackSharkAncMode.Anc && actual.Level != BlackSharkV3ProProtocol.NormalizeAncLevel(mode, level)))
            {
                throw new InvalidOperationException($"BlackShark ANC readback was {actual.Mode}/{actual.Level}, expected {mode}/{request[BlackSharkWire.Payload + BlackSharkWire.AncLevel]}.");
            }
        }
        catch
        {
            if (previous.Mode is BlackSharkAncMode restoreMode)
            {
                await TrySendAsync(BlackSharkV3ProProtocol.CreateSetAnc(
                    restoreMode, previous.Level ?? 1, _connection.Wireless)).ConfigureAwait(false);
            }

            throw;
        }
    }

    public async Task SetGameChatAsync(int balance, CancellationToken cancellationToken = default)
    {
        var request = BlackSharkV3ProProtocol.CreateSetGameChat(balance, _connection.Wireless);
        var previousWire = await ReadValueAsync(
            BlackSharkV3ProProtocol.CreateGetGameChat(_connection.Wireless),
            cancellationToken).ConfigureAwait(false);
        if (previousWire is null) throw new IOException("BlackShark game/chat balance could not be read before applying the setting.");
        try
        {
            await _transport.WriteAsync(request, cancellationToken).ConfigureAwait(false);
            var actualBalance = await ReadValueWithRetryAsync(
                BlackSharkV3ProProtocol.CreateGetGameChat(_connection.Wireless), balance, cancellationToken).ConfigureAwait(false);
            if (actualBalance is null) throw new IOException("BlackShark game/chat balance readback timed out.");
            if (actualBalance != balance)
            {
                throw new InvalidOperationException(
                    $"BlackShark game/chat readback was {actualBalance?.ToString() ?? "empty"}, expected {balance}.");
            }
        }
        catch
        {
            if (previousWire is byte restore)
            {
                await TrySendAsync(BlackSharkV3ProProtocol.CreateSetGameChat(
                    restore, _connection.Wireless)).ConfigureAwait(false);
            }

            throw;
        }
    }

    private async Task<(BlackSharkAncMode? Mode, int? Level)> ReadAncAsync(CancellationToken cancellationToken)
    {
        var response = await ReadResponseAsync(
            BlackSharkV3ProProtocol.CreateGetAnc(_connection.Wireless), cancellationToken)
            .ConfigureAwait(false);
        if (response?.Arguments.Length >= 2 && BlackSharkWire.AncModes.Read(response.Arguments) is int mode)
        {
            return ((BlackSharkAncMode)mode, response.Arguments[BlackSharkWire.AncLevel]);
        }

        return (null, null);
    }

    private async Task<byte?> ReadValueWithRetryAsync(byte[] request, int expected, CancellationToken cancellationToken)
    {
        byte? value = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            value = await ReadValueAsync(request, cancellationToken).ConfigureAwait(false);
            if (value == expected)
            {
                return value;
            }

            if (attempt < 2) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        }

        return value;
    }

    private async Task<(BlackSharkAncMode? Mode, int? Level)> ReadAncWithRetryAsync(
        BlackSharkAncMode mode, int level,
        CancellationToken cancellationToken)
    {
        (BlackSharkAncMode? Mode, int? Level) value = (null, null);
        for (var attempt = 0; attempt < 3; attempt++)
        {
            value = await ReadAncAsync(cancellationToken).ConfigureAwait(false);
            if (value.Mode == mode && (mode != BlackSharkAncMode.Anc || value.Level == BlackSharkV3ProProtocol.NormalizeAncLevel(mode, level)))
            {
                return value;
            }

            if (attempt < 2) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
        }

        return value;
    }

    private async Task<BlackSharkV3ProResponse?> ReadResponseAsync(byte[] request, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _transport.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response is null) _diagnostic?.Invoke($"BlackShark query 0x{request[BlackSharkWire.Command]:X2} timed out.");
            return response;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            _diagnostic?.Invoke($"BlackShark query 0x{request[BlackSharkWire.Command]:X2} failed: {exception.Message}");
            return null;
        }
    }

    private async Task<byte?> ReadValueAsync(
        byte[] request,
        CancellationToken cancellationToken)
    {
        var expectedClass = request[BlackSharkWire.Command];
        var response = await ReadResponseAsync(request, cancellationToken).ConfigureAwait(false);
        if (response is null || response.CommandClass != expectedClass || response.Arguments.Length == 0)
        {
            _diagnostic?.Invoke($"BlackShark GET class 0x{expectedClass:X2} returned no usable response.");
            return null;
        }

        _diagnostic?.Invoke(
            $"BlackShark GET class 0x{expectedClass:X2} answered value=0x{response.Arguments[0]:X2} " +
            $"direction=0x{request[BlackSharkWire.Direction]:X2}");
        return response.Arguments[0];
    }

    private async Task TryRestoreSidetoneAsync(byte level)
    {
        try
        {
            await _transport.WriteAsync(
                BlackSharkV3ProProtocol.CreateSetSidetone(level, _connection.Wireless), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"BlackShark sidetone restore failed: {exception.Message}");
        }
    }

    private async Task TrySendAsync(byte[] report)
    {
        try
        {
            await _transport.WriteAsync(report, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"BlackShark restore write failed: {exception.Message}");
        }
    }

    internal static bool IsBlackSharkControlInterface(
        ushort productId,
        string? productName,
        ushort usagePage,
        ushort usage,
        int outputReportByteLength)
    {
        // The V2 HyperSpeed is an AudioOdessaT2Wireless device, not a V3 Pro.
        // Keep it out of this panel even when a stale catalog has no entry for it.
        if (BlackSharkV3ProProtocol.IsHyperSpeedProductId(productId))
        {
            return false;
        }

        // Only the dedicated V3 Pro panel's catalog entries are admitted. An unlisted
        // V3 Pro revision may still use the product-name fallback; V3/V3 X siblings
        // must not, or they render with the wrong command map.
        var channel = RazerHeadsetChannelCatalog.Resolve(productId);
        if (channel == RazerHeadsetChannel.Unsupported &&
            RazerHeadsetChannelCatalog.IsKnown(productId))
        {
            return false;
        }

        var namedV3Pro = productName?.Contains(
            BlackSharkWire.NameFragment, StringComparison.OrdinalIgnoreCase) == true;
        if (channel != RazerHeadsetChannel.DedicatedBlackShark &&
            !(channel == RazerHeadsetChannel.Unsupported && namedV3Pro))
        {
            return false;
        }

        if (!BlackSharkWire.Pages.Contains(usagePage) || usage != BlackSharkWire.Usage ||
            outputReportByteLength < BlackSharkV3ProProtocol.ReportLength)
        {
            return false;
        }

        return true;
    }

    // Only the wireless dongle pid answers on the active link; prefer it so a plugged-in USB
    // cable cannot make a 2.4 GHz session look wired.
    private static int ProductPriority(ushort productId) => BlackSharkWire.Find(productId)?.Priority ?? 3;

    private static string DescribeInterface(WindowsHidDiscovery.HidInterfaceDescriptor item) =>
        $"product='{item.ProductName}' pid_{item.ProductId:X4}:0x{item.UsagePage:X4}:0x{item.Usage:X4}:" +
        $"in{item.InputReportByteLength}/out{item.OutputReportByteLength}/{item.Access}";

    public async ValueTask DisposeAsync()
    {
        try { await _transport.DisposeAsync().ConfigureAwait(false); }
        finally { if (_speakerThx is IAsyncDisposable controller) await controller.DisposeAsync().ConfigureAwait(false); }
    }
}
