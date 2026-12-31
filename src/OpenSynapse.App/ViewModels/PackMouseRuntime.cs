using System.ComponentModel;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.ViewModels;

/// <summary>Dispatcher-owned projection of admitted endpoints into the existing device list.</summary>
internal sealed class PackMouseRuntime : IDisposable
{
    private readonly DevicePackWorkspace _registry;
    private readonly Func<PackMouseSession, PackMouseEditor> _edit;
    private readonly Action _changed;
    private readonly Action<string> _log;
    private readonly Dictionary<string, PackMouseEditor> _live = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Task> _draining = new(StringComparer.OrdinalIgnoreCase);
    private CancellationTokenSource? _scan;
    private bool _locked, _displayOff, _disposed, _refreshPending;
    private long _generation;

    internal PackMouseRuntime(DevicePackWorkspace registry, Func<PackMouseSession, PackMouseEditor> edit,
        Action changed, Action<string> log)
    {
        _registry = registry;
        _edit = edit;
        _changed = changed;
        _log = log;
        registry.Retiring += Retire;
        registry.RegistryChanged += Refresh;
    }

    internal IReadOnlyList<PackMouseViewModel> Rows => _rows;
    internal bool IsScanning => _scan is { IsCancellationRequested: false };
    internal event Action? ScanChanged;
#if DEBUG
    internal Func<DevicePack, CancellationToken, Task<IReadOnlyList<PackEndpoint>>>? OfflineUsb { get; set; }
#endif
    private readonly List<PackMouseViewModel> _rows = [];
    internal IReadOnlyList<PackMouseEditor> Editors() => _live.Count == 0 ? [] : _live.Values.ToArray();
    internal string? DeviceName(string key) => _live.Values.FirstOrDefault(mouse => mouse.Device.InstanceId is not null &&
        StringComparer.OrdinalIgnoreCase.Equals(ProfileResolver.GetDeviceKey(mouse.Device), key))?.Device.Name;

    internal void SetLocked(bool locked)
    {
        _locked = locked;
        if (locked) Invalidate(); else Refresh();
    }

    internal void SetDisplayAvailable(bool available)
    {
        _displayOff = !available;
        if (!available) Invalidate(); else Refresh();
    }

    internal void Invalidate(bool usbOnly = false)
    {
        _scan?.Cancel();
        RemoveWhere(session => !usbOnly || session.Pack.Matches[0].Transport == "usb-hid");
    }

    private void Retire(string id)
    {
        _scan?.Cancel();
        RemoveWhere(session => session.Pack.Id == id);
    }

    private void RemoveWhere(Func<PackMouseSession, bool> remove)
    {
        var changed = false;
        foreach (var (key, editor) in _live.Where(pair => remove(pair.Value.Session)).ToArray())
        {
            _live.Remove(key);
            var row = _rows.Single(row => row.Editor == editor);
            _rows.Remove(row);
            row.Dispose();
            editor.Dispose();
            if (!editor.Session.Drained.IsCompleted) _ = WaitForCloseAsync(key, editor.Session.Drained);
            changed = true;
        }
        if (changed && !_disposed) _changed();
    }

    private async Task WaitForCloseAsync(string key, Task drained)
    {
        _draining[key] = drained;
        await drained;
        _draining.Remove(key);
        Refresh();
    }

    // Fixture reads complete inline before the profile pass. Read-only USB discovery must not delay other devices.
    internal void Refresh()
    {
        if (_disposed || _locked || _displayOff || _registry.Updating) return;
        // A retired handle can finish draining while another endpoint is still being probed.
        if (IsScanning) { _refreshPending = true; return; }
        _refreshPending = false;
        var packs = _registry.Installed.Where(item => item.Enabled &&
            _registry.Availability(item.Pack) is not (PackAvailability.Offline or PackAvailability.Conflict))
            .Select(item => item.Pack).ToArray();
        RemoveWhere(session => !packs.Any(p => p.Id == session.Pack.Id && p.Version == session.Pack.Version));
        if (packs.Length != 0) _ = ScanAsync(packs);
    }

    private async Task ScanAsync(DevicePack[] packs)
    {
        using var scan = _scan = new CancellationTokenSource();
        try
        {
            var discovery = Task.WhenAll(packs.Select(p => DiscoverAsync(p, scan.Token)));
            if (!discovery.IsCompleted) ScanChanged?.Invoke();
            await discovery;
        }
        finally
        {
            if (_scan == scan)
            {
                _scan = null;
                if (_refreshPending && !scan.IsCancellationRequested) Refresh();
                if (!_disposed && _scan is null) ScanChanged?.Invoke();
            }
        }
    }

    private async Task DiscoverAsync(DevicePack pack, CancellationToken token)
    {
        try
        {
            IReadOnlyList<PackEndpoint> endpoints;
#if DEBUG
            if (FixtureMouse.Supports(pack))
                endpoints = FixtureMouse.Endpoints(pack);
            else if (OfflineUsb is not null) endpoints = await OfflineUsb(pack, token);
            else
#endif
                endpoints = await UsbPackMouse.DiscoverAsync(pack, pack.Matches[0], token).WaitAsync(TimeSpan.FromSeconds(3), token);
            if (token.IsCancellationRequested) return;
            RemoveWhere(session => session.Pack.Id == pack.Id && (session.Closed || !endpoints.Any(endpoint =>
                StringComparer.OrdinalIgnoreCase.Equals(endpoint.EndpointKey, session.Endpoint.EndpointKey) &&
                endpoint.Device.Access == session.Device.Access)));
            var reads = new List<Task>();
            foreach (var candidate in endpoints)
            {
                var endpoint = candidate;
                if (candidate.Device.Name.StartsWith(pack.Name, StringComparison.Ordinal))
                    endpoint = candidate with { Device = candidate.Device with
                        { Name = pack.DisplayName(AppLanguageSettings.Effective) + candidate.Device.Name[pack.Name.Length..] } };
                if (_live.ContainsKey(endpoint.EndpointKey) || _draining.ContainsKey(endpoint.EndpointKey)) continue;
                var session = new PackMouseSession(pack, endpoint, ++_generation, _log);
                var editor = _edit(session);
                editor.Reconnect = Refresh;
                _live.Add(endpoint.EndpointKey, editor);
                var row = new PackMouseViewModel(editor);
                editor.DiscardDraft = row.DiscardDraft;
                _rows.Add(row);
                reads.Add(session.RefreshAsync());
            }
            if (reads.Count != 0) _changed();
            await Task.WhenAll(reads);
            if (token.IsCancellationRequested || pack.Matches[0].Transport == "fixture") return;
            _registry.Report(pack.Id, endpoints.Count == 0 ? PackAvailability.Disconnected :
                _live.Values.Any(e => e.Session.Pack.Id == pack.Id && e.Session.Error is null && !e.Session.Closed)
                    ? PackAvailability.ReadOnly : PackAvailability.Unavailable);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or
            Win32Exception or TimeoutException or OperationCanceledException)
        {
            if (token.IsCancellationRequested) return;
            _log($"{pack.Id}@{pack.Version} discovery={e.GetType().Name}");
            RemoveWhere(session => session.Pack.Id == pack.Id);
            _registry.Report(pack.Id, PackAvailability.Unavailable);
        }
    }

    public void Dispose()
    {
        _disposed = true;
        _registry.Retiring -= Retire;
        _registry.RegistryChanged -= Refresh;
        Invalidate();
    }
}
