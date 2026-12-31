using System.ComponentModel;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

/// <summary>
/// Protocol 25 gamepad settings. The device exposes a 91-byte feature report; report id
/// is 4 except for 0A57/0A74/0A7C, whose bundles declare 10. Every value is probed, so
/// a model that does not answer a command hides that row instead of receiving a guess.
/// </summary>
public sealed partial class RazerGamepadService
{
    public static readonly IReadOnlyDictionary<ushort, string> Products =
        new Dictionary<ushort, string>
        {
            [0x0A45] = "Razer Wolverine V3 Tournament Edition",
            [0x0A4C] = "Razer Wolverine V3 Pro",
            [0x0A57] = "Razer Wolverine V3 Pro PC",
            [0x0A5A] = "Razer Wolverine V3 TE PC",
            [0x0A74] = "Razer Wolverine V4 Pro",
            [0x0A7C] = "Razer Wolverine V4 Tournament Edition",
            [0x1025] = "Razer Wolverine V3 Pro Playstation",
            [0x1030] = "Razer Raiju V3 Pro Signature Edition",
            [0x1013] = "Razer Kitsune",
        };

    // The JS feature modules address the two sticks/triggers as control 1/2 and the
    // four motors as 5..8; the control-id list is diagnostic, not a replacement for
    // those fixed middleware handles.
    private static IReadOnlyList<byte> StickControlIds => RazerGamepadProtocol.StickIds;
    private static IReadOnlyList<byte> VibrationMotorIds => RazerGamepadProtocol.MotorIds;

    private readonly IRazerFeatureTransport _transport;
    private readonly string _devicePath;
    private readonly TimeSpan _deviceWait;
    private readonly Action<string>? _diagnostic;
    private readonly byte _reportId;
    private readonly ushort _productId;
    private readonly ushort _endpointProductId;
    private readonly RazerGamepadLink? _linkOverride;
    private RazerGamepadLink? _resolvedLink;
    private byte _transactionId = RazerGamepadProtocol.InitialTransaction;
    private byte _profileId;

    internal RazerGamepadService(
        IRazerFeatureTransport transport,
        string devicePath,
        TimeSpan deviceWait,
        Action<string>? diagnostic = null,
        ushort productId = 0,
        ushort endpointProductId = 0,
        RazerGamepadLink? link = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _devicePath = string.IsNullOrWhiteSpace(devicePath)
            ? throw new ArgumentException("A HID device path is required.", nameof(devicePath))
            : devicePath;
        _deviceWait = deviceWait;
        _diagnostic = diagnostic;
        _productId = RazerProductAliases.Canonical(productId);
        _endpointProductId = endpointProductId == 0 ? productId : endpointProductId;
        _linkOverride = link;
        _resolvedLink = link ?? LinkForEndpoint(_endpointProductId, _productId);
        _reportId = ReportIdFor(_productId);
        _profileId = SupportsSingleProfile(_productId) ? (byte)1 : (byte)0;
    }

    public static bool IsSupported(ushort productId) => Products.ContainsKey(RazerProductAliases.Canonical(productId));

    public static byte ReportIdFor(ushort productId) =>
        RazerGamepadProtocol.EndpointReportId(RazerProductAliases.Canonical(productId));

    public static bool SupportsBattery(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x0A4C or 0x0A57 or 0x0A74 or 0x1025 or 0x1030;

    public static bool UsesPlayStationButtonLabels(ushort productId) =>
        RazerProductAliases.Canonical(productId) is 0x1013 or 0x1025 or 0x1030;

    public static async Task<RazerGamepadConnection?> FindAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default) =>
        (await FindAllAsync(diagnostic, cancellationToken).ConfigureAwait(false)).FirstOrDefault();

    /// <summary>
    /// Every attached gamepad, one row per physical device. The previous first-only
    /// lookup hid the second controller when two were connected.
    /// </summary>
    public static async Task<IReadOnlyList<RazerGamepadConnection>> FindAllAsync(
        Action<string>? diagnostic = null,
        CancellationToken cancellationToken = default)
    {
        var interfaces = await WindowsHidDiscovery.FindVendorFeatureInterfacesAsync(
            0x1532,
            RazerFeatureReport.Length,
            cancellationToken).ConfigureAwait(false);

        var candidates = SelectCandidates(interfaces);
        if (candidates.Count == 0)
        {
            diagnostic?.Invoke(
                "gamepad found no admitted 91-byte interface; " +
                "enumerated=" + string.Join(",", interfaces.Select(item =>
                    $"{item.ProductId:X4}:required={ReportIdFor(item.ProductId)}:" +
                    $"featureIds={(item.FeatureReportIds is { } ids ? string.Join(",", ids.Order()) : "unknown")}")));
            return [];
        }

        diagnostic?.Invoke(
            "gamepad selected " + string.Join(", ", candidates.Select(item =>
                $"pid={item.ProductId:X4} requiredReportId={ReportIdFor(item.ProductId)} " +
                $"featureIds={(item.FeatureReportIds is { } ids ? string.Join(",", ids.Order()) : "unknown")} " +
                $"path={RazerFeatureTransport.DescribeDevicePath(item.DevicePath)} " +
                $"usage=0x{item.UsagePage:X4}:0x{item.Usage:X4} access={item.Access}")));
        return candidates
            .Select(CreateConnection)
            .ToArray();
    }

    internal static RazerGamepadConnection CreateConnection(
        WindowsHidDiscovery.HidInterfaceDescriptor item)
    {
        var canonical = RazerProductAliases.Canonical(item.ProductId);
        return new RazerGamepadConnection(
            item.DevicePath,
            canonical,
            Products[canonical],
            item.FeatureReportByteLength,
            item.ProductId,
            LinkForEndpoint(item.ProductId, canonical));
    }

    internal static int FeatureInterfaceEvidenceRank(
        WindowsHidDiscovery.HidInterfaceDescriptor item)
    {
        var required = ReportIdFor(item.ProductId);
        return item.FeatureReportIds?.Contains(required) == true ? 2
            : item.FeatureReportIds is null ? 1
            : 0;
    }

    internal static IReadOnlyList<WindowsHidDiscovery.HidInterfaceDescriptor> SelectCandidates(
        IEnumerable<WindowsHidDiscovery.HidInterfaceDescriptor> interfaces) =>
        interfaces
            .Where(item => IsSupported(item.ProductId))
            .Where(item => RazerHidDeviceCatalog.BuiltIn.Find(0x1532, item.ProductId) is null)
            .GroupBy(item => item.PhysicalDeviceKey, StringComparer.OrdinalIgnoreCase)
            .Select(group => group
                .OrderByDescending(FeatureInterfaceEvidenceRank)
                .ThenByDescending(item => item.Access == DeviceAccessState.Available)
                .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
                .First())
            .OrderBy(item => item.ProductId)
            .ThenBy(item => item.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();

    public async Task<int?> ReadBatteryPercentAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsBattery(_productId))
        {
            return null;
        }

        var battery = await TryReadAsync(
            "battery",
            RazerGamepadProtocol.CreateGetBatteryLevelRequest,
            RazerGamepadProtocol.ReadBatteryPercent,
            cancellationToken).ConfigureAwait(false);
        return battery.Ok ? battery.Value : null;
    }

    public async Task<RazerGamepadState> ReadStateAsync(CancellationToken cancellationToken = default)
    {
        var errors = new List<string>();
        _profileId = await TryReadAsync(
            "profile",
            RazerGamepadProtocol.CreateGetActiveProfileIdRequest,
            RazerGamepadProtocol.ReadActiveProfileId,
            cancellationToken).ConfigureAwait(false) is { Ok: true } profile
            ? profile.Value
            : (byte)0;
        if (_profileId == 0 && SupportsSingleProfile(_productId)) _profileId = 1;

        IReadOnlyList<byte> controlIds = [];
        try
        {
            controlIds = RazerGamepadProtocol.ReadControlIdList(
                await QueryAsync(
                    RazerGamepadProtocol.CreateGetControlIdListRequest,
                    "read control id list",
                    cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"gamepad control list unavailable: {exception.Message}");
        }

        IReadOnlyList<byte> buttonIds = [];
        try
        {
            buttonIds = RazerGamepadProtocol.ReadButtonIdList(
                await QueryAsync(
                    RazerGamepadProtocol.CreateGetButtonIdListRequest,
                    "read button id list",
                    cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"gamepad button list unavailable: {exception.Message}");
        }

        var sticks = new List<RazerGamepadStickState>();
        var triggers = new List<RazerGamepadTriggerState>();
        foreach (var controlId in StickControlIds)
        {
            sticks.Add(new RazerGamepadStickState(
                controlId,
                await TryReadAsync(
                    $"sensitivity {controlId}",
                    transaction => RazerGamepadProtocol.CreateGetSensitivityRequest(transaction, _profileId, controlId),
                    response => RazerGamepadProtocol.ReadSensitivity(response, controlId, _profileId),
                    cancellationToken).ConfigureAwait(false) is { Ok: true } sensitivity
                    ? sensitivity.Value
                    : null,
                await TryReadAsync(
                    $"zones {controlId}",
                    transaction => RazerGamepadProtocol.CreateGetZonesRequest(transaction, _profileId, controlId),
                    response => RazerGamepadProtocol.ReadZones(response, controlId, _profileId),
                    cancellationToken).ConfigureAwait(false) is { Ok: true } zones
                    ? zones.Value
                    : null,
                await TryReadAsync(
                    $"circularity {controlId}",
                    transaction => RazerGamepadProtocol.CreateGetCircularityRequest(transaction, _profileId, controlId),
                    response => (RazerGamepadCircularity)RazerGamepadProtocol.ReadCircularity(response, controlId, _profileId),
                    cancellationToken).ConfigureAwait(false) is { Ok: true } circularity
                    ? circularity.Value
                    : null));

            var range = await TryReadAsync(
                $"trigger range {controlId}",
                transaction => RazerGamepadProtocol.CreateGetTriggerRangeRequest(transaction, _profileId, controlId),
                response => RazerGamepadProtocol.ReadTriggerRange(response, controlId, _profileId),
                cancellationToken).ConfigureAwait(false);
            var mode = await TryReadAsync(
                $"trigger mode {controlId}",
                transaction => RazerGamepadProtocol.CreateGetTriggerModeRequest(transaction, _profileId, controlId),
                response => (RazerGamepadTriggerMode)RazerGamepadProtocol.ReadTriggerMode(response, controlId, _profileId),
                cancellationToken).ConfigureAwait(false);
            var digital = await TryReadAsync(
                $"digital trigger {controlId}",
                transaction => RazerGamepadProtocol.CreateGetDigitalTriggerRequest(transaction, _profileId, controlId),
                response => RazerGamepadProtocol.ReadDigitalTrigger(response, controlId, _profileId),
                cancellationToken).ConfigureAwait(false);
            triggers.Add(new RazerGamepadTriggerState(
                controlId,
                mode.Ok ? mode.Value : null,
                range.Ok ? range.Value.Item1 : null,
                range.Ok ? range.Value.Item2 : null,
                digital.Ok ? digital.Value : null));
        }

        var vibration = await TryReadAsync(
            "vibration scale",
            transaction => RazerGamepadProtocol.CreateGetVibrationScaleRequest(transaction, _profileId, VibrationMotorIds[0]),
            response => RazerGamepadProtocol.ReadVibrationScale(response, VibrationMotorIds[0], _profileId),
            cancellationToken).ConfigureAwait(false);
        var ignoreDPad = await TryReadAsync(
            "ignore d-pad diagonals",
            transaction => RazerGamepadProtocol.CreateGetIgnoreDPadDiagonalsRequest(transaction, _profileId),
            response => RazerGamepadProtocol.ReadIgnoreDPadDiagonals(response, _profileId) != 0,
            cancellationToken).ConfigureAwait(false);
        var socd = await TryReadAsync(
            "socd",
            transaction => RazerGamepadProtocol.CreateGetSocdRequest(transaction, _profileId),
            response => RazerGamepadProtocol.ReadSocdMode(response, _profileId),
            cancellationToken).ConfigureAwait(false);
        var adc = await TryReadAsync(
            "adc mask",
            RazerGamepadProtocol.CreateGetAdcMaskRequest,
            RazerGamepadProtocol.ReadAdcMask,
            cancellationToken).ConfigureAwait(false);
        var raw = await TryReadAsync(
            "raw input",
            RazerGamepadProtocol.CreateGetRawInputRequest,
            RazerGamepadProtocol.ReadRawInput,
            cancellationToken).ConfigureAwait(false);

        return new RazerGamepadState(
            _profileId,
            controlIds,
            buttonIds,
            sticks,
            triggers,
            vibration.Ok ? vibration.Value : null,
            ignoreDPad.Ok ? ignoreDPad.Value : null,
            socd.Ok ? socd.Value : null,
            adc.Ok ? adc.Value : null,
            raw.Ok ? raw.Value : null,
            errors);
    }

    /// <summary>Reads the Normal/Hypershift assignment of every button the device reports.</summary>
    public async Task<IReadOnlyList<RazerGamepadButtonAssignment>> ReadButtonAssignmentsAsync(
        RazerGamepadButtonMode mode = RazerGamepadButtonMode.Normal,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<byte> buttonIds;
        try
        {
            buttonIds = RazerGamepadProtocol.ReadButtonIdList(
                await QueryAsync(
                    RazerGamepadProtocol.CreateGetButtonIdListRequest,
                    "read button id list",
                    cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"gamepad button list unavailable: {exception.Message}");
            return [];
        }

        var assignments = new List<RazerGamepadButtonAssignment>();
        foreach (var buttonId in buttonIds)
        {
            try
            {
                var assignment = RazerGamepadProtocol.ReadButtonAssignment(
                    await QueryAsync(
                        transaction => RazerGamepadProtocol.CreateGetButtonAssignmentRequest(
                            transaction, _profileId, buttonId, mode),
                        $"read button {buttonId}",
                        cancellationToken).ConfigureAwait(false), _profileId, buttonId, mode);
                assignments.Add(assignment);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _diagnostic?.Invoke($"gamepad button {buttonId} unavailable: {exception.Message}");
            }
        }

        return assignments;
    }

    public Task SetSensitivityAsync(byte controlId, byte value, CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "sensitivity",
            (transaction, desired) => RazerGamepadProtocol.CreateSetSensitivityRequest(transaction, _profileId, controlId, desired),
            transaction => RazerGamepadProtocol.CreateGetSensitivityRequest(transaction, _profileId, controlId),
            response => RazerGamepadProtocol.ReadSensitivity(response, controlId, _profileId),
            value,
            cancellationToken);

    public Task SetZonesAsync(
        byte controlId,
        RazerGamepadZones zones,
        CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "zones",
            (transaction, desired) => RazerGamepadProtocol.CreateSetZonesRequest(transaction, _profileId, controlId, desired),
            transaction => RazerGamepadProtocol.CreateGetZonesRequest(transaction, _profileId, controlId),
            response => RazerGamepadProtocol.ReadZones(response, controlId, _profileId),
            zones,
            cancellationToken);

    public Task SetCircularityAsync(
        byte controlId,
        RazerGamepadCircularity circularity,
        CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "circularity",
            (transaction, desired) => RazerGamepadProtocol.CreateSetCircularityRequest(transaction, _profileId, controlId, desired),
            transaction => RazerGamepadProtocol.CreateGetCircularityRequest(transaction, _profileId, controlId),
            response => (RazerGamepadCircularity)RazerGamepadProtocol.ReadCircularity(response, controlId, _profileId),
            circularity,
            cancellationToken);

    public Task SetTriggerRangeAsync(
        byte controlId,
        byte start,
        byte end,
        CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "trigger range",
            (transaction, desired) => RazerGamepadProtocol.CreateSetTriggerRangeRequest(
                transaction, _profileId, controlId, desired.Item1, desired.Item2),
            transaction => RazerGamepadProtocol.CreateGetTriggerRangeRequest(transaction, _profileId, controlId),
            response => RazerGamepadProtocol.ReadTriggerRange(response, controlId, _profileId),
            (start, end),
            cancellationToken);

    public Task SetTriggerModeAsync(
        byte controlId,
        RazerGamepadTriggerMode mode,
        CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "trigger mode",
            (transaction, desired) => RazerGamepadProtocol.CreateSetTriggerModeRequest(
                transaction, _profileId, controlId, (byte)desired),
            transaction => RazerGamepadProtocol.CreateGetTriggerModeRequest(transaction, _profileId, controlId),
            response => (RazerGamepadTriggerMode)RazerGamepadProtocol.ReadTriggerMode(response, controlId, _profileId),
            mode,
            cancellationToken);

    public Task SetDigitalTriggerAsync(
        byte controlId,
        RazerGamepadDigitalTrigger trigger,
        CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "digital trigger",
            (transaction, desired) => RazerGamepadProtocol.CreateSetDigitalTriggerRequest(
                transaction, _profileId, controlId, desired),
            transaction => RazerGamepadProtocol.CreateGetDigitalTriggerRequest(transaction, _profileId, controlId),
            response => RazerGamepadProtocol.ReadDigitalTrigger(response, controlId, _profileId),
            trigger,
            cancellationToken);

    public Task SetIgnoreDPadDiagonalsAsync(bool enabled, CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "ignore d-pad diagonals",
            (transaction, desired) => RazerGamepadProtocol.CreateSetIgnoreDPadDiagonalsRequest(transaction, _profileId, desired),
            transaction => RazerGamepadProtocol.CreateGetIgnoreDPadDiagonalsRequest(transaction, _profileId),
            response => RazerGamepadProtocol.ReadIgnoreDPadDiagonals(response, _profileId) != 0,
            enabled,
            cancellationToken);

    public Task SetSocdAsync(RazerGamepadSocdMode mode, CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "socd",
            (transaction, desired) => RazerGamepadProtocol.CreateSetSocdRequest(transaction, _profileId, desired),
            transaction => RazerGamepadProtocol.CreateGetSocdRequest(transaction, _profileId),
            response => RazerGamepadProtocol.ReadSocdMode(response, _profileId),
            mode,
            cancellationToken);

    public Task SetAdcMaskAsync(ushort mask, CancellationToken cancellationToken = default) =>
        WriteVerifiedAsync(
            "adc mask",
            (transaction, desired) => RazerGamepadProtocol.CreateSetAdcMaskRequest(transaction, desired),
            RazerGamepadProtocol.CreateGetAdcMaskRequest,
            RazerGamepadProtocol.ReadAdcMask,
            mask,
            cancellationToken);

    public async Task<RazerGamepadButtonAssignment> ReadButtonAssignmentAsync(
        byte buttonId,
        RazerGamepadButtonMode mode = RazerGamepadButtonMode.Normal,
        CancellationToken cancellationToken = default) =>
        RazerGamepadProtocol.ReadButtonAssignment(
            await QueryAsync(
                transaction => RazerGamepadProtocol.CreateGetButtonAssignmentRequest(
                    transaction, _profileId, buttonId, mode),
                $"read button {buttonId}",
                cancellationToken).ConfigureAwait(false), _profileId, buttonId, mode);

    public async Task SetButtonAssignmentAsync(
        byte buttonId,
        RazerGamepadButtonMode mode,
        RazerGamepadFunctionData assignment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        if (assignment.Size > RazerGamepadProtocol.AssignmentDataLength ||
            assignment.Data.Length > RazerGamepadProtocol.AssignmentDataLength)
        {
            throw new ArgumentException($"Button-assignment data is limited to {RazerGamepadProtocol.AssignmentDataLength} bytes.", nameof(assignment));
        }

        RazerGamepadButtonAssignment? previous = null;
        try
        {
            previous = await ReadButtonAssignmentAsync(buttonId, mode, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"gamepad read button {buttonId} failed: {exception.Message}");
        }

        if (previous is not null && Matches(previous, assignment)) return;

        try
        {
            await WriteButtonAssignmentAsync(buttonId, mode, assignment, cancellationToken).ConfigureAwait(false);
            var actual = await ReadButtonAssignmentAsync(buttonId, mode, cancellationToken).ConfigureAwait(false);
            if (!Matches(actual, assignment))
            {
                throw new InvalidOperationException(
                    $"Button {buttonId} readback was {actual.Function}/{actual.DataSize}, " +
                    $"expected {assignment.Function}/{assignment.Size}.");
            }
        }
        catch
        {
            if (previous is not null)
            {
                try
                {
                    var restore = new RazerGamepadFunctionData(
                        previous.Function,
                        previous.DataSize,
                        previous.Data.ToArray());
                    await WriteButtonAssignmentAsync(buttonId, mode, restore, CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke($"gamepad restore button {buttonId} failed: {exception.Message}");
                }
            }

            throw;
        }
    }

    public async Task<RazerGamepadCalibration> ReadCalibrationAsync(
        RazerGamepadCalibrationControl control,
        CancellationToken cancellationToken = default) =>
        RazerGamepadProtocol.ReadCalibration(
            await QueryAsync(
                transaction => RazerGamepadProtocol.CreateGetCalibrationRequest(transaction, control),
                "read calibration",
                cancellationToken).ConfigureAwait(false));

    private async Task WriteVerifiedAsync<T>(
        string label,
        Func<byte, T, byte[]> setRequest,
        Func<byte, byte[]> getRequest,
        Func<ReadOnlySpan<byte>, T> parse,
        T desired,
        CancellationToken cancellationToken) where T : struct
    {
        var previous = await TryReadAsync(label, getRequest, parse, cancellationToken).ConfigureAwait(false);
        if (previous.Ok && EqualityComparer<T>.Default.Equals(previous.Value, desired)) return;

        try
        {
            await QueryAsync(transaction => setRequest(transaction, desired), $"set {label}", cancellationToken)
                .ConfigureAwait(false);
            var actual = parse(await QueryAsync(getRequest, $"read back {label}", cancellationToken).ConfigureAwait(false));
            if (!EqualityComparer<T>.Default.Equals(actual, desired))
            {
                throw new InvalidOperationException($"{label} readback was {actual}, expected {desired}.");
            }
        }
        catch
        {
            if (previous.Ok)
            {
                try
                {
                    await QueryAsync(
                        transaction => setRequest(transaction, previous.Value),
                        $"restore {label}",
                        CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke($"gamepad restore {label} failed: {exception.Message}");
                }
            }

            throw;
        }
    }

    private async Task<(bool Ok, T Value)> TryReadAsync<T>(
        string label,
        Func<byte, byte[]> request,
        Func<ReadOnlySpan<byte>, T> parse,
        CancellationToken cancellationToken) where T : struct
    {
        try
        {
            return (true, parse(await QueryAsync(request, $"read {label}", cancellationToken).ConfigureAwait(false)));
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"gamepad {label} unavailable: {exception.Message}");
            return (false, default);
        }
    }

    private async Task<byte[]> QueryAsync(
        Func<byte, byte[]> request,
        string label,
        CancellationToken cancellationToken)
    {
        var report = request(NextTransactionId());
        // The CRC starts at byte 3, so the per-product HID report id is outside it.
        report[0] = _reportId;
        _diagnostic?.Invoke(
            $"gamepad {label}: report={report[0]}, size={report[6]}, class=0x{report[7]:X2}, command=0x{report[8]:X2}");
        return await _transport.QueryPreparedAsync(
            _devicePath, report, _deviceWait, cancellationToken).ConfigureAwait(false);
    }

    private Task<byte[]> WriteButtonAssignmentAsync(
        byte buttonId,
        RazerGamepadButtonMode mode,
        RazerGamepadFunctionData assignment,
        CancellationToken cancellationToken) =>
        QueryAsync(
            transaction => RazerGamepadProtocol.CreateSetButtonAssignmentRequest(
                transaction, _profileId, buttonId, mode, assignment.Function,
                assignment.Size, assignment.Data),
            $"set button {buttonId}",
            cancellationToken);

    private static bool Matches(
        RazerGamepadButtonAssignment actual,
        RazerGamepadFunctionData expected) =>
        actual.Function == expected.Function &&
        actual.DataSize == expected.Size &&
        actual.Data.Take(actual.DataSize).SequenceEqual(expected.Data.Take(expected.Size));

    private byte NextTransactionId() => _transactionId = RazerGamepadProtocol.NextTransaction(_transactionId);

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException;
}
