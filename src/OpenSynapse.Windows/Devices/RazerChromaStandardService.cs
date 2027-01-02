using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerChromaDeviceConnection(
    string DevicePath,
    ushort ProductId,
    string Name,
    DeviceCategory Category,
    RazerChromaChannel Channel = RazerChromaChannel.Standard,
    string? InstanceId = null)
{
    // Keep stored direct-USB studio targets stable. Forwarded children need an
    // output key distinct from the receiver and from other children on its path.
    public string OutputId =>
        DeviceIdParser.TryParse(DevicePath, out var vendorId, out var endpointProductId) &&
        vendorId == 0x1532 && endpointProductId != ProductId
            ? $"{DevicePath}#linked-{ProductId:X4}"
            : DevicePath;

    public bool IsForDevice(RazerHidDeviceConnection device)
    {
        // A model's wired and wireless identities can coexist, as can two mice
        // of the same model. Neither the canonical PID nor the PID alone identifies
        // the physical endpoint that owns these controls.
        if (ProductId != device.Definition.ProductId) return false;
        if (!string.IsNullOrWhiteSpace(InstanceId))
            return StringComparer.OrdinalIgnoreCase.Equals(InstanceId, device.InstanceId);

        return !string.IsNullOrWhiteSpace(device.DevicePath) &&
            StringComparer.OrdinalIgnoreCase.Equals(
                WindowsHidDiscovery.GetPhysicalDeviceKey(DevicePath),
                WindowsHidDiscovery.GetPhysicalDeviceKey(device.DevicePath));
    }
}

public sealed record RazerChromaStandardState(
    byte? BrightnessPercent,
    RazerChromaEffect? Effect,
    IReadOnlyList<byte> Colors,
    byte? BatteryPercent,
    System.Version? Firmware,
    string? SerialNumber,
    bool? IsCharging,
    IReadOnlyList<string> Errors);

/// <summary>Brightness and four-effect lighting surface shared by the audio card's
/// 91-byte class 0x10 path and the Mako X 64-byte class 0x0F path.</summary>
public interface IRazerHeadsetLightingService
{
    Task<RazerChromaStandardState> ReadStateAsync(CancellationToken cancellationToken = default);
    Task SetBrightnessAsync(byte percent, CancellationToken cancellationToken = default);
    Task SetEffectAsync(
        RazerChromaEffect effect,
        IReadOnlyList<byte> colors,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Class 0x10 carries effect and brightness; the older class 0x0F keyboards carry the
/// same four UI effects without a brightness command.
/// </summary>
public enum RazerChromaChannel
{
    Standard,
    Legacy,
    /// <summary>Class-0x0F effects with class-0x03 per-region brightness (Esther/MarciT2H).</summary>
    LegacyPerLed,
    /// <summary>
    /// Class-0x0F effects with the direct 0F:84/0F:04 brightness pair. Used by
    /// the Basilisk V4 family, 030C-0317 IoT lamps and wireless ARGB controllers.
    /// </summary>
    LegacyBrightness,
    /// <summary>Class03 brightness and LedMatrix effects (Core X V2).</summary>
    LedMatrix,
    /// <summary>Device body controls only; no implemented lighting channel.</summary>
    None,
}

/// <summary>
/// Brightness and effect control over the shared Chroma channels used by mice,
/// keyboards, lamps, ARGB controllers and docks, including the class 0x0F legacy paths.
/// </summary>
public sealed partial class RazerChromaStandardService : IRazerHeadsetLightingService
{
    private static bool LightingHardwareControlDisabled =>
        OpenSynapse.Core.Storage.LightingHardwareControlPolicy.IsDisabled;

    private readonly IRazerFeatureTransport _transport;
    private readonly string _devicePath;
    private readonly TimeSpan _deviceWait;
    private readonly Action<string>? _diagnostic;
    private readonly RazerChromaChannel _channel;
    private readonly ushort? _productId;
    private int _transactionSequence = -1;

    internal RazerChromaStandardService(
        IRazerFeatureTransport transport,
        string devicePath,
        TimeSpan deviceWait,
        Action<string>? diagnostic = null,
        RazerChromaChannel channel = RazerChromaChannel.Standard,
        ushort? productId = null)
    {
        _channel = channel;
        _productId = productId;
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _devicePath = string.IsNullOrWhiteSpace(devicePath)
            ? throw new ArgumentException("A HID device path is required.", nameof(devicePath))
            : devicePath;
        _deviceWait = deviceWait;
        _diagnostic = diagnostic;
    }

    /// <summary>
    /// Devices whose only shared capability is the Chroma lighting page: mice, lamps,
    /// ARGB controllers, docks and stands. Keyboards, audio devices, the RazerHid catalogue
    /// and the 320-byte ARGB controller are excluded because they own a richer page.
    /// </summary>
    public static readonly IReadOnlyDictionary<ushort, (string Name, DeviceCategory Category)> Products =
        new Dictionary<ushort, (string, DeviceCategory)>
        {
            [0x0063] = ("Razer Jugan", DeviceCategory.Mouse),
            [0x0069] = ("Razer Mamba Hyperflux", DeviceCategory.Mouse),
            [0x0074] = ("Razer Abyssus Lite", DeviceCategory.Mouse),
            [0x0075] = ("Razer Turret Mouse Xbox One Edition", DeviceCategory.Mouse),
            [0x0093] = ("Razer Naga Classic Edition", DeviceCategory.Mouse),
            [0x00CF] = ("Razer HyperFlux V2", DeviceCategory.Mouse),
            [0x00DD] = ("Razer Boomslang 20th Anniversary Edition", DeviceCategory.Mouse),
            [0x00E0] = ("Razer Orochi V2", DeviceCategory.Mouse),
            [0x00E2] = ("Razer Basilisk V4 Pro", DeviceCategory.Mouse),
            [0x00E7] = ("Razer Naga V3 Pro", DeviceCategory.Mouse),
            [0x00EB] = ("Razer Basilisk V4 HyperSpeed", DeviceCategory.Mouse),
            [0x00EF] = ("Razer DeathAdder V4 Pro Carbon Fiber Edition", DeviceCategory.Mouse),
            [0x00F1] = ("Razer Mouse Dock V2 Pro", DeviceCategory.Accessory),
            [0x0F1F] = ("Razer Chroma Addressable RGB Controller", DeviceCategory.Accessory),
            [0x0F27] = ("Tomahawk Gaming Desktop", DeviceCategory.Accessory),
            [0x0F12] = ("Razer Raptor 27", DeviceCategory.Monitor),
            [0x0F28] = ("Razer Raptor 27", DeviceCategory.Monitor),
            [0x0F2C] = ("Razer Chroma Wireless ARGB Controller", DeviceCategory.Accessory),
            [0x0F2E] = ("Razer Chroma Wireless ARGB Controller", DeviceCategory.Accessory),
            [0x0F35] = ("Razer Hanbo AIO 240MM", DeviceCategory.Accessory),
            [0x0F36] = ("Razer Head Cushion Chroma", DeviceCategory.Accessory),
            [0x0F3C] = ("Razer PWM PC Fan Controller", DeviceCategory.Accessory),
            [0x0F45] = ("Razer Freyja", DeviceCategory.Accessory),
            [0x0F51] = ("Razer Core X V2", DeviceCategory.Accessory),
            [0x0F52] = ("Razer Thunderbolt 5 Dock Chroma", DeviceCategory.Accessory),
            [0x0F59] = ("Razer Monitor Stand Chroma", DeviceCategory.Accessory),
            [0x0F5A] = ("Razer Laptop Monitor Stand Chroma", DeviceCategory.Accessory),
            [0x0F5C] = ("Razer Handheld Dock Chroma", DeviceCategory.Accessory),
            [0x0F64] = ("Razer Soma Chroma", DeviceCategory.Accessory),
            [0x0566] = ("Razer Wireless Control Pod", DeviceCategory.Accessory),
            [0x0F6A] = ("Razer Base Station V3 Chroma", DeviceCategory.Accessory),
            [0x0F6D] = ("Razer Soma Sensa HD Haptics", DeviceCategory.Accessory),
        };

    public static bool IsSupported(ushort productId) =>
        TryGetProduct(productId, out _);

    public static async Task<RazerChromaDeviceConnection?> FindAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default) =>
        (await FindAllAsync(diagnostic, cancellationToken).ConfigureAwait(false)).FirstOrDefault();

    /// <summary>
    /// Every attached device that belongs to this page, one row per physical device.
    /// Several lamps or mice can be connected at once, so discovery must not stop at the first.
    /// </summary>
    public static async Task<IReadOnlyList<RazerChromaDeviceConnection>> FindAllAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<RazerHidDeviceConnection>? nativeConnections = null)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
            0x1532,
            cancellationToken).ConfigureAwait(false);

        var connections = SelectConnections(interfaces, nativeConnections);
        if (connections.Count == 0)
        {
            diagnostic?.Invoke(
                "chroma found no admitted 91-byte interface; " +
                $"enumerated={string.Join(",", interfaces.Select(item => $"{item.ProductId:X4}"))}");
        }
        else
        {
            diagnostic?.Invoke(
                "chroma selected " + string.Join(", ", connections.Select(item =>
                    $"pid={item.ProductId:X4} path={RazerFeatureTransport.DescribeDevicePath(item.DevicePath)}")));
        }

        return connections;
    }

    public async Task<RazerChromaStandardState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        if (_channel == RazerChromaChannel.None)
            return new(null, null, [], null, null, null, null, []);
        var errors = new List<string>();
        byte? brightness = null;
        if (!LightingHardwareControlDisabled &&
            _channel is RazerChromaChannel.Standard or RazerChromaChannel.LegacyPerLed or
            RazerChromaChannel.LegacyBrightness or RazerChromaChannel.LedMatrix)
        {
            try
            {
                brightness = _channel switch
                {
                    RazerChromaChannel.Standard => RazerChromaStandardProtocol.ReadBrightnessPercent(
                        await QueryAsync(RazerChromaStandardProtocol.GetBrightness, "read brightness", cancellationToken)
                            .ConfigureAwait(false)),
                    RazerChromaChannel.LegacyBrightness =>
                        await ReadLegacyBrightnessAsync(cancellationToken).ConfigureAwait(false),
                    _ => await ReadLegacyPerLedBrightnessAsync(cancellationToken).ConfigureAwait(false),
                };
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"brightness: {exception.Message}");
                _diagnostic?.Invoke($"chroma brightness read failed: {exception.Message}");
            }
        }

        RazerChromaEffect? effect = null;
        IReadOnlyList<byte> colors = [];
        if (!LightingHardwareControlDisabled)
        {
            try
            {
                if (_channel == RazerChromaChannel.LedMatrix)
                {
                    // FiverV2 inherits the class-0F Chroma effect reader even though
                    // its setter uses the matrix 03:0A command. The reply keeps the
                    // shared [profile, region, effect, flags, rate, count, colors...]
                    // layout, with the matrix effect ids (0/3/4/6).
                    var matrix = RazerLegacyChromaProtocol.ReadEffect(
                        await QueryAsync(
                            RazerLegacyChromaProtocol.GetEffect,
                            "read matrix effect",
                            cancellationToken).ConfigureAwait(false));
                    effect = matrix.EffectId switch
                    {
                        0x00 => RazerChromaEffect.Off,
                        0x01 => RazerChromaEffect.Wave,
                        0x03 => RazerChromaEffect.Breathing,
                        0x04 => RazerChromaEffect.Spectrum,
                        0x06 => RazerChromaEffect.Static,
                        _ => null,
                    };
                    colors = matrix.Colors;
                }
                else if (_channel is RazerChromaChannel.Legacy or RazerChromaChannel.LegacyPerLed or
                    RazerChromaChannel.LegacyBrightness)
                {
                    var legacy = RazerLegacyChromaProtocol.ReadEffect(
                        await QueryAsync(RazerLegacyChromaProtocol.GetEffect, "read effect", cancellationToken)
                            .ConfigureAwait(false));
                    // Class 0x0F and 0x10 share the Kw effect ids; 4 is Wave, while
                    // AudioMeter is 10 and is not part of the legacy UI set.
                    effect = Enum.IsDefined((RazerChromaEffect)legacy.EffectId)
                        ? (RazerChromaEffect)legacy.EffectId
                        : null;
                    colors = legacy.Colors;
                }
                else
                {
                    var current = RazerChromaStandardProtocol.ReadEffect(
                        await QueryAsync(RazerChromaStandardProtocol.GetEffect, "read effect", cancellationToken)
                            .ConfigureAwait(false));
                    effect = current.Effect;
                    colors = current.Colors;
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                errors.Add($"effect: {exception.Message}");
                _diagnostic?.Invoke($"chroma effect read failed: {exception.Message}");
            }
        }

        System.Version? firmware = null;
        string? serial = null;
        try
        {
            firmware = RazerChromaStandardProtocol.ReadFirmware(
                await QueryAsync(RazerChromaStandardProtocol.GetFirmware, "read firmware", cancellationToken)
                    .ConfigureAwait(false));
            var text = RazerChromaStandardProtocol.ReadSerialNumber(
                await QueryAsync(RazerChromaStandardProtocol.GetSerialNumber, "read serial", cancellationToken)
                    .ConfigureAwait(false));
            serial = string.IsNullOrWhiteSpace(text) ? null : text;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            firmware = null;
            serial = null;
        }

        // Battery and identity are optional: lamps, docks and wired mice may ignore these classes.
        byte? battery = null;
        bool? charging = null;
        try
        {
            battery = RazerChromaStandardProtocol.ReadBatteryPercent(
                await QueryAsync(RazerChromaStandardProtocol.GetBatteryLevel, "read battery", cancellationToken)
                    .ConfigureAwait(false));
            charging = RazerChromaStandardProtocol.ReadCharging(
                await QueryAsync(RazerChromaStandardProtocol.GetChargingStatus, "read charging", cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            battery = null;
            charging = null;
        }

        return new RazerChromaStandardState(brightness, effect, colors, battery, firmware, serial, charging, errors);
    }

    public async Task SetBrightnessAsync(byte percent, CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        if (_channel == RazerChromaChannel.None) throw new NotSupportedException("Lighting is not implemented for this device.");
        if (_channel == RazerChromaChannel.Legacy)
        {
            throw new NotSupportedException("Class 0x0F devices expose no brightness command.");
        }

        if (percent > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(percent), "Brightness must be between 0 and 100.");
        }

        if (_channel is RazerChromaChannel.LegacyPerLed or RazerChromaChannel.LedMatrix)
        {
            await SetLegacyPerLedBrightnessAsync(percent, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_channel == RazerChromaChannel.LegacyBrightness)
        {
            await SetLegacyBrightnessAsync(percent, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Same class-0x10 firmware that drops 10:83 can also drop 10:85; a write must
        // not depend on the device answering the read first.
        byte? previous = null;
        try
        {
            previous = RazerChromaStandardProtocol.ReadBrightnessPercent(
                await QueryAsync(RazerChromaStandardProtocol.GetBrightness, "read brightness", cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke(
                $"chroma brightness readback unavailable ({exception.Message}); writing without restore");
        }

        if (previous == percent)
        {
            return;
        }

        try
        {
            await QueryAsync(
                transaction => RazerChromaStandardProtocol.SetBrightness(
                    transaction, RazerChromaStandardProtocol.ToBrightnessLevel(percent)),
                "set brightness",
                cancellationToken).ConfigureAwait(false);
            if (previous is not null)
            {
                var actual = RazerChromaStandardProtocol.ReadBrightnessPercent(
                    await QueryAsync(RazerChromaStandardProtocol.GetBrightness, "read back brightness", cancellationToken)
                        .ConfigureAwait(false));
                if (Math.Abs(actual - percent) > 1)
                {
                    throw new InvalidOperationException($"Brightness readback was {actual}%, expected {percent}%.");
                }
            }
        }
        catch (Exception updateException)
        {
            if (previous is not { } restore)
            {
                throw;
            }

            try
            {
                await RestoreBrightnessAsync(restore).ConfigureAwait(false);
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    "Brightness update failed and the previous brightness could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    public async Task SetEffectAsync(
        RazerChromaEffect effect,
        IReadOnlyList<byte> colors,
        CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        ArgumentNullException.ThrowIfNull(colors);
        if (!Enum.IsDefined(effect))
        {
            throw new ArgumentOutOfRangeException(nameof(effect));
        }

        var payload = colors.ToArray();
        if (_channel == RazerChromaChannel.None) throw new NotSupportedException("Lighting is not implemented for this device.");
        if (_channel == RazerChromaChannel.LedMatrix)
        {
            await QueryAsync(transaction => RazerLegacyChromaProtocol.SetMatrixEffect(transaction, effect, payload),
                "set matrix effect", cancellationToken).ConfigureAwait(false);
            return;
        }
        if (_channel is RazerChromaChannel.Legacy or RazerChromaChannel.LegacyPerLed or
            RazerChromaChannel.LegacyBrightness)
        {
            await SetLegacyEffectAsync(effect, payload, cancellationToken).ConfigureAwait(false);
            return;
        }

        // Basilisk V4 and the other class-0x10 devices accept 10:03 but answer 10:83
        // with an empty payload, so the effect can be written but never read back.
        (RazerChromaEffect Effect, byte Flags, byte Rate, byte[] Colors)? previous = null;
        try
        {
            previous = RazerChromaStandardProtocol.ReadEffect(
                await QueryAsync(RazerChromaStandardProtocol.GetEffect, "read effect", cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke(
                $"chroma effect readback unavailable ({exception.Message}); writing without restore");
        }

        // A readable but non-restorable effect must still block the write; only an
        // unreadable device is allowed to fall through to a write without restore.
        if (previous is { } snapshot)
        {
            EnsureStandardEffectRestorable(snapshot);
        }

        if (previous is { } known &&
            EffectMatches(known, effect, 0, 0, payload, compareColors: payload.Length > 0))
        {
            return;
        }

        try
        {
            await QueryAsync(
                transaction => RazerChromaStandardProtocol.SetEffect(transaction, effect, payload),
                "set effect",
                cancellationToken).ConfigureAwait(false);
            if (previous is not null)
            {
                var actual = RazerChromaStandardProtocol.ReadEffect(
                    await QueryAsync(RazerChromaStandardProtocol.GetEffect, "read back effect", cancellationToken)
                        .ConfigureAwait(false));
                if (!EffectMatches(actual, effect, 0, 0, payload, compareColors: payload.Length > 0))
                {
                    throw new InvalidOperationException(
                        $"Effect readback did not match {effect} and its parameters.");
                }
            }
        }
        catch (Exception updateException)
        {
            if (previous is { } restore)
            {
                try
                {
                    await RestoreStandardEffectAsync(restore).ConfigureAwait(false);
                }
                catch (Exception restoreException)
                {
                    throw new InvalidOperationException(
                        "Effect update failed and the previous effect could not be restored.",
                        new AggregateException(updateException, restoreException));
                }
            }

            throw;
        }
    }

    /// <summary>
    /// Switches the 320-byte ARGB controller to its custom-frame effect so the
    /// frames sent through its filter driver are the ones the strip shows.
    /// </summary>
    public async Task SetCustomFrameModeAsync(CancellationToken cancellationToken = default)
    {
        if (LightingHardwareControlDisabled)
        {
            return;
        }
        if (_productId is { } frameProduct && SupportsCustomFrames(frameProduct) &&
            _channel == RazerChromaChannel.LegacyBrightness)
        {
            await QueryAsync(transaction => RazerMatrixWire.Extended.Encode(
                    "custom-short").Create(transaction), "enter custom frame mode", cancellationToken)
                .ConfigureAwait(false);
            return;
        }
        if (_channel == RazerChromaChannel.Standard)
        {
            await QueryAsync(
                _ => RazerLegacyChromaProtocol.SetCustomFrameMode(0x3F),
                "enter custom frame mode",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        // GlitterWireless inherits rzDevice25's 0F:02 path: effect id 8 is the
        // custom-frame effect that makes the 381-byte frame writes visible.
        if (_channel != RazerChromaChannel.LegacyBrightness ||
            _productId is not { } productId ||
            !IsWirelessArgbProduct(productId))
        {
            return;
        }

        var previous = await TryReadLegacyEffectAsync(cancellationToken).ConfigureAwait(false);
        var canRestore = true;
        if (previous is { } snapshot)
        {
            try
            {
                EnsureLegacyEffectRestorable(snapshot);
            }
            catch (ArgumentOutOfRangeException)
            {
                canRestore = false;
            }
        }

        try
        {
            await QueryAsync(
                _ => RazerLegacyChromaProtocol.SetCustomFrameMode(0x3F),
                "enter custom frame mode",
                cancellationToken).ConfigureAwait(false);
            var stored = await TryReadLegacyEffectAsync(cancellationToken).ConfigureAwait(false);
            if (stored is { } actual &&
                actual.EffectId != RazerWirelessArgbProtocol.CustomFrameEffectId)
            {
                throw new InvalidOperationException(
                    $"Custom frame mode readback was effect {actual.EffectId:X2}; expected 08.");
            }
        }
        catch (Exception updateException) when (
            updateException is OperationCanceledException || IsExpected(updateException))
        {
            if (previous is { } oldState && canRestore)
            {
                try
                {
                    await RestoreLegacyEffectAsync(oldState).ConfigureAwait(false);
                }
                catch (Exception restoreException)
                {
                    throw new InvalidOperationException(
                        "Custom frame mode failed and the previous effect could not be restored.",
                        new AggregateException(updateException, restoreException));
                }
            }

            throw;
        }
    }

    private async Task SetLegacyEffectAsync(
        RazerChromaEffect effect,
        byte[] payload,
        CancellationToken cancellationToken)
    {
        // The rzDevice25LegacyHardwareEffect page overrides setChromaEffectCommon with the
        // class 0x03 command 0x0A; the plain rzDevice25 page keeps the 0F:02 effect command.
        if (_productId is { } productId && RazerKeyboardService.UsesMatrixChroma(productId))
        {
            var matrixFlags = effect == RazerChromaEffect.Breathing ? (byte)(payload.Length / 3) : (byte)0;
            await QueryAsync(
                transaction => RazerLegacyChromaProtocol.SetMatrixEffect(
                    transaction, effect, payload, matrixFlags),
                "set matrix effect",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var previous = await TryReadLegacyEffectAsync(cancellationToken).ConfigureAwait(false);
        // A device left on an effect this protocol cannot express (Synapse may set one)
        // only means the old state cannot be restored; it must not block the new write.
        var canRestore = true;
        if (previous is { } snapshot)
        {
            try
            {
                EnsureLegacyEffectRestorable(snapshot);
            }
            catch (ArgumentOutOfRangeException)
            {
                canRestore = false;
            }
        }
        byte expectedFlags = effect switch
        {
            RazerChromaEffect.Breathing or RazerChromaEffect.Starlight => (byte)(payload.Length / 3),
            RazerChromaEffect.Wave => 1,
            _ => 0,
        };
        // Middleware's default wave speed is 33; starlight uses a one-second duration.
        byte rate = effect switch { RazerChromaEffect.Wave => 33, RazerChromaEffect.Starlight => 1, _ => 0 };
        if (previous is { } current &&
            LegacyEffectMatches(current, effect, expectedFlags, rate, payload, compareColors: payload.Length > 0))
        {
            return;
        }

        try
        {
            await QueryAsync(
                transaction => RazerLegacyChromaProtocol.SetEffect(transaction, effect, payload, flags: expectedFlags, rate: rate),
                "set effect",
                cancellationToken).ConfigureAwait(false);

            // Wired keyboards never read the effect in the middleware, so a write is verified
            // only when this firmware answers the 0F:130 read.
            if (previous is null)
            {
                return;
            }

            var stored = await TryReadLegacyEffectAsync(cancellationToken).ConfigureAwait(false);
            if (stored is null)
            {
                throw new InvalidOperationException(
                    "Effect readback became unavailable after the update.");
            }
            if (LegacyEffectMatches(stored.Value, effect, expectedFlags, rate, payload, compareColors: payload.Length > 0))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Effect readback did not match {(byte)effect} and its parameters.");
        }
        catch (Exception updateException)
        {
            if (previous is not { } oldState || !canRestore)
            {
                throw;
            }

            try
            {
                await RestoreLegacyEffectAsync(oldState).ConfigureAwait(false);
            }
            catch (Exception restoreException)
            {
                throw new InvalidOperationException(
                    "Effect update failed and the previous legacy effect could not be restored.",
                    new AggregateException(updateException, restoreException));
            }

            throw;
        }
    }

    private async Task RestoreStandardEffectAsync(
        (RazerChromaEffect Effect, byte Flags, byte Rate, byte[] Colors) previous)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await QueryAsync(
            transaction => RazerChromaStandardProtocol.SetEffect(
                transaction, previous.Effect, previous.Colors, previous.Flags, previous.Rate),
            "restore effect",
            timeout.Token).ConfigureAwait(false);
        var restored = RazerChromaStandardProtocol.ReadEffect(
            await QueryAsync(RazerChromaStandardProtocol.GetEffect, "verify restored effect", timeout.Token)
                .ConfigureAwait(false));
        if (!EffectMatches(restored, previous.Effect, previous.Flags, previous.Rate, previous.Colors))
        {
            throw new InvalidOperationException("Previous effect readback did not match after restore.");
        }
    }

    private async Task RestoreLegacyEffectAsync(
        (byte EffectId, byte Flags, byte Rate, byte[] Colors) previous)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        if (_productId is { } productId &&
            IsWirelessArgbProduct(productId) &&
            previous.EffectId == RazerWirelessArgbProtocol.CustomFrameEffectId)
        {
            await QueryAsync(
                _ => RazerLegacyChromaProtocol.SetCustomFrameMode(0x3F),
                "restore custom frame mode",
                timeout.Token).ConfigureAwait(false);
            var custom = await TryReadLegacyEffectAsync(timeout.Token).ConfigureAwait(false);
            if (custom is null ||
                custom.Value.EffectId != RazerWirelessArgbProtocol.CustomFrameEffectId)
            {
                throw new InvalidOperationException(
                    "Previous custom frame mode did not read back as effect 08 after restore.");
            }

            return;
        }

        var effect = (RazerChromaEffect)previous.EffectId;
        await QueryAsync(
            transaction => RazerLegacyChromaProtocol.SetEffect(
                transaction, effect, previous.Colors, flags: previous.Flags, rate: previous.Rate),
            "restore effect",
            timeout.Token).ConfigureAwait(false);
        var restored = RazerLegacyChromaProtocol.ReadEffect(
            await QueryAsync(RazerLegacyChromaProtocol.GetEffect, "verify restored effect", timeout.Token)
                .ConfigureAwait(false));
        if (!LegacyEffectMatches(restored, effect, previous.Flags, previous.Rate, previous.Colors))
        {
            throw new InvalidOperationException("Previous legacy effect readback did not match after restore.");
        }
    }

    private static bool EffectMatches(
        (RazerChromaEffect Effect, byte Flags, byte Rate, byte[] Colors) actual,
        RazerChromaEffect effect,
        byte flags,
        byte rate,
        IReadOnlyList<byte> colors,
        bool compareColors = true) =>
        actual.Effect == effect && actual.Flags == flags && actual.Rate == rate &&
        (!compareColors || actual.Colors.SequenceEqual(colors));

    private static bool LegacyEffectMatches(
        (byte EffectId, byte Flags, byte Rate, byte[] Colors) actual,
        RazerChromaEffect effect,
        byte flags,
        byte rate,
        IReadOnlyList<byte> colors,
        bool compareColors = true) =>
        actual.EffectId == (byte)effect && actual.Flags == flags && actual.Rate == rate &&
        (!compareColors || actual.Colors.SequenceEqual(colors));

    private async Task<(byte EffectId, byte Flags, byte Rate, byte[] Colors)?> TryReadLegacyEffectAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            return RazerLegacyChromaProtocol.ReadEffect(
                await QueryAsync(RazerLegacyChromaProtocol.GetEffect, "read effect", cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"legacy chroma effect read unavailable: {exception.Message}");
            return null;
        }
    }

    private async Task RestoreBrightnessAsync(byte previous)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await QueryAsync(
            transaction => RazerChromaStandardProtocol.SetBrightness(
                transaction, RazerChromaStandardProtocol.ToBrightnessLevel(previous)),
            "restore brightness",
            timeout.Token).ConfigureAwait(false);
        var restored = RazerChromaStandardProtocol.ReadBrightnessPercent(
            await QueryAsync(RazerChromaStandardProtocol.GetBrightness, "verify restored brightness", timeout.Token)
                .ConfigureAwait(false));
        if (Math.Abs(restored - previous) > 1)
        {
            throw new InvalidOperationException(
                $"Previous brightness readback was {restored}%, expected {previous}%.");
        }
    }

    private static void EnsureStandardEffectRestorable(
        (RazerChromaEffect Effect, byte Flags, byte Rate, byte[] Colors) previous) =>
        _ = RazerChromaStandardProtocol.SetEffect(
            0, previous.Effect, previous.Colors, previous.Flags, previous.Rate);

    private void EnsureLegacyEffectRestorable(
        (byte EffectId, byte Flags, byte Rate, byte[] Colors) previous)
    {
        if (_productId is { } productId &&
            IsWirelessArgbProduct(productId) &&
            previous.EffectId == RazerWirelessArgbProtocol.CustomFrameEffectId)
        {
            return;
        }

        _ = RazerLegacyChromaProtocol.SetEffect(
            0, (RazerChromaEffect)previous.EffectId, previous.Colors,
            flags: previous.Flags, rate: previous.Rate);
    }

    private async Task<byte[]> QueryAsync(
        Func<byte, byte[]> request,
        string label,
        CancellationToken cancellationToken)
    {
        var report = request(NextTransactionId());
        RazerChromaWire.PrepareTransaction(_productId, report);
        _diagnostic?.Invoke(
            $"chroma {label}: size={report[6]}, class=0x{report[7]:X2}, command=0x{report[8]:X2}");
        return await (_productId is { } productId
            ? _transport.QueryPreparedForProductAsync(
                _devicePath, productId, report, _deviceWait, cancellationToken)
            : _transport.QueryPreparedAsync(
                _devicePath, report, _deviceWait, cancellationToken)).ConfigureAwait(false);
    }

    private byte NextTransactionId() => RazerFeatureTransport.NextTransactionId(ref _transactionSequence);

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException;
}
