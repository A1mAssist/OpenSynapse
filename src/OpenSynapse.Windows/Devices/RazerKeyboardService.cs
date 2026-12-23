using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed record RazerKeyboardConnection(
    string DevicePath,
    ushort ProductId,
    string Name,
    ushort FeatureReportByteLength,
    bool UsesLegacyChroma,
    ushort ReportedProductId = 0,
    string? OledFlashDevicePath = null)
{
    public string? PhysicalDeviceKey { get; init; }
    /// <summary>PID Windows enumerated; the dongle and BLE links use their own.</summary>
    public ushort DisplayProductId => ReportedProductId == 0 ? ProductId : ReportedProductId;
    public IReadOnlyList<int> SupportedPollingRates =>
        RazerKeyboardService.GetSupportedPollingRates(DisplayProductId);
}

public sealed record RazerKeyboardState(
    Version? Firmware,
    string? Serial,
    byte? BatteryPercent,
    bool? Charging,
    bool? GameModeEnabled,
    int? PollingRate,
    IReadOnlyList<string> Errors)
{
    public RazerKeyboardGameModeOptions? GameModeOptions { get; init; }
    public bool IsWirelessIdle { get; init; }
}

public enum RazerKeyboardMappingProtocol
{
    Middleware02,
    ButtonAssignment08,
    KeyTable8F,
}

/// <summary>
/// Settings the middleware exposes for the Huntsman V3 and Pro Type keyboards, which the
/// RazerHid catalogue does not cover: game mode, polling period, battery and identity.
/// Each value is probed, so a model that does not answer a command simply hides that row.
/// </summary>
public sealed partial class RazerKeyboardService
{
    public static IReadOnlyList<int> GetSupportedPollingRates(ushort productId) =>
        RazerKeyboardPollingCapabilities.ForProduct(productId).Rates;

    public static readonly IReadOnlyDictionary<ushort, string> Products =
        new Dictionary<ushort, string>
        {
            [0x02D0] = "Razer Huntsman V3 Pro Tenkeyless 8KHz",
            [0x02D1] = "Razer Huntsman V3 Pro Mini 8KHz",
            [0x02D8] = "Razer Huntsman Signature Edition",
            [0x02E4] = "Razer Huntsman V3 HE Magnetic Mini 65% 8KHz",
            [0x02E5] = "Razer Huntsman V3 Tenkeyless 8KHz",
            [0x02EA] = "Razer Huntsman V3 HE Magnetic Tenkeyless 8KHz",
            [0x0249] = "Razer Pro Type",
            [0x0251] = "Razer Pikachu Limited Edition Backlit Keyboard",
            [0x0277] = "Razer Pro Type Ultra",
            [0x028E] = "Razer Cynosapro",
            [0x02F0] = "Razer BlackWidow V4 75% Xbox 25th Anniversary Edition",
            [0x023E] = "Razer Turret Keyboard Xbox One Edition",
            [0x024F] = "Razer BlackWidow X Tenkeyless",
            [0x0250] = "Razer Huntsman Essential",
            [0x02B1] = "Razer Huntsman V3 X Tenkeyless",
            [0x02B3] = "Razer BlackWidow V4 Pro 75%",
            [0x02C4] = "Razer Pro Type Ergo",
            [0x02CC] = "Razer BlackWidow V4 Low-profile HyperSpeed",
            [0x02D4] = "Razer BlackWidow V4 Low-profile Tenkeyless HyperSpeed",
            [0x02E3] = "Razer Reclusa X Mini 65%",
            [0x02E6] = "Razer Huntsman V3 Pro Low-Profile Tenkeyless 8KHz",
            [0x02EB] = "Razer Tartarus V2 Pro",
            [0x02F4] = "Razer Reclusa Mini 65%",
        };

    // Mains-powered keyboards still enumerate this page and answer the shared
    // feature channel, so the battery command is not evidence they have a battery.
    private static readonly IReadOnlySet<ushort> BatteryProductIds = new HashSet<ushort>
    {
        0x023E, // Turret Keyboard Xbox One Edition
        0x0249, // Pro Type
        0x0277, // Pro Type Ultra
        0x02B3, // BlackWidow V4 Pro 75%
        0x02C4, // Pro Type Ergo
        0x02CC, // BlackWidow V4 Low-profile HyperSpeed
        0x02D4, // BlackWidow V4 Low-profile Tenkeyless HyperSpeed
        0x02F4, // Reclusa Mini 65%
    };

    public static bool SupportsBattery(RazerKeyboardConnection connection) =>
        BatteryProductIds.Contains(RazerProductAliases.Canonical(connection.ProductId));

    /// <summary>
    /// Keyboards whose lighting runs on the older class 0x0F effect commands, which carry
    /// no brightness command. The rest of the catalogue uses class 0x10.
    /// </summary>
    public static readonly IReadOnlySet<ushort> LegacyChromaProducts = new HashSet<ushort>
    {
        0x023E, 0x024F, 0x0250, 0x02B1, 0x02B3, 0x02CC, 0x02D0, 0x02D1,
        0x02D4, 0x02D8, 0x02E3, 0x02E4, 0x02E5, 0x02EA, 0x02EB, 0x02F4,
    };

    public static bool UsesLegacyChroma(ushort productId) =>
        LegacyChromaProducts.Contains(RazerProductAliases.Canonical(productId));

    /// <summary>
    /// The product page decides the device class with useFeature("rzDeviceType"). Only
    /// 028E declares rzDevice25LegacyHardwareEffect, whose setChromaEffectCommon override
    /// switches the whole-device effect to class 0x03 command 0x0A. Every other keyboard
    /// page declares plain rzDevice25 and keeps the class 0x0F effect command.
    /// </summary>
    public static readonly IReadOnlySet<ushort> MatrixChromaProducts = new HashSet<ushort>
    {
        0x028E,
    };

    public static bool UsesMatrixChroma(ushort productId) =>
        MatrixChromaProducts.Contains(RazerProductAliases.Canonical(productId));

    private readonly IRazerFeatureTransport _transport;
    private readonly string _devicePath;
    private readonly TimeSpan _deviceWait;
    private readonly Action<string>? _diagnostic;
    private byte _transactionId = 0x1F;
    private byte _profileId;
    private readonly ushort _requestedProductId;
    private readonly ushort _productId;
    private RazerKeyboardPollingCapabilities Polling =>
        RazerKeyboardPollingCapabilities.ForProduct(_requestedProductId);
    private readonly IRazerOledFlashTransport? _oledFlashTransport;
    private readonly string? _oledFlashDevicePath;

    internal RazerKeyboardService(
        IRazerFeatureTransport transport,
        string devicePath,
        TimeSpan deviceWait,
        Action<string>? diagnostic = null,
        ushort productId = 0,
        IRazerOledFlashTransport? oledFlashTransport = null,
        string? oledFlashDevicePath = null)
    {
        _requestedProductId = productId;
        _productId = RazerProductAliases.Canonical(productId);
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _devicePath = string.IsNullOrWhiteSpace(devicePath)
            ? throw new ArgumentException("A HID device path is required.", nameof(devicePath))
            : devicePath;
        _deviceWait = deviceWait;
        _diagnostic = diagnostic;
        _oledFlashTransport = oledFlashTransport;
        _oledFlashDevicePath = oledFlashDevicePath;
    }

    public static bool IsSupported(ushort productId) =>
        Products.ContainsKey(RazerProductAliases.Canonical(productId));

    public static async Task<RazerKeyboardConnection?> FindAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default) =>
        (await FindAllAsync(diagnostic, cancellationToken).ConfigureAwait(false)).FirstOrDefault();

    /// <summary>
    /// Every attached keyboard that belongs to this page. Several keyboards can be
    /// connected at once, including two units of the same model, so discovery must not
    /// stop at the first interface.
    /// </summary>
    public static async Task<IReadOnlyList<RazerKeyboardConnection>> FindAllAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorFeatureInterfacesAsync(
            0x1532,
            RazerKeyboardProtocol.ReportLength,
            cancellationToken).ConfigureAwait(false);

        var candidates = SelectCandidates(interfaces);
        if (candidates.Length == 0)
        {
            diagnostic?.Invoke(
                "keyboard found no admitted 91-byte interface; " +
                $"enumerated={string.Join(",", interfaces.Select(item => $"{item.ProductId:X4}"))}");
            return [];
        }

        diagnostic?.Invoke(
            "keyboard selected " + string.Join(", ", candidates.Select(item =>
                $"pid={item.ProductId:X4} model={RazerProductAliases.Canonical(item.ProductId):X4} " +
                $"path={RazerFeatureTransport.DescribeDevicePath(item.DevicePath)} " +
                $"usage=0x{item.UsagePage:X4}:0x{item.Usage:X4} access={item.Access}")));
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> allInterfaces = [];
        if (candidates.Any(item => item.ProductId is 0x02B3 or 0x02B4))
        {
            allInterfaces = await WindowsHidDiscovery.FindVendorInterfacesAsync(
                0x1532, cancellationToken).ConfigureAwait(false);
        }
        var connections = new RazerKeyboardConnection[candidates.Length];
        for (var index = 0; index < candidates.Length; index++)
        {
            connections[index] = CreateConnection(
                candidates[index],
                FindOledFlashPath(candidates[index], allInterfaces));
        }
        return connections;
    }

    /// <summary>
    /// Keeps one interface per physical keyboard. The dongle and BLE links enumerate
    /// their own PID, so admission goes through the wired alias. Available links come
    /// first, then wired ahead of wireless because a wired path is stable across reconnects.
    /// </summary>
    internal static WindowsHidDiscovery.HidInterfaceDescriptor[] SelectCandidates(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces) =>
        interfaces
            .Where(item => Products.ContainsKey(RazerProductAliases.Canonical(item.ProductId)))
            .Where(item => !RazerProductAliases.IsBleAlias(item.ProductId))
            // The RazerHid catalogue already owns these PIDs and shows its own page.
            .Where(item => RazerHidDeviceCatalog.BuiltIn.Find(0x1532, item.ProductId) is null)
            .GroupBy(item => item.PhysicalDeviceKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(item => item.Access == DeviceAccessState.Available)
                .ThenBy(item => RazerProductAliases.IsWirelessAlias(item.ProductId))
                .ThenBy(item => item.ProductId)
                .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
                .First())
            .OrderByDescending(item => item.Access == DeviceAccessState.Available)
            .ThenBy(item => RazerProductAliases.IsWirelessAlias(item.ProductId))
            .ThenBy(item => item.ProductId)
            .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    internal static IReadOnlyList<RazerKeyboardConnection> SelectConnections(
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces)
    {
        var candidates = SelectCandidates(interfaces);
        var result = new RazerKeyboardConnection[candidates.Length];
        for (var index = 0; index < candidates.Length; index++)
            result[index] = CreateConnection(candidates[index]);
        return result;
    }

    private static RazerKeyboardConnection CreateConnection(
        WindowsHidDiscovery.HidInterfaceDescriptor descriptor,
        string? oledFlashDevicePath = null)
    {
        var canonical = RazerProductAliases.Canonical(descriptor.ProductId);
        RazerPeripheralFirmwareMaintenance.RegisterEndpoint(descriptor.ProductId, descriptor.DevicePath,
            string.IsNullOrWhiteSpace(descriptor.PhysicalDeviceKey)
                ? WindowsHidDiscovery.GetPhysicalDeviceKey(descriptor.DevicePath) : descriptor.PhysicalDeviceKey);
        return new RazerKeyboardConnection(
            descriptor.DevicePath,
            canonical,
            Products[canonical],
            descriptor.FeatureReportByteLength,
            UsesLegacyChroma(canonical),
            descriptor.ProductId,
            oledFlashDevicePath) { PhysicalDeviceKey = descriptor.PhysicalDeviceKey };
    }

    private static string? FindOledFlashPath(
        WindowsHidDiscovery.HidInterfaceDescriptor featureInterface,
        IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> allInterfaces)
    {
        var expectedInterface = featureInterface.ProductId switch
        {
            0x02B3 => 5,
            0x02B4 => 3,
            _ => -1,
        };
        if (expectedInterface < 0) return null;
        return allInterfaces
            .Where(item => item.DevicePath != featureInterface.DevicePath)
            .Where(item => item.ProductId == featureInterface.ProductId)
            .Where(item => item.OutputReportByteLength >= 65 &&
                item.InputReportByteLength >= 64)
            .Where(item => TryGetHidInterfaceNumber(item.DevicePath, out var number) &&
                number == expectedInterface)
            .Where(item => string.IsNullOrWhiteSpace(featureInterface.PhysicalDeviceKey) ||
                string.Equals(item.PhysicalDeviceKey, featureInterface.PhysicalDeviceKey,
                    StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(item => item.Access == DeviceAccessState.Available)
            .Select(item => item.DevicePath)
            .FirstOrDefault();
    }

    private static bool TryGetHidInterfaceNumber(string path, out int number)
    {
        number = -1;
        var marker = path.IndexOf("&mi_", StringComparison.OrdinalIgnoreCase);
        if (marker < 0 || marker + 7 > path.Length) return false;
        var text = path.AsSpan(marker + 4, 2);
        if (!int.TryParse(text, System.Globalization.NumberStyles.HexNumber, null, out number))
            return false;
        return marker + 6 == path.Length || path[marker + 6] is '&' or '#';
    }

    public async Task<RazerKeyboardState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var errors = new List<string>();
        var failures = new List<Exception>();
        var firmware = await ProbeAsync(
            "firmware", RazerKeyboardProtocol.GetExtendedFirmware, RazerKeyboardProtocol.ReadFirmware,
            [], cancellationToken, failures).ConfigureAwait(false);
        if (!firmware.Ok)
        {
            // Some wireless dongles stay silent on 0x00:0x87 but still answer the two-byte
            // standard firmware command; retry once before surfacing a diagnostic error.
            firmware = await ProbeAsync(
                "standard firmware", RazerKeyboardProtocol.GetStandardFirmware,
                RazerKeyboardProtocol.ReadFirmware,
                errors, cancellationToken, failures).ConfigureAwait(false);
        }

        string? serial = null;
        try
        {
            serial = RazerKeyboardProtocol.ReadSerialNumber(
                await QueryAsync(RazerKeyboardProtocol.GetSerialNumber, "read serial", cancellationToken)
                    .ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            failures.Add(exception);
            try
            {
                serial = RazerKeyboardProtocol.ReadSerialNumber(
                    await QueryAsync(RazerKeyboardProtocol.GetSerialNumberAlt, "read serial (alt)", cancellationToken)
                        .ConfigureAwait(false));
            }
            catch (Exception fallback) when (IsExpected(fallback))
            {
                failures.Add(fallback);
                errors.Add($"serial: {exception.Message}; alt: {fallback.Message}");
            }
        }

        var battery = await ProbeAsync(
            "battery", RazerKeyboardProtocol.GetBatteryLevel, RazerKeyboardProtocol.ReadBatteryPercent,
            errors, cancellationToken, failures).ConfigureAwait(false);
        var charging = await ProbeAsync(
            "charging", RazerKeyboardProtocol.GetChargingStatus, RazerKeyboardProtocol.ReadChargingStatus,
            errors, cancellationToken, failures).ConfigureAwait(false);
        bool? gameMode = null;
        try
        {
            gameMode = await ReadGameModeStateCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            failures.Add(exception);
            errors.Add($"game mode: {exception.Message}");
        }
        var profile = await ProbeAsync(
            "active profile",
            RazerKeyboardProtocol.GetActiveProfile,
            RazerKeyboardProtocol.ReadActiveProfileId,
            errors,
            cancellationToken,
            failures).ConfigureAwait(false);
        var profileValid = profile.Ok && profile.Value != 0;
        if (profile.Ok && !profileValid)
        {
            errors.Add("active profile: Razer returned onboard profile slot 0.");
        }
        if (profileValid)
        {
            _profileId = profile.Value;
        }
        RazerKeyboardGameModeOptions? gameModeOptions = null;
        if (gameMode is not null && profileValid && SupportsCustomGameModeOptions(_productId))
        {
            try
            {
                gameModeOptions = (await ReadGameModeOptionsCoreAsync(_profileId, cancellationToken)
                    .ConfigureAwait(false)).Options;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                failures.Add(exception);
                errors.Add($"game mode options: {exception.Message}");
            }
        }

        int? polling = null;
        if (Polling.IsSupported)
        {
            var result = await ProbeAsync(
                "polling rate",
                transaction => PollingReadRequest(transaction, _profileId),
                ReadPollingResponse,
                errors, cancellationToken, failures).ConfigureAwait(false);
            if (result.Ok) polling = result.Value;
        }

        var hasReadableState = firmware.Ok || !string.IsNullOrWhiteSpace(serial) ||
            battery.Ok || charging.Ok || gameMode is not null || polling is not null;
        // A wired keyboard that goes silent is a real failure, not expected wireless sleep.
        var isWirelessIdle = RazerProductAliases.IsWirelessAlias(_requestedProductId) &&
            !hasReadableState && failures.Count > 0 &&
            failures.All(failure => failure is RazerDeviceTimeoutException);
        if (isWirelessIdle)
        {
            errors.Clear();
            _diagnostic?.Invoke("keyboard idle: device did not answer any core read");
        }

        return new RazerKeyboardState(
            firmware.Ok ? firmware.Value : null,
            string.IsNullOrWhiteSpace(serial) ? null : serial,
            battery.Ok ? battery.Value : null,
            charging.Ok ? charging.Value : null,
            gameMode,
            polling,
            errors)
        {
            GameModeOptions = gameModeOptions,
            IsWirelessIdle = isWirelessIdle,
        };
    }

    public async Task SetPollingRateAsync(int hertz, CancellationToken cancellationToken = default)
    {
        Polling.ValidateRate(hertz);

        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        _profileId = await TryReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        var profileId = _profileId;
        var previous = ReadPollingResponse(
            await QueryAsync(
                transaction => PollingReadRequest(transaction, profileId),
                "read polling rate",
                cancellationToken).ConfigureAwait(false));
        if (previous == hertz)
        {
            return;
        }

        try
        {
            await QueryAsync(
                transaction => PollingWriteRequest(transaction, profileId, hertz),
                "set polling rate",
                cancellationToken).ConfigureAwait(false);
            var actual = ReadPollingResponse(
                await QueryAsync(
                    transaction => PollingReadRequest(transaction, profileId),
                    "read back polling rate",
                    cancellationToken).ConfigureAwait(false));
            if (actual != hertz)
            {
                throw new InvalidOperationException($"Polling readback was {actual}, expected {hertz}.");
            }
        }
        catch (Exception failure)
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await QueryAsync(
                    transaction => PollingWriteRequest(transaction, profileId, previous),
                    "restore polling rate", cleanup.Token).ConfigureAwait(false);
                var restored = ReadPollingResponse(await QueryAsync(
                    transaction => PollingReadRequest(transaction, profileId),
                    "verify restored polling rate", cleanup.Token).ConfigureAwait(false));
                if (restored != previous)
                    throw new InvalidOperationException(
                        $"Keyboard polling restore readback was {restored} Hz, expected {previous} Hz.");
            }
            catch (Exception recovery)
            {
                throw new IOException("The keyboard polling write failed and could not be restored.",
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }

    public async Task<int?> GetPollingRateAsync(CancellationToken cancellationToken = default)
    {
        if (!Polling.IsSupported) return null;
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        _profileId = await TryReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        var profileId = _profileId;
        return ReadPollingResponse(
            await QueryAsync(
                transaction => PollingReadRequest(transaction, profileId),
                "read polling rate",
                cancellationToken).ConfigureAwait(false));
    }

    private byte[] PollingReadRequest(byte transactionId, byte profileId) =>
        Polling.CreateReadRequest(transactionId, profileId);

    private byte[] PollingWriteRequest(byte transactionId, byte profileId, int hertz) =>
        Polling.CreateWriteRequest(transactionId, profileId, hertz);

    private int ReadPollingResponse(ReadOnlySpan<byte> response) => Polling.ReadResponse(response);

    private RazerKeyboardMappingProtocol? _mappingProtocol;
    private IReadOnlyList<byte>? _mappingButtonIds;
    private IReadOnlyList<byte>? _mappingFallbackButtonIds;

    /// <summary>
    /// Product-bundle key ids for multi-key keyboards whose firmware does not
    /// expose a button-list query. Rejects empty, duplicate, or zero ids so a
    /// broken manifest cannot turn into a writable mapping table.
    /// </summary>
    public void SetMappingFallbackButtonIds(IReadOnlyList<byte> buttonIds)
    {
        ArgumentNullException.ThrowIfNull(buttonIds);
        var normalized = buttonIds.Where(id => id != 0).Distinct().ToArray();
        if (normalized.Length == 0 || normalized.Length != buttonIds.Count)
        {
            _mappingFallbackButtonIds = null;
            return;
        }
        _mappingFallbackButtonIds = normalized;
        if (UsesMultiKeyTable && _mappingButtonIds is { Count: 0 })
        {
            _mappingButtonIds = null;
            _mappingProtocol = null;
        }
    }

    /// <summary>
    /// Probes the middleware key/button-assignment families in order. All are read-only
    /// GETs; the first non-empty list wins, and no product-id list decides admission here.
    /// The 0x02 family is the shared mouse/keyboard mapping path. Some firmware exposes
    /// the protocol-30 0x08 family instead, which uses the existing frame decoder.
    /// </summary>
    public async Task<IReadOnlyList<byte>> GetMappingButtonIdsAsync(
        CancellationToken cancellationToken = default)
    {
        if (_mappingButtonIds is not null)
        {
            return _mappingButtonIds;
        }

        var transientFailure = false;
        foreach (var protocol in new[]
        {
            RazerKeyboardMappingProtocol.KeyTable8F,
            RazerKeyboardMappingProtocol.Middleware02,
            RazerKeyboardMappingProtocol.ButtonAssignment08,
        })
        {
            try
            {
                var profileId = protocol == RazerKeyboardMappingProtocol.KeyTable8F
                    ? await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false) : (byte)0;
                var response = protocol switch
                {
                    RazerKeyboardMappingProtocol.KeyTable8F =>
                        await QueryPreparedAsync(
                            RazerHidMappingProtocol.GetKeyAssignmentList(
                                profileId,
                                RazerHidMappingProtocol.NormalMode).Report,
                            "mapping 02:8F",
                            cancellationToken).ConfigureAwait(false),
                    RazerKeyboardMappingProtocol.Middleware02 =>
                        await QueryPreparedAsync(
                            RazerHidMappingProtocol.GetButtonList().Report,
                            "mapping 02:84",
                            cancellationToken).ConfigureAwait(false),
                    _ => await QueryPreparedAsync(
                        RazerButtonAssignmentProtocol.CreateGetButtonListRequest(
                            NextTransactionId(), 0x02),
                        "mapping 08:80",
                        cancellationToken).ConfigureAwait(false),
                };
                if (protocol == RazerKeyboardMappingProtocol.KeyTable8F)
                {
                    var header = RazerHidStandardProtocol.Arguments(response, 2);
                    if (header[0] != profileId || header[1] != RazerHidMappingProtocol.NormalMode)
                        throw new InvalidDataException("The keyboard key list does not match the requested profile and mode.");
                }
                var ids = protocol switch
                {
                    RazerKeyboardMappingProtocol.KeyTable8F =>
                        RazerHidMappingProtocol.ParseKeyAssignmentList(response),
                    RazerKeyboardMappingProtocol.Middleware02 =>
                        RazerHidMappingProtocol.ParseButtonList(response),
                    _ => RazerButtonAssignmentProtocol.ParseButtonList(response),
                };
                if (ids.Any(id => id != 0))
                {
                    if (!RazerHidMappingProtocol.IsValidKeyIdList(ids))
                    {
                        _diagnostic?.Invoke(
                            $"keyboard mapping {protocol} returned an invalid key list: " +
                            $"count={ids.Count}, unique={ids.Distinct().Count()}, " +
                            $"zeros={ids.Count(id => id == 0)}");
                        // 0x8F is not a key list on every firmware. Fall through to the
                        // 0x84 button table instead of leaving the page without a
                        // protocol, which made every later read throw.
                        continue;
                    }

                    _mappingProtocol = protocol;
                    _mappingButtonIds = ids;
                    return ids;
                }
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                transientFailure |= exception is RazerDeviceTimeoutException or
                    RazerReportMismatchException or IOException or Win32Exception or
                    UnauthorizedAccessException;
                _diagnostic?.Invoke($"keyboard mapping probe {protocol} failed: {exception.Message}");
            }
        }

        // The analogV3 keyboards answer per-key 02:9E/02:0D but do not expose
        // the 02:8F/02:84 list on every firmware. Their bundle still owns the
        // mapping list; only use it after every firmware probe failed.
        if (UsesMultiKeyTable && _mappingFallbackButtonIds is { Count: > 0 } fallback)
        {
            _mappingProtocol = RazerKeyboardMappingProtocol.KeyTable8F;
            _mappingButtonIds = fallback;
            return fallback;
        }

        if (!transientFailure)
        {
            _mappingButtonIds = [];
        }
        return _mappingButtonIds ?? [];
    }

    public async Task<RazerHidButtonAssignment> GetMappingAssignmentAsync(
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        if (_mappingProtocol is null)
        {
            _ = await GetMappingButtonIdsAsync(cancellationToken).ConfigureAwait(false);
        }

        if (_mappingProtocol == RazerKeyboardMappingProtocol.KeyTable8F)
        {
            var profile = await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
            return await ReadKeyTableAssignmentAsync(profile, buttonId, mode, cancellationToken).ConfigureAwait(false);
        }

        if (_mappingProtocol == RazerKeyboardMappingProtocol.Middleware02)
        {
            return RazerHidMappingProtocol.ParseAssignment(
                await QueryPreparedAsync(
                    RazerHidMappingProtocol.GetAssignment(
                        await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false), buttonId, mode).Report,
                    "mapping 02:8C",
                    cancellationToken).ConfigureAwait(false));
        }

        if (_mappingProtocol == RazerKeyboardMappingProtocol.ButtonAssignment08)
        {
            var assignment = RazerButtonAssignmentProtocol.ParseSingleAssignment(
                await QueryPreparedAsync(
                    RazerButtonAssignmentProtocol.CreateGetSingleAssignmentRequest(
                        NextTransactionId(), 0x02, buttonId),
                    "mapping 08:84",
                    cancellationToken).ConfigureAwait(false),
                (RazerButtonAssignmentMode)mode);
            return new RazerHidButtonAssignment(
                assignment.ButtonId,
                (byte)assignment.Mode,
                (byte)assignment.FunctionId,
                assignment.Data.Take(assignment.DataSize).ToArray());
        }

        throw new InvalidOperationException("The keyboard did not report a button list.");
    }

    public async Task SetMappingAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        ReadOnlyMemory<byte> data,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        if (_mappingProtocol is null)
        {
            _ = await GetMappingButtonIdsAsync(cancellationToken).ConfigureAwait(false);
        }

        var normalized = RazerHidMappingActions.NormalizeKeyData(
            functionId, data.ToArray(), _productId);
        if (_mappingProtocol == RazerKeyboardMappingProtocol.KeyTable8F)
        {
            var profile = await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false);
            var request = RazerHidMappingProtocol.SetKeyAssignment(profile, buttonId, mode, functionId, normalized);
            var previous = await ReadKeyTableAssignmentAsync(profile, buttonId, mode, cancellationToken).ConfigureAwait(false);
            try
            {
                await QueryPreparedAsync(request.Report, "mapping 02:0D", cancellationToken).ConfigureAwait(false);
                var actual = await ReadKeyTableAssignmentAsync(profile, buttonId, mode, cancellationToken).ConfigureAwait(false);
                if (actual.FunctionId != functionId || !actual.Data.SequenceEqual(normalized))
                    throw new InvalidOperationException("The keyboard kept a different key assignment.");
            }
            catch (Exception failure)
            {
                try
                {
                    using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                    await QueryPreparedAsync(RazerHidMappingProtocol.SetKeyAssignment(
                        profile, buttonId, mode, previous.FunctionId, previous.Data.ToArray()).Report,
                        "restore mapping 02:0D", cleanup.Token).ConfigureAwait(false);
                    var restored = await ReadKeyTableAssignmentAsync(profile, buttonId, mode, cleanup.Token).ConfigureAwait(false);
                    if (restored.FunctionId != previous.FunctionId || !restored.Data.SequenceEqual(previous.Data))
                        throw new InvalidOperationException("The keyboard did not restore the previous key assignment.");
                }
                catch (Exception recovery)
                {
                    throw new IOException("The keyboard mapping failed and could not be restored.",
                        new AggregateException(failure, recovery));
                }
                throw;
            }
            return;
        }
        if (_mappingProtocol == RazerKeyboardMappingProtocol.Middleware02)
        {
            await QueryPreparedAsync(
                RazerHidMappingProtocol.SetAssignment(
                    await ResolveProfileIdAsync(cancellationToken).ConfigureAwait(false),
                    buttonId, mode, functionId, normalized).Report,
                "mapping 02:0C",
                cancellationToken).ConfigureAwait(false);
        }
        else if (_mappingProtocol == RazerKeyboardMappingProtocol.ButtonAssignment08)
        {
            await QueryPreparedAsync(
                RazerButtonAssignmentProtocol.CreateSetSingleAssignmentRequest(
                    NextTransactionId(),
                    0x02,
                    buttonId,
                    (RazerButtonAssignmentMode)mode,
                    (RazerButtonFunctionType)functionId,
                    normalized),
                "mapping 08:04",
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new InvalidOperationException("The keyboard did not report a button list.");
        }

        var applied = await GetMappingAssignmentAsync(buttonId, mode, cancellationToken)
            .ConfigureAwait(false);
        var readBack = applied.Data;
        if (readBack.Count > normalized.Length &&
            normalized.SequenceEqual(readBack.Take(normalized.Length).ToArray()))
        {
            // Firmware stores fixed-width payloads, so a shorter write is read back
            // zero-padded. Only the written prefix has to match the requested action.
            readBack = normalized;
        }
        if (applied.FunctionId != functionId || !readBack.SequenceEqual(normalized))
        {
            throw new InvalidOperationException(
                "The keyboard kept a different button assignment.");
        }
    }

    private async Task<RazerHidButtonAssignment> ReadKeyTableAssignmentAsync(
        byte profile, byte buttonId, byte mode, CancellationToken cancellationToken)
    {
        var request = UsesMultiKeyTable
            ? RazerHidMappingProtocol.GetMultiKeyAssignment(profile, buttonId, mode)
            : RazerHidMappingProtocol.GetKeyAssignment(profile, buttonId, mode);
        var response = await QueryPreparedAsync(request.Report, request.BuilderName, cancellationToken).ConfigureAwait(false);
        if (RazerHidStandardProtocol.Arguments(response, 1)[0] != profile)
            throw new InvalidDataException("The keyboard key assignment does not match the requested profile.");
        var assignment = UsesMultiKeyTable
            ? RazerHidMappingProtocol.ParseMultiKeyAssignment(response, buttonId, mode)
            : RazerHidMappingProtocol.ParseAssignment(response);
        if (assignment.ButtonId != buttonId || assignment.Mode != mode)
            throw new InvalidDataException("The keyboard key assignment does not match the requested key and layer.");
        return assignment;
    }

    // These analogV3 bundles read 02:9E but keep analogKeyboard=false for 02:0D writes.
    private bool UsesMultiKeyTable => _productId is 0x02D0 or 0x02D1 or 0x02D8 or
        0x02E4 or 0x02E5 or 0x02EA or 0x02E6;

    /// <summary>
    /// Mapping tables follow the profile the keyboard is on; profile 1 is only the fallback.
    /// </summary>
    private async Task<byte> ResolveProfileIdAsync(CancellationToken cancellationToken)
    {
        _profileId = await TryReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        return _profileId == 0 ? RazerHidMappingProtocol.ProfileId : _profileId;
    }

    /// <summary>Resolves the current onboard slot strictly, without falling back to a stale cache.</summary>
    public async Task<byte> ResolveActiveProfileIdAsync(CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var response = await QueryAsync(
            RazerKeyboardProtocol.GetActiveProfile,
            "read active profile",
            cancellationToken).ConfigureAwait(false);
        var profileId = RazerKeyboardProtocol.ReadActiveProfileId(response);
        if (profileId == 0)
            throw new InvalidDataException("The keyboard returned onboard profile slot 0.");
        _profileId = profileId;
        return profileId;
    }

    /// <summary>Switches the keyboard's active onboard slot and verifies it by reading back.</summary>
    public async Task SetActiveOnboardProfileIdAsync(
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        if (profileId == 0)
            throw new ArgumentOutOfRangeException(nameof(profileId), "Onboard profile slot 0 is not selectable.");

        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var previous = await ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
        if (previous == profileId) return;

        try
        {
            await QueryPreparedAsync(
                RazerOnboardProfileProtocol.CreateSetActiveProfileIdRequest(NextTransactionId(), profileId),
                "set active profile",
                cancellationToken).ConfigureAwait(false);
            var actual = await ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(false);
            if (actual != profileId)
            {
                throw new InvalidOperationException(
                    $"The keyboard kept onboard profile {actual} instead of {profileId}.");
            }
        }
        catch (Exception failure)
        {
            try
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await QueryPreparedAsync(
                    RazerOnboardProfileProtocol.CreateSetActiveProfileIdRequest(NextTransactionId(), previous),
                    "restore active profile",
                    cleanup.Token).ConfigureAwait(false);
                var restored = await ResolveActiveProfileIdAsync(cleanup.Token).ConfigureAwait(false);
                if (restored != previous)
                {
                    throw new InvalidOperationException(
                        $"The keyboard kept onboard profile {restored} instead of {previous}.");
                }
            }
            catch (Exception recovery)
            {
                // Keep the last slot observed by a readback instead of caching a slot
                // that the failed recovery could not confirm.
                throw new IOException(
                    "The keyboard onboard profile switch failed and the previous slot could not be restored.",
                    new AggregateException(failure, recovery));
            }
            throw;
        }
    }

    /// <summary>Reads the current onboard profile slot without changing the keyboard.</summary>
    public async Task<byte?> TryGetActiveOnboardProfileIdAsync(
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var profileId = await TryReadActiveProfileAsync(cancellationToken).ConfigureAwait(false);
        _profileId = profileId;
        return profileId > 0 ? profileId : null;
    }

    /// <summary>
    /// Exact onboard slot ids for keyboards on this page. The protocol-25 keyboards
    /// answer the same class 0x05 profile dialect as the HID catalogue; null means
    /// the model rejects 0x81 and the caller should use its fallback range.
    /// </summary>
    public async Task<IReadOnlyList<byte>?> TryGetOnboardProfileIdsAsync(
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        try
        {
            var request = RazerOnboardProfileProtocol.CreateGetProfileIdsRequest(NextTransactionId());
            var response = await QueryPreparedAsync(request, "onboard profile ids", cancellationToken)
                .ConfigureAwait(false);
            return RazerOnboardProfileProtocol.ParseProfileIds(response, request)
                .Distinct().OrderBy(id => id).ToArray();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard onboard profile ids unavailable: {exception.Message}");
            return null;
        }
    }

    /// <summary>Reads one onboard slot's stored name from its 250-byte structure.</summary>
    public async Task<string> TryGetOnboardProfileNameAsync(
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        var structure = new byte[RazerOnboardProfileProtocol.ProfileNameStructureLength];
        for (var offset = 0; offset < structure.Length; offset += RazerOnboardProfileProtocol.ProfileNameChunkSize)
        {
            var size = Math.Min(RazerOnboardProfileProtocol.ProfileNameChunkSize, structure.Length - offset);
            var request = RazerOnboardProfileProtocol.CreateGetProfileNameRequest(
                NextTransactionId(), profileId, offset, size);
            var response = await QueryPreparedAsync(request, "onboard profile name", cancellationToken)
                .ConfigureAwait(false);
            var chunk = RazerOnboardProfileProtocol.ParseProfileNameChunk(response, request, profileId, offset);
            chunk.AsSpan(0, Math.Min(chunk.Length, size)).CopyTo(structure.AsSpan(offset));
        }

        return RazerOnboardProfileProtocol.DecodeProfileName(structure);
    }

    private async Task<byte> TryReadActiveProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            return RazerKeyboardProtocol.ReadActiveProfileId(
                await QueryAsync(
                    RazerKeyboardProtocol.GetActiveProfile,
                    "read active profile",
                    cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard active profile unavailable: {exception.Message}");
            return _profileId;
        }
    }

    private async Task<(bool Ok, T Value)> ProbeAsync<T>(
        string label,
        Func<byte, byte[]> request,
        Func<ReadOnlySpan<byte>, T> parse,
        List<string> errors,
        CancellationToken cancellationToken,
        List<Exception>? failures = null)
    {
        try
        {
            return (true, parse(await QueryAsync(request, $"read {label}", cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            failures?.Add(exception);
            errors.Add($"{label}: {exception.Message}");
            return (false, default!);
        }
    }

    private async Task TryRestoreAsync(Func<byte, byte[]> request, string label)
    {
        try
        {
            await QueryAsync(request, label, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"keyboard {label} failed: {exception.Message}");
        }
    }

    private Task<byte[]> QueryAsync(
        Func<byte, byte[]> request,
        string label,
        CancellationToken cancellationToken) =>
        QueryPreparedAsync(request(NextTransactionId()), label, cancellationToken);

    private async Task<byte[]> QueryPreparedAsync(
        byte[] report,
        string label,
        CancellationToken cancellationToken)
    {
        using var maintenance = RazerPeripheralFirmwareMaintenance.EnterEndpointOperation(_devicePath);
        _diagnostic?.Invoke(
            $"keyboard {label}: size={report[6]}, class=0x{report[7]:X2}, command=0x{report[8]:X2}");
        return _requestedProductId == 0
            ? await _transport.QueryPreparedAsync(
                _devicePath, report, _deviceWait, cancellationToken).ConfigureAwait(false)
            : await _transport.QueryPreparedForProductAsync(
                _devicePath, _requestedProductId, report, _deviceWait, cancellationToken).ConfigureAwait(false);
    }

    private byte NextTransactionId()
    {
        if (_transactionId >= 0x1F)
        {
            _transactionId = 0;
        }
        else
        {
            _transactionId++;
        }

        return _transactionId;
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException;
}
