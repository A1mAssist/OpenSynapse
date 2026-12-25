using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

// The editor stages a whole layer locally. No hardware assignment command is valid on this transport.
internal sealed class RazerHostKeyboardTransport(RazerHidDeviceService service, RazerHidDeviceConnection connection,
    Func<ProfileDefinition>? getProfile, Func<CancellationToken, Task<bool>>? saveProfile) : IRazerMappingTransport
{
    private readonly ushort _product = connection.Definition.ProductId;
    private readonly string _key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
    private readonly Dictionary<(byte, byte), RazerMappingAssignment> _table = [];
    private ProfileDefinition? _profile;
    private List<ButtonMappingProfile>? _loaded;
    public int? KnownEditionId => connection.EditionId;

    public Task<IReadOnlyList<byte>> GetButtonIdsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _profile = getProfile?.Invoke();
        _loaded = _profile?.Devices.GetValueOrDefault(_key)?.Keyboard.HostButtonMappings;
        _table.Clear();
        foreach (var item in RazerHostKeyboard.Assignments(_product, _loaded ?? []))
            _table[(item.ButtonId, item.Mode)] = new(item.FunctionId, item.Data);
        return Task.FromResult(RazerHostKeyboardCatalog.GetButtonIds(_product));
    }

    public Task<RazerMappingAssignment> GetAssignmentAsync(byte buttonId, byte mode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_table.TryGetValue((buttonId, mode), out var current)) return Task.FromResult(current);
        var original = RazerHostKeyboardCatalog.DefaultAssignment(_product, buttonId, mode);
        return Task.FromResult(new RazerMappingAssignment(original.FunctionId, original.Data));
    }

    public Task SetAssignmentAsync(byte buttonId, byte mode, byte functionId, IReadOnlyList<byte> data,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        RazerHostKeyboard.Validate(_product, new(buttonId, mode, functionId, data));
        _table[(buttonId, mode)] = new(functionId, data.ToArray());
        return Task.CompletedTask;
    }

    internal async Task PreflightAsync(CancellationToken token)
    {
        try { await RazerHostKeyboard.RequireFilterAsync(connection, token); }
        catch (RazerKeypadMappingUnavailableException e)
        {
            throw new InvalidOperationException(AppStrings.Text(e.Reason == RazerKeypadMappingUnavailableReason.RecoveryMissing
                ? "KeyboardSoftwareRecoveryMissing" : "KeyboardSoftwareDriverMissing"), e);
        }
    }

    internal static async Task RestoreBindingAsync(RazerHidDeviceService service, RazerHidDeviceConnection connection,
        ProfileDefinition profile, MacroSoftwareBinding binding, List<Func<Task>> undo, CancellationToken token,
        bool isEffective = true)
    {
        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        if (!connection.UsesHostKeyboard || !StringComparer.OrdinalIgnoreCase.Equals(binding.InstanceId, connection.InstanceId) ||
            !profile.Devices.TryGetValue(key, out var settings) || settings.Keyboard.HostButtonMappings is not { } previous)
            throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroBindingChanged"));
        var next = previous.Where(m => m.ButtonId != binding.ButtonId || (m.Mode ?? 0) != binding.Layer ||
            m.FunctionId != RazerHidMappingFunctions.Off).ToList();
        if (next.Count == previous.Count) return;
        var original = new RazerHidButtonAssignment(binding.ButtonId, binding.Layer, binding.OriginalFunctionId, binding.OriginalData);
        RazerHostKeyboard.Validate(binding.ProductId, original);
        if (!RazerHostKeyboard.IsDefault(binding.ProductId, original))
            next.Add(RazerHidMappingActions.ToProfileMapping(binding.ButtonId, binding.Layer,
                binding.OriginalFunctionId, binding.OriginalData, null));
        async Task SyncAsync(CancellationToken ct)
        {
            if (isEffective && !service.HostMappingsPaused)
                await service.ReplaceHostKeyboardAsync(connection, RazerHostKeyboard.EffectiveMappings(profile, connection), ct);
        }
        undo.Add(() =>
        {
            settings.Keyboard.HostButtonMappings = previous;
            return SyncAsync(CancellationToken.None);
        });
        settings.Keyboard.HostButtonMappings = next;
        await SyncAsync(token);
    }

    internal async Task SaveAsync(IReadOnlyList<ButtonMappingProfile> updates, CancellationToken token)
    {
        var profile = _profile;
        if (profile is null || saveProfile is null || !ReferenceEquals(profile, getProfile?.Invoke()) ||
            ProfileDeviceBindings.IsExcluded(profile, _key)) throw new InvalidOperationException(AppStrings.Text("MacroSaveFailed"));
        var created = !profile.Devices.TryGetValue(_key, out var settings);
        settings ??= new DeviceProfileSettings();
        var previous = settings.Keyboard.HostButtonMappings;
        if (!ReferenceEquals(previous, _loaded)) throw new InvalidOperationException(AppStrings.Text("RazerMappingMacroBindingChanged"));
        var mode = updates[0].Mode ?? 0;
        var next = RazerHidMappingActions.MergeButtonMappings(previous, updates, mode);
        next.RemoveAll(m => RazerHostKeyboard.IsDefault(_product,
            new(m.ButtonId, m.Mode ?? 0, m.FunctionId!.Value, m.FunctionData ?? [])));
        var saved = false;
        if (created) profile.Devices.Add(_key, settings);
        settings.Keyboard.HostButtonMappings = next;
        try
        {
            await service.ReplaceHostKeyboardAsync(connection, RazerHostKeyboard.EffectiveMappings(profile, connection), token);
            if (!ReferenceEquals(profile, getProfile?.Invoke()) || !await saveProfile(token))
                throw new IOException(AppStrings.Text("MacroSaveFailed"));
            _loaded = next;
            saved = true;
        }
        finally
        {
            if (!saved)
            {
                settings.Keyboard.HostButtonMappings = previous;
                if (created) profile.Devices.Remove(_key);
                var active = getProfile?.Invoke();
                if (!service.HostMappingsPaused) await service.ReplaceHostKeyboardAsync(connection,
                    active is null ? [] : RazerHostKeyboard.EffectiveMappings(active, connection), CancellationToken.None);
            }
        }
    }
}
