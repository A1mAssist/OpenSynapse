using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>One button assignment as the shared mapping model sees it.</summary>
public sealed record RazerMappingAssignment(byte FunctionId, IReadOnlyList<byte> Data)
{
    public RazerAnalogActuation? Actuation { get; init; }
}

/// <summary>
/// HID and BLE mapping share rows, actions and read-back rules; only the transport
/// differs. The two adapters below keep protocol constants out of the view model.
/// </summary>
public interface IRazerMappingTransport
{
    bool SupportsHyperShift => true;

    Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> GetActuationsAsync(
        IReadOnlyList<byte> buttons, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<byte, RazerAnalogActuation>>(new Dictionary<byte, RazerAnalogActuation>());

    Task SetActuationAsync(byte button, byte mode, RazerAnalogActuation actuation,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This transport has no analog actuation control."));

    Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Supplies the product bundle's key list when firmware has no enumeration
    /// command. Only multi-key table transports consume this fallback.
    /// </summary>
    void UseFallbackButtonIds(IReadOnlyList<byte> buttonIds) { }

    /// <summary>
    /// Rows that live in a second firmware table (the 02CF volume dial's
    /// rotation). Empty when the device or transport has no such inputs.
    /// </summary>
    Task<IReadOnlyList<byte>> GetAdditionalButtonIdsAsync(
        byte mode,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<byte>>([]);

    Task<RazerMappingAssignment> GetAssignmentAsync(
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads a whole layer at once when the device supports a batched table.
    /// Null means the caller keeps its per-key reads.
    /// </summary>
    Task<IReadOnlyDictionary<byte, RazerMappingAssignment>?> GetAssignmentsAsync(
        IReadOnlyList<byte> buttonIds,
        byte mode,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<byte, RazerMappingAssignment>?>(null);

    Task SetAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Holds the firmware mapping mode across a whole page read or save. Transports that
    /// do not switch modes simply run the action.
    /// </summary>
    Task RunInMappingModeAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default,
        bool forWrite = false) =>
        action(cancellationToken);

    /// <summary>
    /// Remembers that this transport's mapping table is unavailable for the session.
    /// Automatic refreshes then fail fast instead of re-entering driver mode.
    /// </summary>
    void MarkMappingUnavailable() { }

    /// <summary>Clears the session cache before an explicit user read.</summary>
    void ClearMappingUnavailable() { }

    /// <summary>
    /// True when the mapping table lives in an onboard slot that can be selected again
    /// during profile replay. Single-slot transports leave mappings unbound.
    /// </summary>
    bool SupportsMappingProfileSlots => false;

    /// <summary>Host keymaps exist only on products whose original bundle defines them.</summary>
    bool SupportsKeymaps => false;

    Task<RazerKeypadKeymapSet?> GetKeymapsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<RazerKeypadKeymapSet?>(null);

    Task<RazerKeypadKeymapInfo> AddKeymapAsync(string? name, CancellationToken cancellationToken = default) =>
        Task.FromException<RazerKeypadKeymapInfo>(new NotSupportedException("This transport has no keymaps."));

    Task SelectKeymapAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This transport has no keymaps."));

    Task RenameKeymapAsync(string id, string name, CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This transport has no keymaps."));

    Task<string> RemoveKeymapAsync(string id, CancellationToken cancellationToken = default) =>
        Task.FromException<string>(new NotSupportedException("This transport has no keymaps."));

    Task ReplaceGamepadBindingsAsync(
        string keymapId,
        IReadOnlyList<RazerKeypadGamepadBinding> bindings,
        CancellationToken cancellationToken = default) =>
        Task.FromException(new NotSupportedException("This transport has no continuous gamepad mappings."));

    /// <summary>Reads the active mapping slot; only called when slots are supported.</summary>
    Task<byte?> GetActiveMappingProfileIdAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<byte?>(null);

    async Task RunInMappingProfileAsync(byte slot, Func<CancellationToken, Task> action, CancellationToken token)
    {
        if (await GetActiveMappingProfileIdAsync(token) != slot)
            throw new InvalidOperationException("The keyboard profile changed before accessing its mappings.");
        await action(token);
        if (await GetActiveMappingProfileIdAsync(token) != slot)
            throw new InvalidOperationException("The keyboard profile changed while reading its mappings.");
    }

    /// <summary>Reuse the discovery result for key layouts without probing inside a mapping session.</summary>
    int? KnownEditionId => null;

    Task<int?> ReadEditionAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(KnownEditionId);
}

public sealed class RazerHidMappingTransport(
    RazerHidDeviceService service,
    RazerHidDeviceConnection connection) : IRazerMappingTransport
{
    public bool SupportsHyperShift =>
        OpenSynapse.Windows.Protocols.RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is null;

    public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default) =>
        service.GetMappingButtonIdsAsync(connection, cancellationToken);

    public Task<IReadOnlyList<byte>> GetAdditionalButtonIdsAsync(
        byte mode,
        CancellationToken cancellationToken = default) =>
        SupportsHyperShift ? service.GetDialButtonIdsAsync(connection, mode, cancellationToken)
            : Task.FromResult<IReadOnlyList<byte>>([]);

    public async Task<RazerMappingAssignment> GetAssignmentAsync(
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default)
        => Describe(await service.GetButtonAssignmentAsync(
            connection, buttonId, mode, cancellationToken).ConfigureAwait(false));

    public async Task<IReadOnlyDictionary<byte, RazerMappingAssignment>?> GetAssignmentsAsync(
        IReadOnlyList<byte> buttonIds,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        var assignments = await service.GetButtonAssignmentsAsync(
            connection, buttonIds, mode, cancellationToken).ConfigureAwait(false);
        return assignments?.ToDictionary(pair => pair.Key, pair => Describe(pair.Value));
    }

    private RazerMappingAssignment Describe(
        OpenSynapse.Windows.Protocols.RazerHidButtonAssignment assignment)
    {
        var buttonId = assignment.ButtonId;
        var actuation = RazerHidDeviceService.IsAnalogMappingKey(connection.Definition.ProductId, buttonId)
            ? connection.Definition.ProductId == 0x0244
                ? assignment.Actuation ?? new RazerAnalogActuation(16, 16)
                : connection.Definition.ProductId is 0x0266 or 0x0282
                    ? new RazerAnalogActuation(assignment.ThresholdL, assignment.ThresholdH) : (RazerAnalogActuation?)null
            : null;
        return new(assignment.FunctionId, assignment.Data) { Actuation = actuation };
    }

    public Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> GetActuationsAsync(
        IReadOnlyList<byte> buttons, CancellationToken cancellationToken = default) =>
        service.GetMappingActuationsAsync(connection, buttons, cancellationToken);

    public Task SetActuationAsync(byte button, byte mode, RazerAnalogActuation actuation,
        CancellationToken cancellationToken = default) =>
        service.SetMappingActuationAsync(connection, button, mode, actuation, cancellationToken,
            mirrorActiveSlot: true);

    public Task SetAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default) =>
        service.SetButtonAssignmentAsync(
            connection, buttonId, mode, functionId, data, cancellationToken);

    public Task RunInMappingModeAsync(
        Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default,
        bool forWrite = false) =>
        !forWrite && service.IsMappingUnavailable(connection)
            ? action(cancellationToken)
            : service.RunMappingModeSessionAsync(
                connection, action, cancellationToken, forWrite, pinMappingSlot: forWrite ||
                    RazerHidDeviceService.UsesOnboardProfilePointer(connection.Definition.ProductId));

    public void MarkMappingUnavailable() => service.MarkMappingUnavailable(connection);

    public void ClearMappingUnavailable() => service.ClearMappingUnavailable(connection);

    public bool SupportsMappingProfileSlots => RazerHidDeviceService.SupportsKeyboardMappingSlots(connection);

    public bool SupportsKeymaps =>
        connection.Definition.ProductId == RazerKeypadInputCatalog.ProductId &&
        RazerHidDeviceService.UsesHostKeypadMapping(connection);

    public async Task<RazerKeypadKeymapSet?> GetKeymapsAsync(CancellationToken cancellationToken = default) =>
        SupportsKeymaps
            ? await service.GetKeypadKeymapSetAsync(connection, cancellationToken).ConfigureAwait(false)
            : null;

    public Task<RazerKeypadKeymapInfo> AddKeymapAsync(
        string? name, CancellationToken cancellationToken = default) =>
        service.AddKeypadKeymapAsync(connection, name, cancellationToken);

    public Task SelectKeymapAsync(string id, CancellationToken cancellationToken = default) =>
        service.SelectKeypadKeymapAsync(connection, id, cancellationToken);

    public Task RenameKeymapAsync(
        string id, string name, CancellationToken cancellationToken = default) =>
        service.RenameKeypadKeymapAsync(connection, id, name, cancellationToken);

    public Task<string> RemoveKeymapAsync(string id, CancellationToken cancellationToken = default) =>
        service.RemoveKeypadKeymapAsync(connection, id, cancellationToken);

    public Task ReplaceGamepadBindingsAsync(
        string keymapId,
        IReadOnlyList<RazerKeypadGamepadBinding> bindings,
        CancellationToken cancellationToken = default) =>
        service.ReplaceKeypadGamepadBindingsAsync(connection, keymapId, bindings, cancellationToken);

    public Task RunInMappingProfileAsync(byte slot, Func<CancellationToken, Task> action, CancellationToken token) =>
        service.RunInKeyboardMappingSlotAsync(connection, slot, action, token);

    public async Task<byte?> GetActiveMappingProfileIdAsync(CancellationToken cancellationToken = default)
    {
        if (!SupportsMappingProfileSlots) return null;
        return await service.RunExclusiveAsync(connection, async token =>
        {
            var profileId = await service.GetActiveOnboardProfileIdAsync(connection, token).ConfigureAwait(false);
            return profileId == 0 ? null : (byte?)profileId;
        }, cancellationToken).ConfigureAwait(false);
    }

    public int? KnownEditionId => connection.EditionId;

    public Task<int?> ReadEditionAsync(CancellationToken cancellationToken = default) =>
        SupportsHyperShift ? service.GetEditionIdAsync(connection, cancellationToken)
            : Task.FromResult<int?>(null);
}

public sealed class RazerBleMappingTransport(RazerBleDeviceService service) : IRazerMappingTransport
{
    public bool SupportsHyperShift => !service.IsKeyboard;

    public int? KnownEditionId => service.EditionId;

    public Task RunInMappingModeAsync(Func<CancellationToken, Task> action,
        CancellationToken cancellationToken = default, bool forWrite = false) =>
        service.RunMappingModeSessionAsync(action, cancellationToken);

    public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default) =>
        service.GetMappingButtonIdsAsync(cancellationToken);

    public async Task<RazerMappingAssignment> GetAssignmentAsync(
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        var assignment = await service.GetButtonAssignmentAsync(
            buttonId, mode, cancellationToken).ConfigureAwait(false);
        return new(assignment.FunctionId, assignment.Data);
    }

    public Task SetAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default) =>
        service.SetButtonAssignmentAsync(
            buttonId, mode, functionId, data.ToArray(), cancellationToken);
}


/// <summary>
/// Product 184 keeps one profile and two layers. The Viper reader returns all sixteen
/// records at once, so this adapter caches them for the shared row model and writes one
/// assignment at a time through the same read/backup/readback path the native page used.
/// </summary>
public sealed class RazerViperMappingTransport(
    IRazerDeviceTelemetryReader reader,
    Func<IReadOnlyList<DeviceDescriptor>> devices) : IRazerMappingTransport
{
    private const byte ProfileId = 1;
    private readonly Dictionary<(byte ButtonId, byte Mode), ViperButtonAssignment> _assignments = [];

    public async Task<IReadOnlyList<byte>> GetButtonIdsAsync(
        CancellationToken cancellationToken = default)
    {
        var all = await reader.ReadViperButtonAssignmentsAsync(devices(), cancellationToken)
            .ConfigureAwait(false);
        _assignments.Clear();
        foreach (var assignment in all)
        {
            _assignments[(assignment.ButtonId, (byte)assignment.Layer)] = assignment;
        }

        return all
            .Select(assignment => assignment.ButtonId)
            .Distinct()
            .OrderBy(id => id)
            .ToArray();
    }

    public Task<RazerMappingAssignment> GetAssignmentAsync(
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_assignments.TryGetValue((buttonId, mode), out var assignment))
        {
            throw new InvalidOperationException(
                $"The Viper did not return button {buttonId} layer {mode}.");
        }

        return Task.FromResult(new RazerMappingAssignment(
            (byte)assignment.Function,
            assignment.FunctionData));
    }

    public async Task SetAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default)
    {
        var requested = new ViperButtonAssignment(
            ProfileId,
            buttonId,
            (ViperButtonMappingLayer)mode,
            (ViperButtonMappingFunction)functionId,
            data.ToArray());
        var actual = await reader.SetViperButtonAssignmentAsync(
            devices(), requested, cancellationToken).ConfigureAwait(false);
        _assignments[(buttonId, mode)] = actual;
    }
}


/// <summary>
/// The standalone keyboard service owns protocol 25/30 frames and the onboard macro page.
/// This adapter adds the same shared mapping row contract without creating a second
/// keyboard-specific action model.
/// </summary>
public sealed class RazerKeyboardMappingTransport(RazerKeyboardService service, Func<byte?>? loadedSlot = null,
    Func<bool>? canWrite = null) : IRazerMappingTransport
{
    internal bool HasDedicatedMacroKeys => service.MacroKeys.Count > 0;

    public Task<IReadOnlyDictionary<byte, RazerAnalogActuation>> GetActuationsAsync(
        IReadOnlyList<byte> buttons, CancellationToken cancellationToken = default) =>
        service.GetMappingActuationsAsync(buttons, cancellationToken);

    public async Task SetActuationAsync(byte button, byte mode, RazerAnalogActuation actuation,
        CancellationToken cancellationToken = default)
    {
        var slot = RequireLoadedSlot();
        if (slot is not null && await service.ResolveActiveProfileIdAsync(cancellationToken) != slot)
            throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
        RequireLoadedSlot();
        await service.SetMappingActuationAsync(button, mode, actuation, cancellationToken, slot);
    }

    public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default) =>
        service.GetMappingButtonIdsAsync(cancellationToken);

    public void UseFallbackButtonIds(IReadOnlyList<byte> buttonIds) =>
        service.SetMappingFallbackButtonIds(buttonIds);

    public async Task<RazerMappingAssignment> GetAssignmentAsync(
        byte buttonId,
        byte mode,
        CancellationToken cancellationToken = default)
    {
        var assignment = await service.GetMappingAssignmentAsync(
            buttonId, mode, cancellationToken).ConfigureAwait(false);
        return new(assignment.FunctionId, assignment.Data);
    }

    public Task SetAssignmentAsync(
        byte buttonId,
        byte mode,
        byte functionId,
        IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default) =>
        service.SetMappingAssignmentAsync(
            buttonId, mode, functionId, data.ToArray(), cancellationToken, RequireLoadedSlot());

    private byte? RequireLoadedSlot()
    {
        if (canWrite?.Invoke() == false) throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
        return loadedSlot is null ? null : loadedSlot() ??
            throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
    }
}
