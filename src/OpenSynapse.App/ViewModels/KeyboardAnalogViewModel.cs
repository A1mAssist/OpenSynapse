using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

/// <summary>Per-key hardware settings on the protocol-25 keyboard page.</summary>
public sealed class KeyboardAnalogViewModel : INotifyPropertyChanged
{
    private ushort ProductId => _layout.ProductId;
    private const double ToleranceMillimeters = 0.05;
    private readonly Func<RazerKeyboardService> _serviceFactory;
    private readonly AnalogKeyboardLayout _layout;
    private readonly List<AnalogKeyKeyViewModel> _keys = [];
    private readonly List<AnalogKeyKeyViewModel> _snapTapChoices = [];
    private readonly ObservableCollection<AnalogKeyRowViewModel> _rows = [];
    private readonly ObservableCollection<AnalogSnapTapPairViewModel> _snapTapPairs = [];
    private readonly Dictionary<byte, RazerAnalogActuation> _bands = [];
    private readonly Dictionary<byte, RazerAnalogRapidTrigger> _rapid = [];
    private bool _isBusy;
    private bool _continuousRapidTrigger;
    private bool? _appliedContinuous;
    private int _bottomDeadZoneIndex = -1;
    private int _appliedDeadZone = -1;
    private bool _snapTapEnabled;
    private RazerAnalogSnapTapState? _confirmedSnapTap;
    private double _actuationMillimeters = 2.0;
    private bool _rapidTriggerEnabled;
    private double _rapidTriggerDownMillimeters = 0.3;
    private double _rapidTriggerUpMillimeters = 0.3;
    private byte? _lastFirstSelectedKeyId;
    private AnalogTriggerPoll _live = new();
    private long _liveRevision;
    private string? _lastAppliedSummary;
    private byte? _profileId;
    private string _statusText = AppStrings.Text("AnalogKeyLayoutPrompt");

    public KeyboardAnalogViewModel(AnalogKeyboardLayout layout, Func<RazerKeyboardService> serviceFactory)
    {
        _serviceFactory = serviceFactory ?? throw new ArgumentNullException(nameof(serviceFactory));
        _layout = layout ?? throw new ArgumentNullException(nameof(layout));
        foreach (var group in _layout.Keys.GroupBy(key => key.Row).OrderBy(group => group.Key))
        {
            var keys = group
                .Select(key => new AnalogKeyKeyViewModel(
                    key.KeyId, AnalogKeyKeyViewModel.KeyLabel(key), Math.Max(32, 44 * key.WidthUnits)))
                .ToArray();
            _keys.AddRange(keys);
            _rows.Add(new AnalogKeyRowViewModel(group.Key, keys));
        }
        _snapTapChoices.AddRange(_keys.Where(key => _layout.CanSnapTap(key.KeyId)));
        if (SupportsAnalog && AnalogKeyboardLayouts.ResolveInitialDisplayKey(layout, null) is { } initial)
            _keys.First(key => key.KeyId == initial.KeyId).IsSelected = true;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool SupportsAnalog => RazerAnalogActuationCatalog.IsSupported(ProductId);
    public bool UsesFixedProfile => ProductId == 0x02E3;
    public IReadOnlyList<AnalogKeyRowViewModel> Rows => SupportsAnalog ? _rows : [];
    public IReadOnlyList<AnalogSnapTapPairViewModel> SnapTapPairs => _snapTapPairs;
    public double MaximumMillimeters => RazerAnalogActuationCatalog.MaximumMillimeters(ProductId);
    public byte? ActiveProfileId => _profileId;
    public IReadOnlyList<string> BottomDeadZoneOptions =>
    [
        AppStrings.Text("AnalogDeadZoneResponsive"),
        AppStrings.Text("AnalogDeadZoneMedium"),
        AppStrings.Text("AnalogDeadZoneStable"),
    ];

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            _liveRevision++;
            OnPropertyChanged(nameof(CanEdit));
            NotifySelectionAvailability();
            OnPropertyChanged(nameof(CanEditContinuous));
            OnPropertyChanged(nameof(CanEditDeadZone));
            OnPropertyChanged(nameof(CanApplyGlobal));
            OnPropertyChanged(nameof(CanApplySnapTap));
            OnPropertyChanged(nameof(CanAddSnapTapPair));
        }
    }

    public bool CanEdit => !IsBusy;
    public bool HasActuation => _profileId.HasValue && _bands.Count == _keys.Count;
    private bool HasRapid => _profileId.HasValue && _rapid.Count == _keys.Count;
    public bool CanEditActuation => CanEdit && HasActuation && SelectedCount > 0;
    public bool CanEditRapidTrigger => CanEdit && HasRapid && SelectedCount > 0;
    public bool CanApplySelection => CanEditActuation || CanEditRapidTrigger;
    public bool CanEditContinuous => CanEdit && _profileId.HasValue && _appliedContinuous.HasValue;
    public bool CanEditDeadZone => CanEdit && _profileId.HasValue && _appliedDeadZone >= 0;
    public bool CanApplyGlobal => CanEditContinuous || CanEditDeadZone;
    public bool CanApplySnapTap => CanEdit && _profileId.HasValue && _confirmedSnapTap is not null;
    public bool CanAddSnapTapPair => CanApplySnapTap && _snapTapPairs.Count < RazerAnalogKeyProtocol.MaxSnapTapPairs;
    public int SnapTapPairLimit => RazerAnalogKeyProtocol.MaxSnapTapPairs;
    public string SnapTapPairHelp => AppStrings.FormatText("AnalogKeyPairHelp", SnapTapPairLimit);
    public int SelectedCount => _keys.Count(key => key.IsSelected);
    public string SelectionText => AnalogKeyKeyViewModel.SelectionText(_keys);
    private AnalogTriggerValues Draft => new(ActuationMillimeters, RapidTriggerEnabled,
        RapidTriggerDownMillimeters, RapidTriggerUpMillimeters);

    public double ActuationMillimeters
    {
        get => _actuationMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            if (SetField(ref _actuationMillimeters, Math.Clamp(value, 0.1, MaximumMillimeters))) PreviewSelection();
        }
    }

    public bool RapidTriggerEnabled
    {
        get => _rapidTriggerEnabled;
        set { if (SetField(ref _rapidTriggerEnabled, value)) PreviewSelection(); }
    }

    public double RapidTriggerDownMillimeters
    {
        get => _rapidTriggerDownMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            if (SetField(ref _rapidTriggerDownMillimeters, Math.Clamp(value, 0.1, MaximumMillimeters))) PreviewSelection();
        }
    }

    public double RapidTriggerUpMillimeters
    {
        get => _rapidTriggerUpMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            if (SetField(ref _rapidTriggerUpMillimeters, Math.Clamp(value, 0.1, MaximumMillimeters))) PreviewSelection();
        }
    }

    public bool ContinuousRapidTrigger
    {
        get => _continuousRapidTrigger;
        set => SetField(ref _continuousRapidTrigger, value);
    }

    public int BottomDeadZoneIndex
    {
        get => _bottomDeadZoneIndex;
        set => SetField(ref _bottomDeadZoneIndex, Math.Clamp(value, -1, 2));
    }

    public bool SnapTapEnabled
    {
        get => _snapTapEnabled;
        set => SetField(ref _snapTapEnabled, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    private void PreviewSelection()
    {
        if (StatusText == _lastAppliedSummary) StatusText = string.Empty;
        if (_lastFirstSelectedKeyId is not { } id) return;
        var first = _keys.First(key => key.KeyId == id);
        AnalogKeyKeyViewModel.PreviewSelection(_keys, first.Values, Draft);
        OnPropertyChanged(nameof(SelectionText));
    }

    public void SynchronizeSelection(bool force = false)
    {
        _liveRevision++;
        var first = _keys.FirstOrDefault(key => key.IsSelected);
        if (first is null)
        {
            _lastFirstSelectedKeyId = null;
        }
        else if (force || _lastFirstSelectedKeyId != first.KeyId)
        {
            _lastFirstSelectedKeyId = null;
            ActuationMillimeters = first.ActuationMillimeters;
            RapidTriggerEnabled = first.RapidTriggerEnabled;
            RapidTriggerDownMillimeters = first.RapidTriggerDownSensitivityMillimeters;
            RapidTriggerUpMillimeters = first.RapidTriggerUpSensitivityMillimeters;
            _lastFirstSelectedKeyId = first.KeyId;
        }
        OnPropertyChanged(nameof(SelectedCount));
        PreviewSelection();
        if (first is null) OnPropertyChanged(nameof(SelectionText));
        NotifySelectionAvailability();
    }

    private void NotifySelectionAvailability()
    {
        OnPropertyChanged(nameof(CanEditActuation));
        OnPropertyChanged(nameof(CanEditRapidTrigger));
        OnPropertyChanged(nameof(CanApplySelection));
    }

    public void SelectAll()
    {
        foreach (var key in _keys) key.IsSelected = true;
        SynchronizeSelection(force: true);
    }

    public void ClearSelection()
    {
        foreach (var key in _keys) key.IsSelected = false;
        SynchronizeSelection(force: true);
    }

    public void AddSnapTapPair()
    {
        if (!CanAddSnapTapPair) return;
        _snapTapPairs.Add(new(_snapTapChoices) { SupportsCompareLevel = SupportsAnalog });
        OnPropertyChanged(nameof(CanAddSnapTapPair));
        StatusText = AppStrings.Text("SnapTapNeedTwoKeys");
    }

    public void RemoveSnapTapPair(AnalogSnapTapPairViewModel pair)
    {
        if (!CanApplySnapTap || !_snapTapPairs.Remove(pair)) return;
        OnPropertyChanged(nameof(CanAddSnapTapPair));
        if (_snapTapPairs.Count == 0) SnapTapEnabled = false;
    }

    public Task LoadAsync(CancellationToken cancellationToken = default) =>
        RunAsync(null, cancellationToken);

    public Task RefreshForProfileAsync(byte profileId, CancellationToken cancellationToken = default) =>
        profileId == 0 || profileId == _profileId ? Task.CompletedTask : RunAsync(null, cancellationToken, profileId);

    internal async Task RefreshLiveAsync(Func<bool>? visible, CancellationToken token, Action<string>? log = null)
    {
        if (IsBusy || UsesFixedProfile) return;
        var revision = ++_liveRevision;
        var service = _serviceFactory();
        var active = await service.TryGetActiveOnboardProfileIdAsync(token);
        if (active is not { } slot || revision != _liveRevision || token.IsCancellationRequested) return;
        if (slot != _profileId)
        {
            await RefreshForProfileAsync(slot, token);
            return;
        }
        if (!SupportsAnalog || visible is null || !visible()) return;

        bool Current() => !token.IsCancellationRequested && revision == _liveRevision && visible();
        if (!_appliedContinuous.HasValue || ContinuousRapidTrigger == _appliedContinuous)
        {
            var state = await _live.ReadAsync("continuous RT", () => service.GetAnalogKeyContinuousRapidTriggerAsync(token, slot), log);
            if (!Current()) return;
            if (state.ClassId == slot && (!_appliedContinuous.HasValue || ContinuousRapidTrigger == _appliedContinuous) &&
                _appliedContinuous != state.Enabled)
            {
                _appliedContinuous = ContinuousRapidTrigger = state.Enabled;
                if (StatusText == _lastAppliedSummary) StatusText = string.Empty;
                OnPropertyChanged(nameof(CanEditContinuous));
                OnPropertyChanged(nameof(CanApplyGlobal));
            }
        }

        var first = _keys.FirstOrDefault(key => key.IsSelected);
        bool Clean() => first is null || Draft == first.Values;
        if (!Clean()) return;
        var batch = _live.NextBatch(ProductId, _keys);
        var ids = batch.Select(key => key.KeyId).ToArray();
        var table = await _live.ReadAsync("RT", () => service.GetAnalogKeyRapidTriggersAsync(ids, token, slot), log);
        if (!Current() || !Clean()) return;
        var bands = await _live.ReadAsync("actuation", async () =>
        {
            var result = await service.GetMappingActuationsAsync(ids, token, slot);
            foreach (var band in result.Values) RazerAnalogActuationCatalog.Validate(ProductId, band);
            return result;
        }, log);
        if (!Current() || !Clean()) return;

        var hadRapid = HasRapid;
        var hadActuation = HasActuation;
        if (table is not null) foreach (var entry in table.Entries) _rapid[entry.KeyId] = entry;
        if (bands is not null) foreach (var (id, band) in bands) _bands[id] = band;
        // A partial initial read only becomes editable after the whole table has recovered.
        if (hadRapid != HasRapid || hadActuation != HasActuation)
        {
            UpdateKeys();
            return;
        }
        foreach (var key in batch)
        {
            if (bands is not null && HasActuation)
                key.ActuationMillimeters = RazerAnalogActuationCatalog.ToMillimeters(ProductId, _bands[key.KeyId].Press);
            if (table is not null && HasRapid) key.SetRapid(_rapid[key.KeyId]);
        }
        if (!Clean()) SynchronizeSelection(force: true);
    }

    // Take the busy gate before the first await. Never move a draft onto a newly selected slot.
    private async Task RunAsync(Func<RazerKeyboardService, byte, Task>? apply,
        CancellationToken token, byte? observedProfile = null)
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            var service = _serviceFactory();
            if (apply is null) ClearProfile();
            var active = UsesFixedProfile ? (byte)1 : observedProfile ?? await service.ResolveActiveProfileIdAsync(token);
            token.ThrowIfCancellationRequested();
            if (apply is not null && _profileId == active)
            {
                await apply(service, active);
                return;
            }
            if (apply is not null) ClearProfile();
            await LoadProfileAsync(service, active, token);
            if (apply is not null) StatusText = AppStrings.Text("SettingAutoApplyCancelled") + " " + StatusText;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsExpected(error)) { StatusText = error.Message; }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(ActiveProfileId));
        }
    }

    private void ClearProfile()
    {
        _live = new();
        _profileId = null;
        foreach (var key in _keys) key.HasTriggerReadback = false;
        _bands.Clear();
        _rapid.Clear();
        _appliedContinuous = null;
        _appliedDeadZone = BottomDeadZoneIndex = -1;
        _confirmedSnapTap = null;
        _snapTapPairs.Clear();
        SnapTapEnabled = ContinuousRapidTrigger = false;
        StatusText = string.Empty;
    }

    private async Task LoadProfileAsync(RazerKeyboardService service, byte profile, CancellationToken token)
    {
        var errors = new List<string>();
        async Task ReadAsync(string name, Func<Task> read)
        {
            token.ThrowIfCancellationRequested();
            try { await read(); }
            catch (Exception error) when (IsExpected(error)) { errors.Add($"{name}: {error.Message}"); }
        }

        await ReadAsync("Snap Tap", async () => SetSnapTapState(await service.GetAnalogSnapTapAsync(token, profile)));
        if (!SupportsAnalog)
        {
            token.ThrowIfCancellationRequested();
            _profileId = profile;
            StatusText = string.Join("\n", errors);
            return;
        }
        var ids = _keys.Select(key => key.KeyId).ToArray();
        await ReadAsync(AppStrings.Text("AnalogKeyActuationMm/Header"), async () =>
        {
            var bands = await service.GetMappingActuationsAsync(ids, token, profile);
            if (bands.Count != ids.Length) throw new InvalidDataException("Incomplete actuation table.");
            foreach (var (id, band) in bands)
            {
                RazerAnalogActuationCatalog.Validate(ProductId, band);
                _bands.Add(id, band);
            }
        });
        await ReadAsync("Rapid Trigger", async () =>
        {
            foreach (var batch in ids.Chunk(RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(ProductId)))
            {
                var table = await service.GetAnalogKeyRapidTriggersAsync(batch, token, profile);
                foreach (var entry in table.Entries) _rapid.Add(entry.KeyId, entry);
            }
        });
        await ReadAsync(AppStrings.Text("RazerHidAnalogContinuousRapidTrigger"), async () =>
        {
            var state = await service.GetAnalogKeyContinuousRapidTriggerAsync(token, profile);
            _appliedContinuous = ContinuousRapidTrigger = state.Enabled;
        });
        if (_layout.SupportsBottomDeadZone)
            await ReadAsync(AppStrings.Text("RazerHidAnalogBottomDeadZone/Header"), async () =>
            {
                var state = await service.GetAnalogKeyBottomDeadZoneAsync(token, profile);
                var index = _layout.BottomDeadZonePresets.IndexOf(state.Value);
                if (index < 0) throw new InvalidDataException(AppStrings.Text("RazerHidAnalogDeadZoneUnreadable"));
                _appliedDeadZone = BottomDeadZoneIndex = index;
            });
        token.ThrowIfCancellationRequested();
        _profileId = profile;
        UpdateKeys();
        StatusText = errors.Count == 0 ? AppStrings.FormatText("AnalogKeyReadCount", ids.Length) : string.Join("\n", errors);
    }

    private void UpdateKeys()
    {
        foreach (var key in _keys)
        {
            key.ActuationMillimeters = HasActuation
                ? RazerAnalogActuationCatalog.ToMillimeters(ProductId, _bands[key.KeyId].Press) : 2.0;
            key.SetRapid(HasRapid ? _rapid[key.KeyId] : default);
            key.HasTriggerReadback = HasActuation && HasRapid;
        }
        SynchronizeSelection(force: true);
    }

    public Task ApplySelectionAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplySelection) return Task.CompletedTask;
        var targets = _keys.Where(key => key.IsSelected).ToArray();
        // Only fields edited relative to the displayed key apply to the rest of a mixed selection.
        var first = targets[0];
        var changeBand = HasActuation && Changed(first.ActuationMillimeters, ActuationMillimeters);
        var changeEnabled = first.RapidTriggerEnabled != RapidTriggerEnabled;
        var changeUp = Changed(first.RapidTriggerUpSensitivityMillimeters, RapidTriggerUpMillimeters);
        var changeDown = Changed(first.RapidTriggerDownSensitivityMillimeters, RapidTriggerDownMillimeters);
        var desiredBand = RazerAnalogActuationCatalog.Create(ProductId, ActuationMillimeters);
        var bands = targets.Where(key => changeBand && Changed(key.ActuationMillimeters, ActuationMillimeters))
            .Select(key => key.KeyId).ToArray();
        var rapid = HasRapid ? targets.Select(key => key.EditRapid(
                changeEnabled ? RapidTriggerEnabled : null, changeUp ? RapidTriggerUpMillimeters : null,
                changeDown ? RapidTriggerDownMillimeters : null))
            .OfType<RazerAnalogRapidTrigger>().ToArray() : [];
        static bool Changed(double value, double draft) => Math.Abs(value - draft) > ToleranceMillimeters;
        if (bands.Length == 0 && rapid.Length == 0) return Task.CompletedTask;

        return RunAsync(async (service, profile) =>
        {
            var written = new List<byte>();
            var verified = new List<RazerAnalogRapidTrigger>();
            var writingRapid = false;
            try
            {
                // The service already verifies and restores an individual actuation write.
                foreach (var id in bands)
                {
                    await service.SetMappingActuationAsync(id, 0, desiredBand, cancellationToken, profile);
                    written.Add(id);
                }
                writingRapid = true;
                await AnalogKeyKeyViewModel.WriteRapidBatchesAsync(ProductId, targets, rapid,
                    async (batch, token) => verified.AddRange(await WriteRapidAsync(service, profile, batch, token)),
                    cancellationToken);
            }
            catch (Exception error) when (IsExpected(error) || error is OperationCanceledException)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                if (writingRapid && error.InnerException is AggregateException) _rapid.Clear();
                var restoreFailed = !writingRapid && error.InnerException is AggregateException;
                foreach (var id in written)
                {
                    try { await service.SetMappingActuationAsync(id, 0, _bands[id], timeout.Token, profile); }
                    catch (Exception) { restoreFailed = true; }
                }
                if (restoreFailed) _bands.Clear();
                UpdateKeys();
                if (bands.Length != 0 && !HasActuation || rapid.Length != 0 && !HasRapid)
                    StatusText = AppStrings.FormatText("AnalogKeyApplyMismatch", targets.Length);
                else throw;
                return;
            }
            foreach (var id in written) _bands[id] = desiredBand;
            foreach (var entry in verified) _rapid[entry.KeyId] = entry;
            UpdateKeys();
            StatusText = _lastAppliedSummary = HasActuation && HasRapid
                ? AppStrings.FormatText("AnalogKeyAppliedCount", targets.Length, targets[0].AnalogKeyTooltipText)
                : AppStrings.Text("BlackSharkSaved");
        }, cancellationToken);
    }

    private static async Task<IReadOnlyList<RazerAnalogRapidTrigger>> WriteRapidAsync(
        RazerKeyboardService service, byte profile, RazerAnalogRapidTrigger[] batch, CancellationToken token)
    {
        await service.SetAnalogKeyRapidTriggersAsync(batch, token, profile);
        var table = await service.GetAnalogKeyRapidTriggersAsync(batch.Select(entry => entry.KeyId).ToArray(), token, profile);
        var actual = table.Entries.ToDictionary(entry => entry.KeyId);
        if (batch.Any(entry => entry.Enabled != actual[entry.KeyId].Enabled || entry.Enabled &&
            (Differs(entry.UpSensitivity, actual[entry.KeyId].UpSensitivity) ||
             Differs(entry.DownSensitivity, actual[entry.KeyId].DownSensitivity))))
            throw new InvalidDataException(AppStrings.Text("RazerHidSmartTrackingReadbackMismatch"));
        return table.Entries;

        static bool Differs(ushort expected, ushort value) =>
            Math.Abs(expected - value) > ToleranceMillimeters * RazerAnalogKeyProtocol.UnitsPerMillimeter;
    }

    public Task ApplyGlobalAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyGlobal) return Task.CompletedTask;
        var continuous = ContinuousRapidTrigger;
        var deadZone = BottomDeadZoneIndex;
        var changeContinuous = CanEditContinuous && _appliedContinuous != continuous;
        var changeDeadZone = CanEditDeadZone && deadZone >= 0 && _appliedDeadZone != deadZone;
        if (!changeContinuous && !changeDeadZone) return Task.CompletedTask;
        return RunAsync(async (service, profile) =>
        {
            async Task SetContinuousAsync(bool value, CancellationToken token)
            {
                await service.SetAnalogKeyContinuousRapidTriggerAsync(value, token, profile);
                if ((await service.GetAnalogKeyContinuousRapidTriggerAsync(token, profile)).Enabled != value)
                    throw new InvalidDataException(AppStrings.Text("RazerHidSmartTrackingReadbackMismatch"));
            }
            async Task SetDeadZoneAsync(int index, CancellationToken token)
            {
                var value = _layout.BottomDeadZonePresets[index];
                await service.SetAnalogKeyBottomDeadZoneAsync(value, token, profile);
                if ((await service.GetAnalogKeyBottomDeadZoneAsync(token, profile)).Value != value)
                    throw new InvalidDataException(AppStrings.Text("RazerHidSmartTrackingReadbackMismatch"));
            }

            var attemptedDeadZone = false;
            try
            {
                if (changeContinuous) await SetContinuousAsync(continuous, cancellationToken);
                if (changeDeadZone)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    attemptedDeadZone = true;
                    await SetDeadZoneAsync(deadZone, cancellationToken);
                }
            }
            catch (Exception error) when (IsExpected(error) || error is OperationCanceledException)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                if (attemptedDeadZone)
                {
                    try { await SetDeadZoneAsync(_appliedDeadZone, timeout.Token); }
                    catch (Exception) { _appliedDeadZone = -1; }
                }
                if (changeContinuous && _appliedContinuous is { } previous)
                {
                    try { await SetContinuousAsync(previous, timeout.Token); }
                    catch (Exception) { _appliedContinuous = null; }
                }
                ContinuousRapidTrigger = _appliedContinuous == true;
                BottomDeadZoneIndex = _appliedDeadZone;
                throw;
            }
            if (changeContinuous) _appliedContinuous = continuous;
            if (changeDeadZone) _appliedDeadZone = deadZone;
            StatusText = _lastAppliedSummary = _appliedContinuous.HasValue && _appliedDeadZone >= 0
                ? AppStrings.FormatText("AnalogKeyGlobalApplied",
                    AppStrings.Text(continuous ? "DiagnosticProtocolEnabled" : "DiagnosticProtocolDisabled"),
                    BottomDeadZoneOptions[_appliedDeadZone])
                : AppStrings.Text("BlackSharkSaved");
        }, cancellationToken);
    }

    public async Task ApplySnapTapAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplySnapTap || _confirmedSnapTap is not { } previous) return;
        if (AnalogSnapTapPairViewModel.ReadPairs(_snapTapPairs, SnapTapPairLimit, SnapTapEnabled, out var pairs) is { } error)
        {
            StatusText = error;
            return;
        }
        var enabled = SnapTapEnabled;
        await RunAsync(async (service, profile) =>
        {
            async Task WriteAsync(bool on, IReadOnlyList<RazerAnalogSnapTapPair> desired, CancellationToken token)
            {
                await service.SetAnalogSnapTapAsync(on, desired, token, profile);
                var applied = await service.GetAnalogSnapTapAsync(token, profile);
                if (applied.Enabled != on || !applied.Pairs.SequenceEqual(desired))
                    throw new InvalidDataException(AppStrings.Text("RazerHidSmartTrackingReadbackMismatch"));
                SetSnapTapState(applied);
            }
            try
            {
                await WriteAsync(enabled, pairs, cancellationToken);
                StatusText = AppStrings.FormatText("SnapTapAppliedCount", pairs.Length);
            }
            catch (Exception error) when (IsExpected(error) || error is OperationCanceledException)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                try { await WriteAsync(previous.Enabled, previous.Pairs, timeout.Token); }
                catch (Exception) { _confirmedSnapTap = null; }
                throw;
            }
        }, cancellationToken);
    }

    private void SetSnapTapState(RazerAnalogSnapTapState state)
    {
        SnapTapEnabled = state.Enabled;
        _snapTapPairs.Clear();
        var byId = _snapTapChoices.ToDictionary(key => key.KeyId);
        foreach (var pair in state.Pairs)
            _snapTapPairs.Add(new(_snapTapChoices, byId[pair.KeyId1], byId[pair.KeyId2], pair.Mode)
                { SupportsCompareLevel = SupportsAnalog });
        _confirmedSnapTap = state;
    }

    internal static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentException or
            Win32Exception or System.Runtime.InteropServices.COMException or TimeoutException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
