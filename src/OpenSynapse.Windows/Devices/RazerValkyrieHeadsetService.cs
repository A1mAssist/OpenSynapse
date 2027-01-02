using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Audio controls for the AudioValkyrie / AudioBillie 64-byte report-id-2 channel.
/// The bundle profiles share the fixed 0x60 transaction. The wired Billie/Valkyrie
/// profiles leave the direction byte zero; the Odessa T2 dongle sets 0x80.
/// </summary>
public sealed partial class RazerValkyrieHeadsetService : IAsyncDisposable
{
    internal enum HeadsetProfile
    {
        Valkyrie,
        BillieT1Wired,
        BillieT2,
        OdessaT2Wireless,
    }

    private readonly IRazerHeadsetHidTransport _transport;
    private readonly HeadsetEndpointBackoff? _backoff;
    private readonly Action<string>? _diagnostic;
    private readonly HeadsetProfile _profile;
    private readonly ushort _productId;
    private readonly byte _direction;
    private readonly bool _eqBandsWithProfile;
    private readonly bool _usesRollingTransaction;
    private int _transactionCounter;
    // Odessa firmware (0565/056E) applies a 5 dB attenuation and a -9 dB floor
    // to the curve before exposing it through getCustomerEQBand. Compensate
    // writes so the device readback matches the curve shown to the user.
    private const int OdessaEqWriteCompensationDb = 5;
    private const int OdessaEqMinimumDb = -9;
    private const int OdessaEqMaximumDb = 6;

    public RazerValkyrieHeadsetService(
        ushort productId,
        string devicePath,
        Action<string>? diagnostic = null)
        : this(new RazerHeadsetHidTransport(devicePath, diagnostic), productId, diagnostic,
            HeadsetEndpointBackoff.Shared(devicePath))
    {
        // Separate from the transport's per-command gate: an EQ edit spans several commands.
        _eqGate = RazerFeatureTransport.EndpointGate($"AudioValkyrie EQ:{devicePath}");
        if (SupportsOledImageContent)
        {
            _oledDevicePath = devicePath;
            _oledUploadGate = OledFlashLease.For(devicePath);
        }
    }

    internal RazerValkyrieHeadsetService(
        IRazerHeadsetHidTransport transport,
        ushort productId,
        Action<string>? diagnostic = null,
        HeadsetEndpointBackoff? backoff = null)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _backoff = backoff;
        _transport = backoff is null
            ? transport
            : new HeadsetHealthTrackingTransport(transport, backoff, diagnostic);
        _profile = GetProfile(productId);
        _productId = productId;
        // Dongle-forwarded commands set byte 9; wired cables leave it zero.
        _direction = productId is
            BlackSharkV3ProProtocol.HyperSpeedWirelessProductId or
            0x0568 or 0x056C or 0x0574 or 0x0588 or 0x057A or 0x0A55 or 0x0A58 or 0x101E
            ? RazerValkyrieHeadsetProtocol.Forward
            : (byte)0x00;
        _eqBandsWithProfile = UsesProfilePrefixedEqBands(productId);
        _usesRollingTransaction = _profile == HeadsetProfile.OdessaT2Wireless;
        _diagnostic = diagnostic;
    }

    public static bool IsSupported(ushort productId) => productId is
        0x0579 or 0x057A or 0x0A4E or 0x0A51 or 0x0A55 or 0x0A58 or 0x101E or 0x101F or
        0x0567 or 0x0568 or 0x056B or 0x056C or 0x0574 or 0x0587 or 0x0588 or
        BlackSharkV3ProProtocol.HyperSpeedWirelessProductId or
        BlackSharkV3ProProtocol.HyperSpeedUsbProductId;

    internal const string TemporarilyUnavailableError = "AudioValkyrie headset is temporarily unavailable.";

    internal static bool IsReadBackedOff(string devicePath) =>
        HeadsetEndpointBackoff.Shared(devicePath).IsCoolingDown;

    internal static RazerHeadsetAudioState CreateUnavailableState() =>
        new(null, null, null, null, null, null, null, null, null, null, null, null,
            [TemporarilyUnavailableError]);

    // Only a dongle answers the radio-link query; hiding a wired headset because it
    // ignored an unsupported command would remove a working device.
    public static bool SupportsWirelessConnectionStatus(ushort productId) => productId is
        BlackSharkV3ProProtocol.HyperSpeedWirelessProductId or
        0x0568 or 0x056C or 0x0588 or 0x057A or 0x0A55 or 0x0A58 or 0x101E;

    private static HeadsetProfile GetProfile(ushort productId) => productId switch
    {
        0x0567 => HeadsetProfile.BillieT1Wired,
        0x0568 => HeadsetProfile.BillieT1Wired,
        0x056B => HeadsetProfile.BillieT2,
        0x056C => HeadsetProfile.BillieT2,
        0x0587 => HeadsetProfile.BillieT2,
        0x0588 => HeadsetProfile.BillieT2,
        // AudioMabelT3C (Barracuda X Chroma) extends AudioBillieT2 without
        // overriding an audio command: same report id 2, 64-byte frame,
        // transaction 0x60 and zero direction byte.
        0x0574 => HeadsetProfile.BillieT2,
        BlackSharkV3ProProtocol.HyperSpeedWirelessProductId or
            BlackSharkV3ProProtocol.HyperSpeedUsbProductId => HeadsetProfile.OdessaT2Wireless,
        0x0579 or 0x057A or 0x0A4E or 0x0A51 or 0x0A55 or 0x0A58 or 0x101E or 0x101F =>
            HeadsetProfile.Valkyrie,
        _ => throw new NotSupportedException(
            $"AudioValkyrie is not supported on product 0x{productId:X4}."),
    };

    // Billie/Odessa use inherited get/setCustomerEQBand for their active bank;
    // Valkyrie's get/setSpeakerEQBandByPosition uses a separate selector byte.
    private static bool UsesProfilePrefixedEqBands(ushort productId) =>
        IsSupported(productId) && !OpenSynapse.Core.Devices.RazerHeadsetEqCatalog.UsesSignedBands(productId);

    public async Task<RazerHeadsetAudioState> ReadStateAsync(
        CancellationToken cancellationToken = default,
        bool forceRetry = false)
    {
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!forceRetry && _backoff?.IsCoolingDown == true)
                return CreateUnavailableState();
            return await ReadStateCoreAsync(cancellationToken, bypassBackoff: forceRetry).ConfigureAwait(false);
        }
        finally { _eqGate.Release(); }
    }

    private async Task<RazerHeadsetAudioState> ReadStateCoreAsync(
        CancellationToken cancellationToken,
        bool bypassBackoff)
    {
        var errors = new List<string>();
        var battery = await ProbeAsync(
            "battery",
            RazerValkyrieHeadsetProtocol.CreateGetBattery(),
            RazerValkyrieHeadsetProtocol.BatteryHeader,
            RazerValkyrieHeadsetProtocol.ReadBatteryPercent,
            errors,
            cancellationToken,
            bypassBackoff).ConfigureAwait(false);
        var charging = await ProbeAsync(
            "charging",
            RazerValkyrieHeadsetProtocol.CreateGetCharging(),
            RazerValkyrieHeadsetProtocol.ChargingHeader,
            RazerValkyrieHeadsetProtocol.ReadChargingStatus,
            errors,
            cancellationToken,
            bypassBackoff).ConfigureAwait(false);
        var slotEq = await ProbeSlotEqAsync(errors, cancellationToken, bypassBackoff).ConfigureAwait(false);
        var preset = UsesEqSlots ? (Ok: slotEq?.Preset is not null, Value: slotEq?.Preset ?? (byte)0) : await ProbeAsync(
            "EQ preset",
            RazerValkyrieHeadsetProtocol.CreateGetEqPreset(),
            RazerValkyrieHeadsetProtocol.EqPresetHeader,
            RazerValkyrieHeadsetProtocol.ReadEqPreset,
            errors,
            cancellationToken,
            bypassBackoff).ConfigureAwait(false);
        var bands = UsesEqSlots ? (Ok: slotEq?.Bands is not null, Value: slotEq?.Bands) : await ProbeAsync(
            "EQ bands",
            RazerValkyrieHeadsetProtocol.CreateGetEqBands(_eqBandsWithProfile),
            _eqBandsWithProfile
                ? RazerValkyrieHeadsetProtocol.EqBandsWithProfileHeader
                : RazerValkyrieHeadsetProtocol.EqBandsBareHeader,
            value => RazerValkyrieHeadsetProtocol.ReadEqBands(value, _eqBandsWithProfile),
            errors,
            cancellationToken,
            bypassBackoff).ConfigureAwait(false);
        var micBands = await ProbeAsync(
            "microphone EQ bands",
            RazerValkyrieHeadsetProtocol.CreateGetMicBands(),
            RazerValkyrieHeadsetProtocol.MicBandsHeader,
            RazerValkyrieHeadsetProtocol.ReadMicBands,
            errors,
            cancellationToken,
            bypassBackoff).ConfigureAwait(false);
        var micMute = await ProbeAsync(
            "microphone mute",
            RazerValkyrieHeadsetProtocol.CreateGetMicMute(),
            RazerValkyrieHeadsetProtocol.MicMuteHeader,
            RazerValkyrieHeadsetProtocol.ReadMicMute,
            errors,
            cancellationToken,
            bypassBackoff).ConfigureAwait(false);
        var (sidetoneOk, sidetone, ancOk, ancState, ancLevel) =
            await ReadSidetoneAndAncAsync(errors, cancellationToken, bypassBackoff).ConfigureAwait(false);
        RazerHapticsControlState? haptics = null;
        if (SupportsBillieHaptics && (bypassBackoff || _backoff?.IsCoolingDown != true))
        {
            try
            {
                haptics = await ReadHapticsAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"haptics: {exception.Message}");
            }
        }

        return new RazerHeadsetAudioState(
            Firmware: null,
            BatteryPercent: battery.Ok ? battery.Value : null,
            Charging: charging.Ok ? charging.Value : null,
            EqPreset: preset.Ok ? preset.Value : null,
            EqBands: bands.Ok ? bands.Value : null,
            Bass: null,
            MicMuted: micMute.Ok ? micMute.Value : null,
            MicVolume: null,
            AudioSource: null,
            NoiseSuppression: null,
            AncState: ancOk ? ancState : null,
            AncLevel: ancOk ? ancLevel : null,
            Errors: errors)
        {
            EqSlots = slotEq?.Slots,
            MicBands = micBands.Ok ? micBands.Value : null,
            MicReturnSwitch = sidetoneOk ? sidetone : null,
            Haptics = haptics,
        };
    }

    internal async Task<byte?> TryReadEditionAsync(CancellationToken cancellationToken)
    {
        if (!RazerProductEditions.HasEditions(_productId)) return null;
        if (_backoff?.IsCoolingDown == true) return null;
        await _eqGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Synapse's getEditionID targets the dongle itself even on a forwarded audio link.
            var data = await QueryAsync(RazerValkyrieHeadsetProtocol.CreateGetEdition(),
                RazerValkyrieHeadsetProtocol.EditionHeader, "edition", cancellationToken, localCommand: true)
                .ConfigureAwait(false);
            return RazerValkyrieHeadsetProtocol.ReadEdition(data);
        }
        catch (Exception ex) when (IsExpected(ex) || ex is TimeoutException)
        {
            _diagnostic?.Invoke($"{_profile} optional edition unavailable: {ex.Message}");
            return null;
        }
        finally { _eqGate.Release(); }
    }

    public async Task<bool?> TryReadWirelessConnectionAsync(
        CancellationToken cancellationToken = default)
    {
        if (!SupportsWirelessConnectionStatus(_productId))
        {
            return null;
        }
        if (_backoff?.IsCoolingDown == true) return null;

        try
        {
            var value = await QueryAsync(
                RazerValkyrieHeadsetProtocol.CreateGetWirelessConnectionStatus(),
                RazerValkyrieHeadsetProtocol.WirelessConnectionStatusHeader,
                "read wireless connection",
                cancellationToken).ConfigureAwait(false);
            return RazerValkyrieHeadsetProtocol.ReadWirelessConnectionStatus(value);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"{_profile} wireless status failed: {exception.Message}");
            return null;
        }
    }

    /// <summary>Reads only the battery level for the tray poll.</summary>
    public async Task<int?> TryReadBatteryPercentAsync(CancellationToken cancellationToken = default)
    {
        if (_backoff?.IsCoolingDown == true) return null;
        var errors = new List<string>();
        var battery = await ProbeAsync(
            "battery",
            RazerValkyrieHeadsetProtocol.CreateGetBattery(),
            RazerValkyrieHeadsetProtocol.BatteryHeader,
            RazerValkyrieHeadsetProtocol.ReadBatteryPercent,
            errors,
            cancellationToken).ConfigureAwait(false);
        if (!battery.Ok)
        {
            _diagnostic?.Invoke($"{_profile} battery read failed: {errors[0]}");
            return null;
        }

        return battery.Value;
    }

    // Sidetone and ANC are exposed by the eight AudioValkyrie bundles; Billie,
    // T3, MXIC and dedicated BlackShark profiles never see these commands.
    private async Task<(bool SidetoneOk, bool Sidetone, bool AncOk, RazerAncState AncState, byte AncLevel)>
        ReadSidetoneAndAncAsync(List<string> errors, CancellationToken cancellationToken, bool bypassBackoff)
    {
        var sidetone = RazerValkyrieHeadsetProtocol.SupportsSidetone.Contains(_productId)
            ? await ProbeAsync(
                "sidetone",
                RazerValkyrieHeadsetProtocol.CreateGetSidetone(),
                RazerValkyrieHeadsetProtocol.SidetoneHeader,
                RazerValkyrieHeadsetProtocol.ReadSidetone,
                errors,
                cancellationToken,
                bypassBackoff).ConfigureAwait(false)
            : (Ok: false, Value: false);
        var anc = RazerValkyrieHeadsetProtocol.SupportsAnc.Contains(_productId)
            ? await ProbeAsync(
                "ANC",
                RazerValkyrieHeadsetProtocol.CreateGetAnc(),
                RazerValkyrieHeadsetProtocol.AncHeader,
                RazerValkyrieHeadsetProtocol.ReadAnc,
                errors,
                cancellationToken,
                bypassBackoff).ConfigureAwait(false)
            : (Ok: false, Value: (State: RazerAncState.Off, Level: (byte)0));
        return (sidetone.Ok, sidetone.Value, anc.Ok, anc.Value.State, anc.Value.Level);
    }

    public Task SetMicMuteAsync(bool muted, CancellationToken cancellationToken = default) =>
        WriteAsync(
            RazerValkyrieHeadsetProtocol.CreateGetMicMute(),
            RazerValkyrieHeadsetProtocol.MicMuteHeader,
            RazerValkyrieHeadsetProtocol.ReadMicMute,
            muted,
            RazerValkyrieHeadsetProtocol.CreateSetMicMute,
            RazerValkyrieHeadsetProtocol.SetMicMuteHeader,
            value => value == muted,
            "microphone mute",
            cancellationToken);

    public Task SetSidetoneAsync(bool enabled, CancellationToken cancellationToken = default) =>
        RazerValkyrieHeadsetProtocol.SupportsSidetone.Contains(_productId)
            ? WriteAsync(
                RazerValkyrieHeadsetProtocol.CreateGetSidetone(),
                RazerValkyrieHeadsetProtocol.SidetoneHeader,
                RazerValkyrieHeadsetProtocol.ReadSidetone,
                enabled,
                RazerValkyrieHeadsetProtocol.CreateSetSidetone,
                RazerValkyrieHeadsetProtocol.SetSidetoneHeader,
                value => value == enabled,
                "sidetone",
                cancellationToken)
            : Task.FromException(new NotSupportedException(
                $"Device {_productId:X4} does not expose the AudioValkyrie sidetone command."));

    public Task SetAncAsync(
        RazerAncState state,
        byte level,
        CancellationToken cancellationToken = default)
    {
        if (!RazerValkyrieHeadsetProtocol.SupportsAnc.Contains(_productId))
        {
            return Task.FromException(new NotSupportedException(
                $"Device {_productId:X4} does not expose the AudioValkyrie ANC command."));
        }
        if (!Enum.IsDefined(state))
        {
            return Task.FromException(new ArgumentOutOfRangeException(nameof(state)));
        }

        var requested = (State: state, Level: state switch
        {
            RazerAncState.Off => (byte)0,
            RazerAncState.Ambient => (byte)80,
            _ => (byte)Math.Clamp((int)level, 1, 10),
        });
        return WriteAsync(
            RazerValkyrieHeadsetProtocol.CreateGetAnc(),
            RazerValkyrieHeadsetProtocol.AncHeader,
            RazerValkyrieHeadsetProtocol.ReadAnc,
            requested,
            value => RazerValkyrieHeadsetProtocol.CreateSetAnc(value.State, value.Level),
            RazerValkyrieHeadsetProtocol.SetAncHeader,
            value => value == requested,
            "ANC",
            cancellationToken);
    }

    private async Task SetEqBandsCoreAsync(
        IReadOnlyList<byte> bands,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count != RazerValkyrieHeadsetProtocol.TenBandCount)
        {
            throw new ArgumentException("Equalizer data must contain 10 bands.", nameof(bands));
        }
        if (UsesEqSlots)
        {
            var state = await ReadSlotEqualizerAsync(false, cancellationToken).ConfigureAwait(false);
            await EditSlotEqAsync(state.Preset!.Value, bands.ToArray(), cancellationToken).ConfigureAwait(false);
            return;
        }

        var requested = NormalizeEqBands(bands);
        await WriteAsync(
            RazerValkyrieHeadsetProtocol.CreateGetEqBands(_eqBandsWithProfile),
            _eqBandsWithProfile
                ? RazerValkyrieHeadsetProtocol.EqBandsWithProfileHeader
                : RazerValkyrieHeadsetProtocol.EqBandsBareHeader,
            value => RazerValkyrieHeadsetProtocol.ReadEqBands(value, _eqBandsWithProfile),
            requested,
            CreateEqBandsWriteRequest,
            RazerValkyrieHeadsetProtocol.SetEqBandsHeader,
            actual => actual.SequenceEqual(requested),
            "EQ bands",
            cancellationToken).ConfigureAwait(false);
    }

    private byte[] NormalizeEqBands(IReadOnlyList<byte> bands)
    {
        if (_profile != HeadsetProfile.OdessaT2Wireless)
        {
            return bands.ToArray();
        }

        var normalized = new byte[bands.Count];
        for (var index = 0; index < bands.Count; index++)
        {
            var level = (int)unchecked((sbyte)bands[index]);
            normalized[index] = unchecked((byte)(sbyte)Math.Clamp(
                level, OdessaEqMinimumDb, OdessaEqMaximumDb));
        }

        return normalized;
    }

    private byte[] CreateEqBandsWriteRequest(byte[] bands)
    {
        if (_profile != HeadsetProfile.OdessaT2Wireless)
        {
            return RazerValkyrieHeadsetProtocol.CreateSetEqBands(bands, _eqBandsWithProfile);
        }

        var encoded = new byte[bands.Length];
        for (var index = 0; index < bands.Length; index++)
        {
            var level = Math.Clamp(
                (int)unchecked((sbyte)bands[index]),
                OdessaEqMinimumDb,
                OdessaEqMaximumDb);
            encoded[index] = unchecked((byte)(sbyte)(level + OdessaEqWriteCompensationDb));
        }

        return RazerValkyrieHeadsetProtocol.CreateSetEqBands(encoded, _eqBandsWithProfile);
    }

    public async Task SetMicBandsAsync(
        IReadOnlyList<byte> bands,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bands);
        if (bands.Count != RazerValkyrieHeadsetProtocol.TenBandCount)
        {
            throw new ArgumentException("Microphone equalizer data must contain 10 bands.", nameof(bands));
        }

        var requested = bands.ToArray();
        await WriteAsync(
            RazerValkyrieHeadsetProtocol.CreateGetMicBands(),
            RazerValkyrieHeadsetProtocol.MicBandsHeader,
            RazerValkyrieHeadsetProtocol.ReadMicBands,
            requested,
            bands => RazerValkyrieHeadsetProtocol.CreateSetMicBands(bands),
            RazerValkyrieHeadsetProtocol.SetMicBandsHeader,
            actual => actual.SequenceEqual(requested),
            "microphone EQ bands",
            cancellationToken).ConfigureAwait(false);
    }

    private async Task WriteAsync<T>(
        byte[] readRequest,
        byte[] readHeader,
        Func<ReadOnlySpan<byte>, T> parse,
        T value,
        Func<T, byte[]> writeRequest,
        byte[] writeHeader,
        Func<T, bool> matches,
        string label,
        CancellationToken cancellationToken)
    {
        var previous = parse(await QueryAsync(
            readRequest, readHeader, $"read {label}", cancellationToken).ConfigureAwait(false));
        if (matches(previous))
        {
            return;
        }

        try
        {
            await QueryAsync(
                writeRequest(value), writeHeader, $"set {label}", cancellationToken).ConfigureAwait(false);
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var actual = parse(await QueryAsync(
                        readRequest, readHeader, $"read back {label}", cancellationToken).ConfigureAwait(false));
                    if (label == "EQ bands" && value is byte[] requestedBands && actual is byte[] actualBands)
                    {
                        _diagnostic?.Invoke(
                            $"{_profile} EQ bands readback {attempt + 1}/3: requested=[{string.Join(", ", requestedBands)}] actual=[{string.Join(", ", actualBands)}]");
                    }
                    if (matches(actual)) return;
                }
                catch (IOException exception) when (_usesRollingTransaction && attempt < 2)
                {
                    _diagnostic?.Invoke($"{_profile} {label} readback {attempt + 1}/3 settling: {exception.Message}");
                }
                if (attempt < 2) await Task.Delay(120, cancellationToken).ConfigureAwait(false);
            }
            throw new InvalidOperationException($"{label} readback did not match the requested value.");
        }
        catch
        {
            await TryRestoreAsync(writeRequest(previous), writeHeader, $"restore {label}")
                .ConfigureAwait(false);
            throw;
        }
    }

    private async Task<(bool Ok, T Value)> ProbeAsync<T>(
        string label,
        byte[] request,
        byte[] expectedHeader,
        Func<ReadOnlySpan<byte>, T> parse,
        List<string> errors,
        CancellationToken cancellationToken,
        bool bypassBackoff = false)
    {
        if (!bypassBackoff && _backoff?.IsCoolingDown == true) return (false, default!);
        try
        {
            return (true, parse(await QueryAsync(
                request, expectedHeader, $"read {label}", cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            return (false, default!);
        }
    }

    private async Task TryRestoreAsync(byte[] request, byte[] expectedHeader, string label)
    {
        try
        {
            await QueryAsync(request, expectedHeader, label, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"{_profile} {label} failed: {exception.Message}");
        }
    }

    private async Task<byte[]> QueryAsync(
        byte[] report,
        byte[] expectedHeader,
        string label,
        CancellationToken cancellationToken,
        bool localCommand = false)
    {
        // AudioOdessaT2Wireless advances 1..31 on top of 0x60; every other profile
        // keeps the bundle's fixed 0x60 transaction.
        var transactionId = RazerValkyrieHeadsetProtocol.TransactionId;
        if (_usesRollingTransaction)
        {
            transactionId += (byte)(_transactionCounter + 1);
            _transactionCounter = (_transactionCounter + 1) % RazerValkyrieHeadsetProtocol.RollingMax;
        }
        if (_usesRollingTransaction || _direction != 0)
            RazerValkyrieHeadsetProtocol.Address(report, transactionId, localCommand ? (byte)0 : _direction);

        var offset = RazerValkyrieHeadsetProtocol.CommandOffset;
        _diagnostic?.Invoke(
            $"{_profile} {label}: command=0x{report[offset]:X2} 0x{report[offset + 1]:X2} 0x{report[offset + 2]:X2}");
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var response = await _transport.QueryAsync(
                report,
                candidate => RazerValkyrieHeadsetProtocol.TryReadResponse(
                    candidate, expectedHeader, transactionId, out _, out _),
                cancellationToken).ConfigureAwait(false);
            if (response is null)
            {
                throw new IOException($"AudioValkyrie {label} returned no matching response.");
            }

            if (!RazerValkyrieHeadsetProtocol.TryReadResponse(
                response, expectedHeader, transactionId, out var status, out var data))
            {
                throw new InvalidDataException(
                    $"AudioValkyrie {label} response did not match the request.");
            }

            if (RazerValkyrieHeadsetProtocol.IsSuccess(status))
            {
                return data;
            }

            if (RazerValkyrieHeadsetProtocol.IsResend(status))
            {
                continue;
            }

            if (status == RazerValkyrieHeadsetProtocol.Unsupported)
            {
                throw new NotSupportedException(
                    $"AudioValkyrie {label} is not supported by this device (status {status}).");
            }

            throw new InvalidDataException(
                $"AudioValkyrie {label} failed with status {status}.");
        }

        throw new InvalidOperationException(
            $"AudioValkyrie {label} requested a resend three times.");
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException;

    public async ValueTask DisposeAsync()
    {
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
