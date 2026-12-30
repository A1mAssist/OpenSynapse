using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal sealed partial class ViperTelemetryReader
{
    private readonly RazerDeviceResolver _resolver;
    private readonly RazerCapabilityClient _client;

    public ViperTelemetryReader(RazerDeviceResolver resolver, RazerCapabilityClient client)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    public void ResetValidation() => _validatedViperButtonMappingsPath = null;

    public async ValueTask<byte> SetViperBatteryChemistryAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        byte chemistry,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(typeof(ViperBatteryChemistry), chemistry))
        {
            throw new ArgumentOutOfRangeException(nameof(chemistry));
        }

        var viper = _resolver.FindReadyDevice(devices, "viper-184")
            ?? throw new InvalidOperationException("The Viper control channel is unavailable.");
        await _client.QueryBuiltRequestAsync(
            viper,
            CapabilityIds.BatteryChemistrySet,
            ViperProduct184Protocol.CreateSetBatteryChemistryRequest(
                (ViperBatteryChemistry)chemistry),
            cancellationToken);
        return chemistry;
    }

    private delegate byte ViperObmByteParser(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request);

    private delegate byte[] ViperObmIdsParser(
        ReadOnlySpan<byte> response,
        ReadOnlySpan<byte> request);

    private static readonly byte ViperProduct184ProfileId = (byte)ViperProduct184Protocol.Model["profile"].Integer(1, 255);
    private static readonly byte[] ViperProduct184ButtonIds = ButtonIds("buttons", 8);
    private static readonly byte[] ViperProduct184MouseButtonCodes = ButtonIds("buttonCodes", 7);

    private static byte[] ButtonIds(string key, int count)
    {
        var field = ViperProduct184Protocol.Model[key];
        var ids = field.Array(count, count).Select(value => (byte)value.Integer(1, 255)).ToArray();
        if (!ids.SequenceEqual(ids.Distinct().Order()) ||
            key == "buttonCodes" && ids.Except(ViperProduct184ButtonIds).Any()) throw field.Error("invalid button IDs");
        return ids;
    }

    private readonly SemaphoreSlim _viperButtonMappingTransactionGate = new(1, 1);
    private string? _validatedViperButtonMappingsPath;

    public async ValueTask<IReadOnlyList<ViperButtonAssignment>> ReadViperButtonAssignmentsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        CancellationToken cancellationToken = default)
    {
        await _viperButtonMappingTransactionGate.WaitAsync(cancellationToken);
        try
        {
            ResetValidation();
            var viper = _resolver.FindReadyDevice(devices, "viper-184")
                ?? throw new InvalidOperationException("The Viper control channel is unavailable.");

            await ValidateViperProduct184MetadataAsync(viper, cancellationToken);
            var assignments = await ReadAllViperObmAssignmentsAsync(viper, cancellationToken);

            _validatedViperButtonMappingsPath = viper.Descriptor.Id;
            return assignments.Select(ToPublicAssignment).ToArray();
        }
        finally
        {
            _viperButtonMappingTransactionGate.Release();
        }
    }

    public async ValueTask<ViperButtonAssignment> SetViperButtonAssignmentAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        ViperButtonAssignment assignment,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignment);
        ArgumentNullException.ThrowIfNull(assignment.FunctionData);
        var requested = ToProtocolAssignment(assignment);
        await _viperButtonMappingTransactionGate.WaitAsync(cancellationToken);
        try
        {
            var viper = _resolver.FindReadyDevice(devices, "viper-184")
                ?? throw new InvalidOperationException("The Viper control channel is unavailable.");
            RazerCapabilityClient.EnsureValidated(
                _validatedViperButtonMappingsPath,
                viper.Descriptor.Id,
                "Read the current mouse profile, button IDs, and all 16 onboard mappings first.");

            var original = await ReadViperObmAssignmentAsync(
                viper, requested.ButtonId, requested.Mode, cancellationToken);
            if (AssignmentsEqual(original, requested))
            {
                return ToPublicAssignment(original);
            }

            var siblingMode = requested.Mode == ViperObmMappingMode.Normal
                ? ViperObmMappingMode.HyperShift
                : ViperObmMappingMode.Normal;
            var originalSibling = await ReadViperObmAssignmentAsync(
                viper, requested.ButtonId, siblingMode, cancellationToken);

            try
            {
                await WriteViperObmAssignmentAsync(viper, requested, cancellationToken);
                var actual = await ReadViperObmAssignmentAsync(
                    viper, requested.ButtonId, requested.Mode, cancellationToken);
                EnsureAssignmentsEqual(requested, actual, "target");

                var actualSibling = await ReadViperObmAssignmentAsync(
                    viper, requested.ButtonId, siblingMode, cancellationToken);
                EnsureAssignmentsEqual(originalSibling, actualSibling, "sibling-layer isolation");
                return ToPublicAssignment(actual);
            }
            catch (Exception exception) when (
                RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
            {
                var restorationError = await RestoreViperObmAssignmentAsync(
                    viper, original, originalSibling);
                if (restorationError is not null)
                {
                    _validatedViperButtonMappingsPath = null;
                }
                var message = "Viper onboard mapping update failed: " + exception.Message + " " +
                    (restorationError is null
                        ? "The original mapping and sibling layer were restored and verified by readback."
                        : "Original mapping restoration failed: " + restorationError + " Check the button mapping immediately.");
                if (exception is OperationCanceledException)
                {
                    throw new OperationCanceledException(message, exception, cancellationToken);
                }
                throw new InvalidOperationException(message, exception);
            }
        }
        finally
        {
            _viperButtonMappingTransactionGate.Release();
        }
    }

    public async ValueTask<IReadOnlyList<ViperButtonAssignment>> SetViperButtonAssignmentsAsync(
        IReadOnlyList<DeviceDescriptor> devices,
        IReadOnlyList<ViperButtonAssignment> assignments,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        var requested = ValidateViperButtonAssignmentBatch(assignments);

        await _viperButtonMappingTransactionGate.WaitAsync(cancellationToken);
        try
        {
            _validatedViperButtonMappingsPath = null;
            var viper = _resolver.FindReadyDevice(devices, "viper-184")
                ?? throw new InvalidOperationException("The Viper control channel is unavailable.");
            await ValidateViperProduct184MetadataAsync(viper, cancellationToken);

            var original = await ReadAllViperObmAssignmentsAsync(viper, cancellationToken);
            var originalByKey = original.ToDictionary(AssignmentKey);
            var attempted = new List<ViperObmAssignment>();
            try
            {
                foreach (var target in requested)
                {
                    var current = originalByKey[AssignmentKey(target)];
                    if (AssignmentsEqual(current, target))
                    {
                        continue;
                    }

                    attempted.Add(current);
                    await WriteViperObmAssignmentAsync(viper, target, cancellationToken);
                    var actual = await ReadViperObmAssignmentAsync(
                        viper, target.ButtonId, target.Mode, cancellationToken);
                    EnsureAssignmentsEqual(target, actual, "batch target");
                }

                var final = await ReadAllViperObmAssignmentsAsync(viper, cancellationToken);
                foreach (var target in requested)
                {
                    EnsureAssignmentsEqual(target, final.Single(item =>
                        AssignmentKey(item) == AssignmentKey(target)), "final batch");
                }
                _validatedViperButtonMappingsPath = viper.Descriptor.Id;
                return final.Select(ToPublicAssignment).ToArray();
            }
            catch (Exception exception) when (
                RazerCapabilityClient.IsExpectedHardwareException(exception) || exception is OperationCanceledException)
            {
                var restorationError = await RestoreViperObmAssignmentBatchAsync(
                    viper, original, attempted);
                if (restorationError is null)
                {
                    _validatedViperButtonMappingsPath = viper.Descriptor.Id;
                }

                var message = "Viper onboard mapping batch update failed: " + exception.Message + " " +
                    (restorationError is null
                        ? "The complete original mapping was restored and verified by readback."
                        : "Complete original mapping restoration failed: " + restorationError + " Check the mouse mappings immediately.");
                if (exception is OperationCanceledException)
                {
                    throw new OperationCanceledException(message, exception, cancellationToken);
                }
                throw new InvalidOperationException(message, exception);
            }
        }
        finally
        {
            _viperButtonMappingTransactionGate.Release();
        }
    }

    private async Task ValidateViperProduct184MetadataAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var maximumProfiles = await ReadViperObmByteAsync(
            device,
            CapabilityIds.ObmMaximumProfilesGet,
            ViperObmProtocol.CreateGetMaximumProfilesRequest(),
            ViperObmProtocol.ParseMaximumProfiles,
            cancellationToken);
        var profileCount = await ReadViperObmByteAsync(
            device,
            CapabilityIds.ObmProfileCountGet,
            ViperObmProtocol.CreateGetProfileCountRequest(),
            ViperObmProtocol.ParseProfileCount,
            cancellationToken);
        var profileIds = await ReadViperObmIdsAsync(
            device,
            CapabilityIds.ObmProfileIdsGet,
            ViperObmProtocol.CreateGetProfileIdsRequest(),
            ViperObmProtocol.ParseProfileIds,
            cancellationToken);
        var buttonIds = await ReadViperObmIdsAsync(
            device,
            CapabilityIds.ObmButtonIdsGet,
            ViperObmProtocol.CreateGetButtonIdsRequest(),
            ViperObmProtocol.ParseButtonIds,
            cancellationToken);

        if (maximumProfiles != 1 || profileCount != 1 ||
            !profileIds.SequenceEqual(new byte[] { ViperProduct184ProfileId }) ||
            !buttonIds.Order().SequenceEqual(ViperProduct184ButtonIds))
        {
            throw new InvalidOperationException(
                "Product 184 onboard metadata does not match the verified scope; mapping writes were rejected: " +
                $"max={maximumProfiles},count={profileCount}," +
                $"profiles={Convert.ToHexString(profileIds)},buttons={Convert.ToHexString(buttonIds)}.");
        }
    }

    private async Task<byte> ReadViperObmByteAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        byte[] builtRequest,
        ViperObmByteParser parser,
        CancellationToken cancellationToken)
    {
        var (request, response) = await QueryViperObmAsync(
            device, capabilityId, builtRequest, cancellationToken);
        return parser(response, request);
    }

    private async Task<byte[]> ReadViperObmIdsAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        byte[] builtRequest,
        ViperObmIdsParser parser,
        CancellationToken cancellationToken)
    {
        var (request, response) = await QueryViperObmAsync(
            device, capabilityId, builtRequest, cancellationToken);
        return parser(response, request);
    }

    private async Task<ViperObmAssignment> ReadViperObmAssignmentAsync(
        ResolvedRazerDevice device,
        byte buttonId,
        ViperObmMappingMode mode,
        CancellationToken cancellationToken)
    {
        var (request, response) = await QueryViperObmAsync(
            device,
            CapabilityIds.ObmAssignmentGet,
            ViperObmProtocol.CreateGetAssignmentRequest(ViperProduct184ProfileId, buttonId, mode),
            cancellationToken);
        return ViperObmProtocol.ParseAssignment(
            response, request, ViperProduct184ProfileId, buttonId, mode);
    }

    private async Task<IReadOnlyList<ViperObmAssignment>> ReadAllViperObmAssignmentsAsync(
        ResolvedRazerDevice device,
        CancellationToken cancellationToken)
    {
        var assignments = new List<ViperObmAssignment>(ViperProduct184ButtonIds.Length * 2);
        foreach (var buttonId in ViperProduct184ButtonIds)
        {
            assignments.Add(await ReadViperObmAssignmentAsync(
                device, buttonId, ViperObmMappingMode.Normal, cancellationToken));
            assignments.Add(await ReadViperObmAssignmentAsync(
                device, buttonId, ViperObmMappingMode.HyperShift, cancellationToken));
        }
        return assignments;
    }

    private async Task WriteViperObmAssignmentAsync(
        ResolvedRazerDevice device,
        ViperObmAssignment assignment,
        CancellationToken cancellationToken)
    {
        _ = await QueryViperObmAsync(
            device,
            CapabilityIds.ObmAssignmentSet,
            ViperObmProtocol.CreateSetAssignmentRequest(assignment),
            cancellationToken);
    }

    private async Task<(byte[] Request, byte[] Response)> QueryViperObmAsync(
        ResolvedRazerDevice device,
        string capabilityId,
        byte[] builtRequest,
        CancellationToken cancellationToken)
    {
        var request = RazerCapabilityClient.CreateConfiguredRequest(device, capabilityId, builtRequest);
        var response = await _client.QueryAsync(
            device,
            capabilityId,
            request.AsMemory(RazerFeatureReport.ArgumentsOffset, request[6]),
            cancellationToken,
            request[6]);
        return (request, response);
    }

    private async Task<string?> RestoreViperObmAssignmentAsync(
        ResolvedRazerDevice device,
        ViperObmAssignment original,
        ViperObmAssignment originalSibling)
    {
        var errors = new List<string>();
        try
        {
            await WriteViperObmAssignmentAsync(device, original, CancellationToken.None);
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add("Restore write failed: " + exception.Message);
        }

        try
        {
            var restored = await ReadViperObmAssignmentAsync(
                device, original.ButtonId, original.Mode, CancellationToken.None);
            EnsureAssignmentsEqual(original, restored, "restored target layer");
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add("Restored target-layer readback failed: " + exception.Message);
        }

        try
        {
            var sibling = await ReadViperObmAssignmentAsync(
                device, originalSibling.ButtonId, originalSibling.Mode, CancellationToken.None);
            EnsureAssignmentsEqual(originalSibling, sibling, "restored sibling-layer isolation");
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add("Sibling-layer readback failed: " + exception.Message);
        }

        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    private async Task<string?> RestoreViperObmAssignmentBatchAsync(
        ResolvedRazerDevice device,
        IReadOnlyList<ViperObmAssignment> original,
        IReadOnlyList<ViperObmAssignment> attempted)
    {
        var errors = new List<string>();
        foreach (var assignment in attempted.Reverse())
        {
            try
            {
                await WriteViperObmAssignmentAsync(device, assignment, CancellationToken.None);
            }
            catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
            {
                errors.Add($"Restore write for {FormatAssignment(assignment)} failed: {exception.Message}");
            }
        }

        try
        {
            var restored = await ReadAllViperObmAssignmentsAsync(device, CancellationToken.None);
            var restoredByKey = restored.ToDictionary(AssignmentKey);
            foreach (var expected in original)
            {
                EnsureAssignmentsEqual(
                    expected,
                    restoredByKey[AssignmentKey(expected)],
                    "batch restore");
            }
        }
        catch (Exception exception) when (RazerCapabilityClient.IsExpectedHardwareException(exception))
        {
            errors.Add("Complete restore readback failed: " + exception.Message);
        }


        return errors.Count == 0 ? null : string.Join(" ", errors);
    }

    internal static IReadOnlyList<ViperObmAssignment> ValidateViperButtonAssignmentBatch(
        IReadOnlyList<ViperButtonAssignment> assignments)
    {
        ArgumentNullException.ThrowIfNull(assignments);
        if (assignments.Count != ViperProduct184ButtonIds.Length * 2)
        {
            throw new ArgumentException("A Product 184 mapping batch must contain exactly 16 records.", nameof(assignments));
        }

        var converted = new List<ViperObmAssignment>(assignments.Count);
        var skipped = new HashSet<(byte ButtonId, ViperObmMappingMode Mode)>();
        foreach (var assignment in assignments)
        {
            ArgumentNullException.ThrowIfNull(assignment);
            ArgumentNullException.ThrowIfNull(assignment.FunctionData);
            try
            {
                converted.Add(ToProtocolAssignment(assignment));
            }
            catch (NotSupportedException)
            {
                // The device owns a binding this build cannot express. Leave that row
                // untouched instead of failing the whole batch.
                skipped.Add((assignment.ButtonId, assignment.Layer switch
                {
                    ViperButtonMappingLayer.Normal => ViperObmMappingMode.Normal,
                    ViperButtonMappingLayer.HyperShift => ViperObmMappingMode.HyperShift,
                    _ => throw new ArgumentOutOfRangeException(
                        nameof(assignments), "Unknown Viper mapping layer."),
                }));
            }
        }
        var keys = converted.Select(AssignmentKey).Concat(skipped).ToHashSet();
        if (keys.Count != converted.Count + skipped.Count ||
            keys.Count != assignments.Count ||
            ViperProduct184ButtonIds.Any(buttonId =>
                !keys.Contains((buttonId, ViperObmMappingMode.Normal)) ||
                !keys.Contains((buttonId, ViperObmMappingMode.HyperShift))))
        {
            throw new ArgumentException(
                "A Product 184 mapping batch must contain one unique normal-layer and HyperShift-layer record for each button.",
                nameof(assignments));
        }

        return converted
            .OrderBy(item => Array.IndexOf(ViperProduct184ButtonIds, item.ButtonId))
            .ThenBy(item => item.Mode)
            .ToArray();
    }

    private static ViperObmAssignment ToProtocolAssignment(ViperButtonAssignment assignment)
    {
        if (assignment.ProfileId != ViperProduct184ProfileId)
        {
            throw new ArgumentOutOfRangeException(nameof(assignment), "Product 184 supports Profile 1 only.");
        }
        if (!ViperProduct184ButtonIds.Contains(assignment.ButtonId))
        {
            throw new ArgumentOutOfRangeException(
                nameof(assignment),
                $"Product 184 does not define button ID {assignment.ButtonId}.");
        }

        var mode = assignment.Layer switch
        {
            ViperButtonMappingLayer.Normal => ViperObmMappingMode.Normal,
            ViperButtonMappingLayer.HyperShift => ViperObmMappingMode.HyperShift,
            _ => throw new ArgumentOutOfRangeException(nameof(assignment), "Unknown Viper mapping layer."),
        };
        var function = assignment.Function switch
        {
            ViperButtonMappingFunction.Off => ViperObmFunctionId.Off,
            ViperButtonMappingFunction.MouseButton => ViperObmFunctionId.ButtonCode,
            ViperButtonMappingFunction.KeyboardKey => ViperObmFunctionId.KeyCode,
            ViperButtonMappingFunction.MacroTypeI => ViperObmFunctionId.MacroTypeI,
            ViperButtonMappingFunction.MacroTypeII => ViperObmFunctionId.MacroTypeII,
            ViperButtonMappingFunction.MacroTypeIII => ViperObmFunctionId.MacroTypeIII,
            ViperButtonMappingFunction.Dpi => ViperObmFunctionId.Dpi,
            ViperButtonMappingFunction.Profile => ViperObmFunctionId.Profile,
            ViperButtonMappingFunction.Power => ViperObmFunctionId.PowerKeys,
            ViperButtonMappingFunction.MediaKey => ViperObmFunctionId.MediaKeys,
            ViperButtonMappingFunction.DoubleClick => ViperObmFunctionId.DoubleClick,
            ViperButtonMappingFunction.HyperShift => ViperObmFunctionId.ModeButtonKey,
            ViperButtonMappingFunction.KeyboardTurbo => ViperObmFunctionId.TurboModeKey,
            ViperButtonMappingFunction.MouseTurbo => ViperObmFunctionId.TurboModeButton,
            ViperButtonMappingFunction.MacroTypeIV => ViperObmFunctionId.MacroTypeIV,
            ViperButtonMappingFunction.RazerKey => ViperObmFunctionId.RazerKey,
            ViperButtonMappingFunction.ScrollWheelMode => ViperObmFunctionId.ScrollWheelMode,
            ViperButtonMappingFunction.WindowsShortcut => ViperObmFunctionId.WindowsShortcutsKey,
            ViperButtonMappingFunction.Perfect180 => ViperObmFunctionId.Perfect180,
            _ => throw new NotSupportedException("Product 184 does not support this mapping function."),
        };
        var snapshot = new ViperObmAssignment(
            assignment.ProfileId,
            assignment.ButtonId,
            mode,
            function,
            assignment.FunctionData.ToArray());

        // Reuse the source-backed Product 184 payload validator before any HID read or write.
        try
        {
            _ = ViperObmProtocol.CreateSetAssignmentRequest(snapshot);
        }
        catch (ArgumentException exception)
        {
            throw new NotSupportedException(
                "This Product 184 mapping payload is not exposed by the verified mapping engine.",
                exception);
        }
        // Bundle-aligned: the payloads come from the 00B8 middleware mapping engine.
        // Write/readback/restore is exercised for every assignment, but these types
        // have not been individually confirmed against hardware.
        var bundleAligned = snapshot.Function switch
        {
            ViperObmFunctionId.Off => true,
            ViperObmFunctionId.ButtonCode =>
                ViperProduct184MouseButtonCodes.Contains(snapshot.FunctionData[0]),
            ViperObmFunctionId.KeyCode => true,
            ViperObmFunctionId.MacroTypeI or ViperObmFunctionId.MacroTypeII or
                ViperObmFunctionId.MacroTypeIII or ViperObmFunctionId.MacroTypeIV => true,
            ViperObmFunctionId.Dpi => true,
            ViperObmFunctionId.Profile => true,
            ViperObmFunctionId.PowerKeys => true,
            ViperObmFunctionId.MediaKeys => true,
            ViperObmFunctionId.DoubleClick => true,
            ViperObmFunctionId.ModeButtonKey => true,
            ViperObmFunctionId.TurboModeKey => true,
            ViperObmFunctionId.TurboModeButton => true,
            ViperObmFunctionId.RazerKey => true,
            ViperObmFunctionId.ScrollWheelMode => true,
            ViperObmFunctionId.WindowsShortcutsKey => true,
            ViperObmFunctionId.Perfect180 => true,
            _ => false,
        };
        if (!bundleAligned)
        {
            throw new NotSupportedException(
                "This Product 184 mapping type is not exposed by the verified mapping engine.");
        }
        return snapshot;
    }

    private static ViperButtonAssignment ToPublicAssignment(ViperObmAssignment assignment) =>
        new(
            assignment.ProfileId,
            assignment.ButtonId,
            assignment.Mode switch
            {
                ViperObmMappingMode.Normal => ViperButtonMappingLayer.Normal,
                ViperObmMappingMode.HyperShift => ViperButtonMappingLayer.HyperShift,
                _ => throw new InvalidOperationException("The device returned an unknown Viper mapping layer."),
            },
            assignment.Function switch
            {
                ViperObmFunctionId.Off => ViperButtonMappingFunction.Off,
                ViperObmFunctionId.ButtonCode => ViperButtonMappingFunction.MouseButton,
                ViperObmFunctionId.KeyCode => ViperButtonMappingFunction.KeyboardKey,
                ViperObmFunctionId.MacroTypeI => ViperButtonMappingFunction.MacroTypeI,
                ViperObmFunctionId.MacroTypeII => ViperButtonMappingFunction.MacroTypeII,
                ViperObmFunctionId.MacroTypeIII => ViperButtonMappingFunction.MacroTypeIII,
                ViperObmFunctionId.Dpi => ViperButtonMappingFunction.Dpi,
                ViperObmFunctionId.Profile => ViperButtonMappingFunction.Profile,
                ViperObmFunctionId.PowerKeys => ViperButtonMappingFunction.Power,
                ViperObmFunctionId.MediaKeys => ViperButtonMappingFunction.MediaKey,
                ViperObmFunctionId.DoubleClick => ViperButtonMappingFunction.DoubleClick,
                ViperObmFunctionId.ModeButtonKey => ViperButtonMappingFunction.HyperShift,
                ViperObmFunctionId.TurboModeKey => ViperButtonMappingFunction.KeyboardTurbo,
                ViperObmFunctionId.TurboModeButton => ViperButtonMappingFunction.MouseTurbo,
                ViperObmFunctionId.MacroTypeIV => ViperButtonMappingFunction.MacroTypeIV,
                ViperObmFunctionId.RazerKey => ViperButtonMappingFunction.RazerKey,
                ViperObmFunctionId.ScrollWheelMode => ViperButtonMappingFunction.ScrollWheelMode,
                ViperObmFunctionId.WindowsShortcutsKey => ViperButtonMappingFunction.WindowsShortcut,
                ViperObmFunctionId.Perfect180 => ViperButtonMappingFunction.Perfect180,
                // Unknown ids stay raw so the row renders as "Function NN" instead of
                // failing every other mapping on the device.
                _ => (ViperButtonMappingFunction)(byte)assignment.Function,
            },
            assignment.FunctionData.ToArray());

    private static bool AssignmentsEqual(ViperObmAssignment left, ViperObmAssignment right) =>
        left.ProfileId == right.ProfileId &&
        left.ButtonId == right.ButtonId &&
        left.Mode == right.Mode &&
        left.Function == right.Function &&
        left.FunctionData.SequenceEqual(right.FunctionData);

    private static (byte ButtonId, ViperObmMappingMode Mode) AssignmentKey(
        ViperObmAssignment assignment) => (assignment.ButtonId, assignment.Mode);

    private static void EnsureAssignmentsEqual(
        ViperObmAssignment expected,
        ViperObmAssignment actual,
        string phase)
    {
        if (!AssignmentsEqual(expected, actual))
        {
            throw new InvalidOperationException(
                $"{phase} mapping readback mismatch: wrote {FormatAssignment(expected)}, " +
                $"read {FormatAssignment(actual)}.");
        }
    }

    private static string FormatAssignment(ViperObmAssignment assignment) =>
        $"profile={assignment.ProfileId},button={assignment.ButtonId},mode={assignment.Mode}," +
        $"function={assignment.Function},data={Convert.ToHexString(assignment.FunctionData.ToArray())}";
}

