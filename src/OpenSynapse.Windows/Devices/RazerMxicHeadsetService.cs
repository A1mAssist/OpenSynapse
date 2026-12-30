using System.ComponentModel;
using OpenSynapse.Windows.Audio;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Audio controls for the 64-byte MXIC / class-0x18 channels and the protocol40
/// headset channel (1532:0593). These models use report id 2 instead of the
/// 91-byte protocol 25 feature reports. Airoha 0592/0593 expose battery and
/// charging; rzDevice40 adds class 0x18 EQ, microphone, sidetone and DND reads.
/// </summary>
public sealed partial class RazerMxicHeadsetService : IRazerHeadsetControlService
{
    private enum MxicDialect
    {
        Legacy,
        MabelT1,
        Class18,
        ValkyrieT3,
        Joliet,
        Protocol40,
    }

    private readonly IRazerMxicHeadsetTransport _transport;
    private readonly Action<string>? _diagnostic;
    private readonly MxicDialect _dialect;
    private readonly ushort _productId;
    private readonly IRazerSystemMicrophoneMute? _systemMicrophoneMute;
    private bool _remoteMode;

    public RazerMxicHeadsetService(ushort productId, string devicePath, Action<string>? diagnostic = null,
        string? containerId = null)
        : this(
            CreateTransport(productId, devicePath, diagnostic),
            productId,
            diagnostic,
            productId == 0x0555 ? new WindowsRazerSimpleServiceAudio(containerId, diagnostic) : null)
    {
    }

    private static IRazerMxicHeadsetTransport CreateTransport(
        ushort productId, string devicePath, Action<string>? diagnostic)
    {
        if (RazerProtocol40HeadsetProtocol.UsesFeatureReportChannel(productId))
        {
            return new RazerMxicHeadsetFeatureTransport(devicePath);
        }

        if (RazerMxicHeadsetProtocol.UsesValkyrieT3Commands(productId) ||
            RazerMxicHeadsetProtocol.UsesJolietCommands(productId))
        {
            return new RazerValkyrieT3Transport(devicePath,
                RazerMxicHeadsetProtocol.UsesJolietCommands(productId) ? RazerValkyrieT3Protocol.JolietMask : (byte)0);
        }

        return new RazerMxicHeadsetTransport(
            devicePath,
            RazerMxicHeadsetProtocol.ReportLength,
            useControlStatusReport:
                !RazerProtocol40HeadsetProtocol.IsSupported(productId) &&
                !RazerMxicHeadsetProtocol.UsesMabelT1(productId), diagnostic: diagnostic);
    }

    internal RazerMxicHeadsetService(
        IRazerMxicHeadsetTransport transport,
        ushort productId,
        Action<string>? diagnostic = null,
        IRazerSystemMicrophoneMute? systemMicrophoneMute = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _productId = productId;
        _systemMicrophoneMute = productId == 0x0555
            ? systemMicrophoneMute ?? new WindowsRazerSimpleServiceAudio(null, diagnostic)
            : null;
        _dialect = RazerProtocol40HeadsetProtocol.IsSupported(productId) ? MxicDialect.Protocol40
            : RazerMxicHeadsetProtocol.UsesMabelT1(productId) ? MxicDialect.MabelT1
            : RazerMxicHeadsetProtocol.UsesValkyrieT3Commands(productId) ? MxicDialect.ValkyrieT3
            : RazerMxicHeadsetProtocol.UsesJolietCommands(productId) ? MxicDialect.Joliet
            : RazerMxicHeadsetProtocol.UsesClass18Commands(productId) ? MxicDialect.Class18
            : MxicDialect.Legacy;
        _diagnostic = diagnostic;
    }

    public static bool IsSupported(ushort productId) =>
        RazerMxicHeadsetProtocol.IsSupported(productId) ||
        RazerProtocol40HeadsetProtocol.IsSupported(productId);

    private byte ReportId => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.ValkyrieReportId,
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.ValkyrieReportId,
        MxicDialect.MabelT1 => RazerMxicHeadsetProtocol.MabelT1ReportId,
        _ => RazerMxicHeadsetProtocol.ReportId,
    };

    // Mako X (05AD) rejects getEQSetting (0x81) with status 0x05; its writes
    // carry the preset and curve together instead of reading the old curve.
    private bool SupportsEqBandReadback =>
        _dialect != MxicDialect.Joliet || _productId != 0x05AD;

    private byte[] CreateEqPresetRead() => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.CreateGetEqPresetValkyrie(),
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.CreateGetEqPresetClass18(),
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.CreateGetEqPresetJoliet(),
        MxicDialect.Protocol40 => RazerProtocol40HeadsetProtocol.CreateGetEqPreset(),
        _ => RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetEqPreset, reportId: ReportId),
    };

    private byte[] EqPresetHeader => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.EqHeaderValkyrie,
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.EqPresetHeaderClass18,
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.EqPresetHeaderJoliet,
        MxicDialect.Protocol40 => [],
        _ => RazerMxicHeadsetProtocol.EqPresetHeader,
    };

    private byte ReadEqPreset(ReadOnlySpan<byte> value) => _dialect switch
    {
        MxicDialect.Protocol40 => RazerProtocol40HeadsetProtocol.ReadEqPreset(value),
        MxicDialect.Class18 or MxicDialect.ValkyrieT3 or MxicDialect.Joliet =>
            RazerMxicHeadsetProtocol.ReadEqPresetClass18(value),
        _ => RazerMxicHeadsetProtocol.ReadEqPreset(value),
    };

    private byte[] CreateEqBandsRead() => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.CreateGetEqBandsValkyrie(),
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.CreateGetEqBandsClass18(),
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.CreateGetEqBandsJoliet(),
        MxicDialect.Protocol40 => RazerProtocol40HeadsetProtocol.CreateGetEqBands(),
        _ => RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetEqBands, reportId: ReportId),
    };

    private byte[] EqBandsHeader => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.EqHeaderValkyrie,
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.EqBandsHeaderClass18,
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.EqBandsHeaderJoliet,
        MxicDialect.Protocol40 => [],
        _ => RazerMxicHeadsetProtocol.EqBandsHeader,
    };

    private byte[] CreateSetEqBands(byte[] bands) => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.CreateSetEqBandsValkyrie(bands),
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.CreateSetEqBandsClass18(bands),
        MxicDialect.Joliet => throw new NotSupportedException("Joliet bands need the selected preset."),
        _ => RazerMxicHeadsetProtocol.CreateSetEqBands(bands, ReportId),
    };

    // Each dialect requires its own command acknowledgement before readback.
    private byte[] SetEqBandsHeader => _dialect switch
    {
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.EqBandsHeaderClass18,
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.EqBandsHeaderJoliet,
        _ => RazerMxicHeadsetProtocol.SetEqBandsHeader,
    };

    private byte[] CreateMicMuteRead() => _dialect switch
    {
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.CreateGetMicMuteClass18(ReportId),
        MxicDialect.Protocol40 => RazerProtocol40HeadsetProtocol.CreateGetMicMute(),
        _ => RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetMicMute, reportId: ReportId),
    };

    private byte[] MicMuteHeader => _dialect switch
    {
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.MicMuteHeaderClass18,
        MxicDialect.Protocol40 => [],
        _ => RazerMxicHeadsetProtocol.MicMuteHeader,
    };

    private byte[] CreateSetMicMute(bool muted) => _dialect == MxicDialect.Class18
        ? RazerMxicHeadsetProtocol.CreateSetMicMuteClass18(muted, ReportId)
        : RazerMxicHeadsetProtocol.CreateSetMicMute(muted, ReportId);

    private byte[] SetMicMuteHeader => _dialect switch
    {
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.MicMuteHeaderClass18,
        MxicDialect.Protocol40 => [],
        _ => RazerMxicHeadsetProtocol.SetMicMuteHeader,
    };

    private byte[] CreateSetEqPreset(byte preset) => _dialect switch
    {
        MxicDialect.ValkyrieT3 => RazerMxicHeadsetProtocol.CreateSetEqPresetValkyrie(preset),
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.CreateSetEqPresetClass18(preset),
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.CreateSetEqPresetJoliet(preset),
        _ => RazerMxicHeadsetProtocol.CreateSetEqPreset(preset, ReportId),
    };

    private byte[] SetEqPresetHeader => _dialect switch
    {
        MxicDialect.Class18 => RazerMxicHeadsetProtocol.EqPresetHeaderClass18,
        MxicDialect.Joliet => RazerMxicHeadsetProtocol.EqPresetHeaderJoliet,
        _ => RazerMxicHeadsetProtocol.SetEqPresetHeader,
    };

    public async Task<RazerHeadsetAudioState> ReadStateAsync(
        CancellationToken cancellationToken = default)
    {
        if (_dialect == MxicDialect.Protocol40)
        {
            return await ReadProtocol40StateAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_dialect == MxicDialect.Joliet)
        {
            return await ReadJolietStateAsync(cancellationToken).ConfigureAwait(false);
        }

        var errors = new List<string>();
        var firmware = _dialect is MxicDialect.ValkyrieT3 or MxicDialect.Class18 ? (Ok: false, Value: (Version)null!) : await ProbeAsync(
            "firmware",
            RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetFirmware, reportId: ReportId),
            RazerMxicHeadsetProtocol.FirmwareHeader,
            RazerMxicHeadsetProtocol.ReadFirmware,
            errors,
            cancellationToken).ConfigureAwait(false);
        var battery = _dialect is MxicDialect.ValkyrieT3 or MxicDialect.Class18
            ? _productId == BarracudaV2XProductId
                ? await ProbeAsync(
                    "battery",
                    CreateValkyrieT3BatteryRead(),
                    RazerMxicWire.Prefix("battery"),
                    ReadValkyrieT3BatteryPercent,
                    errors,
                    cancellationToken).ConfigureAwait(false)
                : (Ok: false, Value: (byte)0)
            : await ProbeAsync(
                "battery",
                RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetBattery, reportId: ReportId),
                RazerMxicHeadsetProtocol.BatteryHeader,
                ReadBatteryWithLog,
                errors,
                cancellationToken).ConfigureAwait(false);
        var charging = _dialect is MxicDialect.ValkyrieT3 or MxicDialect.Class18 ? (Ok: false, Value: false) : await ProbeAsync(
            "charging",
            RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetCharging, reportId: ReportId),
            RazerMxicHeadsetProtocol.ChargingHeader,
            RazerMxicHeadsetProtocol.ReadChargingStatus,
            errors,
            cancellationToken).ConfigureAwait(false);
        var preset = await ProbeAsync(
            "EQ preset",
            CreateEqPresetRead(),
            EqPresetHeader,
            ReadEqPreset,
            errors,
            cancellationToken).ConfigureAwait(false);
        var bands = await ProbeAsync(
            "EQ bands",
            CreateEqBandsRead(),
            EqBandsHeader,
            RazerMxicHeadsetProtocol.ReadEqBands,
            errors,
            cancellationToken).ConfigureAwait(false);
        // The Valkyrie T3 chunk defines Get Mute State for its own source ids but no setter,
        // so the page leaves the toggle out instead of offering a write it cannot confirm.
        var micMute = (Ok: false, Value: false);
        if (_systemMicrophoneMute is not null)
        {
            try
            {
                micMute = (true, await _systemMicrophoneMute.ReadMuteAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"microphone mute: {exception.Message}");
                _diagnostic?.Invoke($"mxic read system microphone mute failed: {exception.Message}");
            }
        }
        else if (_dialect == MxicDialect.ValkyrieT3)
        {
            micMute = await ProbeAsync("microphone mute",
                RazerValkyrieT3Protocol.Create("mic-state", RazerMxicWire.Prefix("mic-live")), RazerMxicWire.Prefix("mic-live"),
                value => value.Length >= 1 ? value[0] != 0 : throw new InvalidDataException("Missing mute state."),
                errors, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            micMute = await ProbeAsync(
                "microphone mute",
                CreateMicMuteRead(),
                MicMuteHeader,
                RazerMxicHeadsetProtocol.ReadMicMute,
                errors,
                cancellationToken).ConfigureAwait(false);
        }
        var (sidetoneOk, sidetone, ancOk, ancState, ancLevel) =
            await ReadSidetoneAndAncAsync(errors, cancellationToken).ConfigureAwait(false);
        var dnd = await ReadAudioDndAsync(errors, cancellationToken).ConfigureAwait(false);

        return new RazerHeadsetAudioState(
            Firmware: firmware.Ok ? firmware.Value : null,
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
            Dnd = dnd,
            SidetonePercent = sidetoneOk ? (sidetone ? (byte)100 : (byte)0) : null,
            MicReturnSwitch = sidetoneOk ? sidetone : null,
        };
    }

    private async Task<RazerHeadsetAudioState> ReadJolietStateAsync(
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        var preset = await ProbeAsync(
            "EQ preset",
            CreateEqPresetRead(),
            EqPresetHeader,
            ReadEqPreset,
            errors,
            cancellationToken).ConfigureAwait(false);
        byte[]? bands = null;
        if (SupportsEqBandReadback)
        {
            var bandProbe = await ProbeAsync(
                "EQ bands",
                CreateEqBandsRead(),
                EqBandsHeader,
                RazerMxicHeadsetProtocol.ReadEqBands,
                errors,
                cancellationToken).ConfigureAwait(false);
            if (bandProbe.Ok) bands = bandProbe.Value;
        }
        var bass = await ProbeAsync(
            "bass",
            RazerMxicHeadsetProtocol.CreateGetBassJoliet(),
            RazerMxicHeadsetProtocol.JolietBassHeader,
            RazerMxicHeadsetProtocol.ReadBass,
            errors,
            cancellationToken).ConfigureAwait(false);

        return new RazerHeadsetAudioState(
            Firmware: null,
            BatteryPercent: null,
            Charging: null,
            EqPreset: preset.Ok ? preset.Value : null,
            EqBands: bands,
            Bass: bass.Ok ? bass.Value : null,
            MicMuted: null,
            MicVolume: null,
            AudioSource: null,
            NoiseSuppression: null,
            AncState: null,
            AncLevel: null,
            Errors: errors);
    }

    private Task SetEqPresetRawAsync(byte preset, CancellationToken cancellationToken = default) =>
        _dialect == MxicDialect.ValkyrieT3 && !OpenSynapse.Core.Devices.RazerHeadsetEqCatalog.IsT3Preset(_productId, preset)
            ? Task.FromException(new ArgumentOutOfRangeException(nameof(preset), "Unsupported preset for this headset."))
            :
        _dialect == MxicDialect.Protocol40
            ? Task.FromException(new InvalidOperationException(
                "The protocol40 headset bundle does not expose an EQ preset command."))
            : WriteAsync(
            CreateEqPresetRead(),
            EqPresetHeader,
            ReadEqPreset,
            preset,
            CreateSetEqPreset,
            SetEqPresetHeader,
            value => value == preset,
            "EQ preset",
            cancellationToken);

    private async Task SetEqPresetCoreAsync(byte preset, CancellationToken cancellationToken = default)
    {
        if (_productId != 0x0555)
        {
            await SetEqPresetRawAsync(preset, cancellationToken).ConfigureAwait(false);
            return;
        }
        var group = OpenSynapse.Core.Devices.RazerHeadsetEqCatalog.Group(preset);
        var previousGroup = RazerMxicHeadsetProtocol.ReadEqPreset(await QueryReportAsync(
            RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetEqGroup),
            RazerMxicHeadsetProtocol.EqGroupHeader, "EQ group", cancellationToken).ConfigureAwait(false));
        if (group == previousGroup)
        {
            await SetEqPresetRawAsync(preset, cancellationToken).ConfigureAwait(false);
            return;
        }
        var previousPreset = ReadEqPreset(await QueryReportAsync(
            CreateEqPresetRead(), EqPresetHeader, "snapshot EQ preset", cancellationToken).ConfigureAwait(false));
        try
        {
            await SetEqGroupAsync(group, cancellationToken).ConfigureAwait(false);
            await SetEqPresetRawAsync(preset, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception original)
        {
            var groupError = await RestoreEqFieldAsync(
                () => SetEqGroupAsync(previousGroup, CancellationToken.None), "group").ConfigureAwait(false);
            var presetError = await RestoreEqFieldAsync(
                () => SetEqPresetRawAsync(previousPreset, CancellationToken.None), "preset").ConfigureAwait(false);
            if (groupError is not null || presetError is not null)
                throw new InvalidOperationException($"EQ selection failed: {original.Message}. Restore failed: {groupError} {presetError}", original);
            throw;
        }
    }

    private Task SetEqGroupAsync(byte group, CancellationToken token) => WriteAsync(
        RazerMxicHeadsetProtocol.CreateRequest(RazerMxicHeadsetProtocol.GetEqGroup),
        RazerMxicHeadsetProtocol.EqGroupHeader, RazerMxicHeadsetProtocol.ReadEqPreset,
        group, RazerMxicHeadsetProtocol.CreateSetEqGroup, RazerMxicHeadsetProtocol.SetEqGroupHeader,
        actual => actual == group, "EQ group", token);

    private async Task SetEqBandsCoreAsync(
        IReadOnlyList<byte> bands,
        CancellationToken cancellationToken = default)
    {
        if (_dialect == MxicDialect.Protocol40)
        {
            throw new InvalidOperationException(
                "The protocol40 headset bundle does not expose an EQ band command.");
        }

        ArgumentNullException.ThrowIfNull(bands);
        var requested = bands.ToArray();
        ValidateEqBands(requested);

        if (_dialect == MxicDialect.Joliet)
        {
            var preset = ReadEqPreset(await QueryReportAsync(
                CreateEqPresetRead(), EqPresetHeader, "read EQ preset", cancellationToken).ConfigureAwait(false));
            // setEQSetting already carries the preset and the new curve. Reading
            // the curve back here can return the previous values and make the
            // restore path undo a write the device accepted.
            await WriteReportAsync(
                RazerMxicHeadsetProtocol.CreateSetEqBandsJoliet(preset, requested),
                SetEqBandsHeader,
                "EQ bands",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        await WriteAsync(
            CreateEqBandsRead(),
            EqBandsHeader,
            RazerMxicHeadsetProtocol.ReadEqBands,
            requested,
            CreateSetEqBands,
            SetEqBandsHeader,
            actual => actual.SequenceEqual(requested),
            "EQ bands",
            cancellationToken).ConfigureAwait(false);
    }

    public Task SetBassAsync(byte level, CancellationToken cancellationToken = default)
    {
        if (_dialect != MxicDialect.Joliet)
        {
            return Task.FromException(new NotSupportedException(
                "This audio dialect does not expose a hardware bass level."));
        }

        return WriteAsync(
            RazerMxicHeadsetProtocol.CreateGetBassJoliet(),
            RazerMxicHeadsetProtocol.JolietBassHeader,
            RazerMxicHeadsetProtocol.ReadBass,
            level,
            RazerMxicHeadsetProtocol.CreateSetBassJoliet,
            [],
            value => value == level,
            "bass",
            cancellationToken);
    }

    public Task SetMicMuteAsync(bool muted, CancellationToken cancellationToken = default) =>
        _systemMicrophoneMute is not null
            ? _systemMicrophoneMute.SetMuteAsync(muted, cancellationToken)
            : _dialect switch
        {
            MxicDialect.Protocol40 => Task.FromException(new InvalidOperationException(
                "The protocol40 headset bundle does not expose a microphone mute command.")),
            MxicDialect.ValkyrieT3 => Task.FromException(new InvalidOperationException(
                "The Valkyrie T3 bundle exposes Get Mute State but no microphone mute setter.")),
            _ => WriteAsync(
                CreateMicMuteRead(),
                MicMuteHeader,
                RazerMxicHeadsetProtocol.ReadMicMute,
                muted,
                CreateSetMicMute,
                SetMicMuteHeader,
                value => value == muted,
                "microphone mute",
                cancellationToken),
        };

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
        var previous = parse(await QueryReportAsync(
            readRequest, readHeader, $"read {label}", cancellationToken).ConfigureAwait(false));
        if (matches(previous))
        {
            return;
        }

        try
        {
            await WriteReportAsync(
                writeRequest(value), writeHeader, $"set {label}", cancellationToken).ConfigureAwait(false);
            var response = await QueryReportAsync(
                readRequest, readHeader, $"read back {label}", cancellationToken).ConfigureAwait(false);
            var actual = parse(response);
            if (!matches(actual))
            {
                var message = $"{label} readback did not match the requested value.";
                if (label == "EQ preset")
                {
                    _diagnostic?.Invoke($"mxic {message} PID=0x{_productId:X4}, dialect={_dialect}," +
                        $" requested=0x{value:X2}, previous=0x{previous:X2}, actual=0x{actual:X2}," +
                        $" payload={Convert.ToHexString(response)}.");
                }
                throw new InvalidOperationException(message);
            }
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
        CancellationToken cancellationToken)
    {
        try
        {
            return (true, parse(await QueryReportAsync(
                request, expectedHeader, $"read {label}", cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            errors.Add($"{label}: {exception.Message}");
            _diagnostic?.Invoke($"mxic read {label} failed: {exception.Message}");
            return (false, default!);
        }
    }

    private async Task TryRestoreAsync(byte[] request, byte[] expectedHeader, string label)
    {
        try
        {
            await WriteReportAsync(request, expectedHeader, label, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception) || exception is TimeoutException or OperationCanceledException)
        {
            _diagnostic?.Invoke($"mxic {label} failed: {exception.Message}");
        }
    }

    private async Task WriteReportAsync(
        byte[] report,
        byte[] expectedHeader,
        string label,
        CancellationToken cancellationToken)
    {
        await QueryReportAsync(report, expectedHeader, label, cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]> QueryReportAsync(
        byte[] report,
        byte[] expectedHeader,
        string label,
        CancellationToken cancellationToken)
    {
        await EnsureRemoteModeAsync(cancellationToken).ConfigureAwait(false);
        var commandOffset = RazerMxicWire.CommandOffset(report[0]);
        _diagnostic?.Invoke(
            _dialect is MxicDialect.Protocol40 or MxicDialect.Class18
                ? $"protocol40 {label}: size=0x{report[6]:X2} class=0x{report[7]:X2} id=0x{report[8]:X2}"
                : report[0] == RazerMxicHeadsetProtocol.ValkyrieReportId
                    ? $"mxic {label}: reportId={report[0]} length={report.Length} " +
                        $"class=0x{report[7]:X2} command=0x{report[8]:X2}"
                    : $"mxic {label}: reportId={report[0]} length={report.Length} " +
                        $"command=0x{report[commandOffset]:X2} 0x{report[commandOffset + 1]:X2} 0x{report[commandOffset + 2]:X2}");
        var value = await _transport.QueryAsync(report, expectedHeader, cancellationToken)
            .ConfigureAwait(false);
        return value ?? throw new InvalidOperationException(
            $"MXIC {label} returned no matching response.");
    }

    private async Task EnsureRemoteModeAsync(CancellationToken cancellationToken)
    {
        // MabelT1 overrides init/sendCommand and does not enter the base remote-mode path.
        if (_remoteMode || _dialect is MxicDialect.MabelT1 or MxicDialect.Protocol40 or MxicDialect.Class18 or MxicDialect.ValkyrieT3 or MxicDialect.Joliet)
        {
            return;
        }

        var request = RazerMxicHeadsetProtocol.CreateRemoteMode(true, ReportId);
        // AudioMxicDevice sends the remote-mode command up to three times and only
        // continues when the input report's first payload byte is STATUS_OK (0x4F).
        byte? lastStatus = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            lastStatus = await _transport
                .SendAndReadStatusAsync(request, cancellationToken)
                .ConfigureAwait(false);
            // AudioMxicDevice treats an empty getInputReport result as a missing status
            // report, not a failure. The firmware still executes setRemoteMode above.
            if (lastStatus is null || lastStatus == RazerMxicHeadsetProtocol.StatusOk)
            {
                _remoteMode = true;
                return;
            }

            await Task.Delay(10 * (attempt + 1), cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException(lastStatus is { } status
            ? $"MXIC remote mode was not acknowledged after 3 attempts (status 0x{status:X2})."
            : "MXIC remote mode was not acknowledged after 3 attempts.");
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException;

    public async ValueTask DisposeAsync()
    {
        await _transport.DisposeAsync().ConfigureAwait(false);
    }
}
