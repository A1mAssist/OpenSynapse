using System.Globalization;
using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.ViewModels;

/// <summary>Captures the live rule owner, not just the name of the manual profile.</summary>
internal sealed class PackMouseEditor : IPackMouseEditor, IDisposable
{
    private readonly Func<ProfileDocument> _document;
    private readonly Func<DeviceBindingKey, string> _profileName;
    private readonly Func<PowerSourceKind> _power;
    private readonly Func<CancellationToken, Task<bool>> _save;
    private readonly DeviceOperationGate _gate;
    private readonly string _key;
    private sealed record Scope(ProfileDocument Document, ProfileDefinition Profile, string Name, PowerSourceKind Power, int? Slot);
    private Scope? _edit;
    private Scope? _unsaved;
    private string? _error;
    private long _revision;

    internal PackMouseEditor(PackMouseSession session, DeviceOperationGate gate, Func<ProfileDocument> document,
        Func<DeviceBindingKey, string> profileName, Func<PowerSourceKind> power, Func<CancellationToken, Task<bool>> save)
    {
        Session = session;
        _gate = gate;
        _document = document;
        _profileName = profileName;
        _power = power;
        _save = save;
        _key = ProfileResolver.GetDeviceKey(Device);
        Session.Changed += Update;
    }

    internal PackMouseSession Session { get; }
    public DevicePack Pack => Session.Pack;
    internal Action? Reconnect { get; set; }
    internal Action? DiscardDraft { get; set; }
    internal DeviceBindingKey Binding => new(Device.VendorId, Device.ProductId, Device.InstanceId ?? Device.Id);
    public DeviceDescriptor Device => Session.Device;
    public PackCapabilities Capabilities => Session.Capabilities;
    public PackMouseState State => Session.State;
    public bool CanRetrySave => _unsaved is not null;
    internal bool HasUserEdit => _edit is not null || CanRetrySave;
    public bool RestoreDpi => PackMouseProfileApplier.RestoresDpi(Current()?.Profile.Devices.GetValueOrDefault(_key), State.Slot);
    public bool CanWrite => Session.Writable && !Session.Uncertain && Current() is not null;
    public event Action? Changed;
    public string StatusText => CanRetrySave ? AppStrings.Text("PackSaveFailed") :
        (_error ?? Session.Error) is { } error ? AppStrings.Text(error) :
        Device.Access != DeviceAccessState.Available || Session.Closed ? AppStrings.Text("PackBusy") :
        !Session.Writable ? AppStrings.Text(Session.Pack.Matches[0].Transport == "fixture" ? "Loc_AAABCC9222" : "PackReadOnly") :
        Current() is null ? AppStrings.Text("PackIncompatible") : string.Empty;
    public (PackStageTable? Current, PackStageTable? Remembered) SavedStages =>
        Current()?.Profile.Devices.GetValueOrDefault(_key)?.Viper.DpiStages is { } table
            ? (table.Snapshot(), table.Remembered()) : default;

    private Scope? Current()
    {
        var doc = _document();
        var name = _profileName(Binding);
        return !Session.Closed && doc.Profiles.TryGetValue(name, out var profile) && !ProfileDeviceBindings.IsExcluded(profile, _key)
            ? new(doc, profile, name, _power(), State.Slot) : null;
    }

    public long BeginEdit()
    {
        _edit = Current();
        return ++_revision;
    }

    internal void InvalidateEdit()
    {
        _revision++;
        _edit = null;
        DiscardDraft?.Invoke();
    }

    public async Task<bool> ApplyAsync(long edit, PackStageTable? stages, int? pollingRate, PackStageTable? remembered = null,
        (int X, int Y)? dpi = null, bool restore = false)
    {
        var scope = _edit;
        bool Valid() => edit == _revision && scope is not null && Current() == scope;
        if (!await _gate.TryEnterAsync(Session.Lifetime)) return false;
        try
        {
            if (!Valid() || scope is null || CanRetrySave) return Reject("PackScopeChanged");
            if (restore && Capabilities.VolatileDpi && scope.Slot is null) return Reject("PackReadFailed");
            if (remembered is not null && (Capabilities.Stages is not { } range || !remembered.Fits(range)))
                return Reject("PackIncompatible");
            var result = await Session.ApplyAsync(stages, pollingRate, "user", Valid, Session.Lifetime, dpi);
            if (result.Status is not (ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified))
                return Reject(result.Error ?? "PackWriteFailed");
            if (!ReferenceEquals(_document(), scope.Document) || Session.Closed ||
                !ReferenceEquals(scope.Document.Profiles.GetValueOrDefault(scope.Name), scope.Profile) ||
                ProfileDeviceBindings.IsExcluded(scope.Profile, _key)) return Reject("PackScopeChanged");
            if (!scope.Profile.Devices.TryGetValue(_key, out var device)) scope.Profile.Devices[_key] = device = new();
            if (stages is not null)
            {
                device.Viper.DpiStages = stages.ToProfile(remembered);
                device.Viper.DpiX = device.Viper.DpiY = null;
            }
            if (pollingRate is not null) device.Viper.PollingRateHertz = pollingRate;
            if (dpi is { } xy)
            {
                (device.Viper.DpiX, device.Viper.DpiY) = xy;
                if (device.Viper.DpiStages is { } table) table.SynchronizeActiveDpi = false;
                if (Capabilities.VolatileDpi && restore && scope.Slot is int slot)
                    device.Extras[PackMouseProfileApplier.RestoreKey] = new() { Kind = "slot", Value = slot.ToString(CultureInfo.InvariantCulture) };
                else device.Extras.Remove(PackMouseProfileApplier.RestoreKey);
            }
            _unsaved = scope;
            _error = null;
            await SaveAsync();
            return !CanRetrySave;
        }
        finally { _gate.Release(); }
    }

    private bool Reject(string error)
    {
        _error = error;
        Update();
        return false;
    }

    internal async Task<bool> SetStaticAsync(long edit, PackStaticColor color)
    {
        var scope = _edit;
        bool CurrentEdit() => edit == _revision && scope is not null && Current() == scope;
        if (!await _gate.TryEnterAsync(Session.Lifetime)) return false;
        try
        {
            if (scope is null || !CurrentEdit() || CanRetrySave) return Reject("PackScopeChanged");
            var result = await Session.SetStaticAsync(color, CurrentEdit, Session.Lifetime);
            if (result.Error is { } reason) return Reject(reason);
            if (!CurrentEdit()) return Reject("PackScopeChanged");
            if (!scope.Profile.Devices.TryGetValue(_key, out var device)) scope.Profile.Devices[_key] = device = new();
            device.Lighting = color.Profile();
            _unsaved = scope;
            _error = null;
            await SaveAsync();
            return !CanRetrySave;
        }
        catch (OperationCanceledException) { return Reject("PackScopeChanged"); }
        finally { _gate.Release(); }
    }

    private async Task SaveAsync()
    {
        if (_unsaved is not { } scope) return;
        if (!ReferenceEquals(scope.Document, _document()) ||
            !ReferenceEquals(scope.Document.Profiles.GetValueOrDefault(scope.Name), scope.Profile))
        {
            _unsaved = null;
            Reject("PackScopeChanged");
            return;
        }
        // Persistence completes independently of a subsequent unplug. A retry only writes the profile.
        if (await _save(CancellationToken.None)) _unsaved = null;
        Update();
    }

    public async Task RetrySaveAsync()
    {
        if (!await _gate.TryEnterAsync(Session.Lifetime)) return;
        try { await SaveAsync(); }
        finally { _gate.Release(); }
    }

    public async Task RefreshAsync()
    {
        if (Session.Closed) { Reconnect?.Invoke(); return; }
        _error = null;
        await Session.RefreshAsync();
    }

    private void Update() => Changed?.Invoke();
    public void Dispose()
    {
        Reconnect = null;
        DiscardDraft = null;
        Session.Changed -= Update;
        Session.Dispose();
    }
}
