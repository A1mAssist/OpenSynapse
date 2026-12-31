using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Windows.DevicePacks;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

internal enum PackAvailability { Offline, Conflict, Disconnected, ReadOnly, Simulation, Unavailable }

/// <summary>The interactive app owns the catalog. Preview never enumerates USB or opens a session.</summary>
internal sealed class DevicePackWorkspace
{
    internal static bool AllowsUserPacks(int integrity) => integrity > 0 && !ProcessIntegrityLevel.IsElevated(integrity);
    internal bool Available { get; } = AllowsUserPacks(ProcessIntegrityLevel.Current());
    private readonly DevicePackStore _store = new();
    private readonly SemaphoreSlim _changes = new(1);
    private readonly Dictionary<string, PackAvailability> _connections = new();
    internal IReadOnlyList<InstalledDevicePack> Installed { get; private set; } = [];
    internal int LastLoadFailures => _store.LastLoadFailures;
    internal event Action? Changed;
    internal event Action<string>? Retiring;
    internal event Action? RegistryChanged;
    internal bool Updating { get; private set; }

    internal async Task LoadAsync()
    {
        if (!Available) return;
        await _changes.WaitAsync();
        try { Installed = await Task.Run(_store.Load); }
        finally { _changes.Release(); }
        Changed?.Invoke();
    }

    internal string? ConflictingId(DevicePack pack) => Installed.FirstOrDefault(other => other.Enabled &&
        other.Pack.Id != pack.Id && Admitted(other.Pack) && other.Pack.Matches.Intersect(pack.Matches).Any())?.Pack.Id;

    private static bool Admitted(DevicePack pack)
    {
#if OPENSYNAPSE_PRIVATE_QA
        if (FixtureMouse.Supports(pack)) return true;
#endif
        return pack.Matches is [var match] && UsbPackMouse.Supports(pack, match);
    }

    internal PackAvailability Availability(DevicePack pack)
    {
        if (pack.Matches.Any(match => DevicePackArchive.IsReservedVendor(match.VendorId))) return PackAvailability.Conflict;
        if (!Admitted(pack) || Installed.Any(item => item.Revoked && item.Pack.Id == pack.Id && item.Pack.Version == pack.Version))
            return PackAvailability.Offline;
        if (ConflictingId(pack) is not null) return PackAvailability.Conflict;
        if (pack.Matches[0].Transport == "fixture") return PackAvailability.Simulation;
        if (!Installed.Any(item => item.Enabled && item.Pack.Id == pack.Id && item.Pack.Version == pack.Version))
            return PackAvailability.Disconnected;
        return _connections.GetValueOrDefault(pack.Id, PackAvailability.Disconnected);
    }

    internal void Report(string id, PackAvailability status)
    {
        if (_connections.GetValueOrDefault(id, PackAvailability.Disconnected) == status) return;
        _connections[id] = status;
        Changed?.Invoke();
    }

    internal Task<PackAuthorDraft> OpenDraftAsync(DevicePack pack) => Available
        ? Task.Run(() => _store.OpenDraft(pack)) : throw new UnauthorizedAccessException();

    internal Task InstallAsync(DevicePack pack) => ChangeAsync(pack.Id, () => _store.Install(pack));
    internal bool IsRevoked(DevicePack pack) => _store.IsRevoked(pack);
    internal Task RevokeAsync(DevicePack pack) => ChangeAsync(pack.Id, () => _store.Revoke(pack), expected: pack.Version);
    internal Task RollbackAsync(string id) => ChangeAsync(id, () => _store.Rollback(id));
    internal Task UninstallAsync(string id) => ChangeAsync(id, () => _store.Uninstall(id));
    internal Task SetEnabledAsync(string id, bool enabled) => ChangeAsync(id, () => _store.SetEnabled(id, enabled), enabled);

    private async Task ChangeAsync(string id, Action change, bool enabling = false, Version? expected = null)
    {
        if (!Available) throw new UnauthorizedAccessException();
        await _changes.WaitAsync();
        try
        {
            if (expected is not null && !Installed.Any(item => item.Pack.Id == id && item.Pack.Version == expected))
                throw new InvalidDataException("manifest.json.version: source-changed");
            if (enabling && (Installed.FirstOrDefault(entry => entry.Pack.Id == id) is not { } item ||
                Availability(item.Pack) is PackAvailability.Conflict or PackAvailability.Offline))
                throw new InvalidDataException("manifest.json.match: not-admitted");
            Updating = true;
            Retiring?.Invoke(id);
            _connections.Remove(id);
            Installed = await Task.Run(() => { change(); return _store.Load(); });
        }
        finally
        {
            _changes.Release();
            if (Updating)
            {
                Updating = false;
                RegistryChanged?.Invoke();
                Changed?.Invoke();
            }
        }
    }
}
