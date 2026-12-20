using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed record AnalogSnapTapModeOption(byte Mode, string Label);

public sealed class KeyboardSnapTapPairViewModel : INotifyPropertyChanged
{
    private AnalogKeyKeyViewModel? _key1;
    private AnalogKeyKeyViewModel? _key2;
    private int _modeIndex;

    public KeyboardSnapTapPairViewModel(
        IReadOnlyList<AnalogKeyKeyViewModel> choices,
        AnalogKeyKeyViewModel? key1 = null,
        AnalogKeyKeyViewModel? key2 = null,
        byte mode = 0)
    {
        Choices = choices;
        _key1 = key1;
        _key2 = key2;
        _modeIndex = Math.Clamp(mode, (byte)0, (byte)4);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<AnalogKeyKeyViewModel> Choices { get; }
    public IReadOnlyList<AnalogSnapTapModeOption> ModeOptions => BuildModeOptions();

    internal static IReadOnlyList<AnalogSnapTapModeOption> BuildModeOptions() =>
    [
        new(0, AppStrings.Text("AnalogSnapTapModeLastInput")),
        new(1, AppStrings.Text("AnalogSnapTapModePrioLeft")),
        new(2, AppStrings.Text("AnalogSnapTapModePrioRight")),
        new(3, AppStrings.Text("AnalogSnapTapModeNeutral")),
        new(4, AppStrings.Text("AnalogSnapTapModeCompareLevel")),
    ];
    public AnalogKeyKeyViewModel? Key1
    {
        get => _key1;
        set => SetField(ref _key1, value);
    }
    public AnalogKeyKeyViewModel? Key2
    {
        get => _key2;
        set => SetField(ref _key2, value);
    }
    public int SelectedModeIndex
    {
        get => _modeIndex;
        set => SetField(ref _modeIndex, Math.Clamp(value, 0, 4));
    }
    public byte Mode => (byte)_modeIndex;

    private void SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}

/// <summary>
/// Per-key analog editor for the protocol-25 02D0 keyboard page. The HID page's editor is
/// coupled to RazerHidDeviceViewModel, so this keeps the same wire protocol and view models
/// without moving the keyboard off its working polling/lighting/macro page.
/// </summary>
public sealed class KeyboardAnalogViewModel : INotifyPropertyChanged
{
    private const ushort ProductId = 0x02D0;
    private const double ToleranceMillimeters = 0.05;
    private static readonly byte[] DeadZonePresets = [0x03, 0x05, 0x08];
    private readonly Func<RazerKeyboardService> _serviceFactory;
    private readonly AnalogKeyboardLayout _layout;
    private readonly List<AnalogKeyKeyViewModel> _keys = [];
    private readonly List<AnalogKeyKeyViewModel> _snapTapChoices = [];
    private readonly ObservableCollection<AnalogKeyRowViewModel> _rows = [];
    private readonly ObservableCollection<KeyboardSnapTapPairViewModel> _snapTapPairs = [];
    private bool _isBusy;
    private bool _globalLoaded;
    private bool _snapTapLoaded;
    private bool _continuousRapidTrigger;
    private bool _appliedContinuousRapidTrigger;
    private int _bottomDeadZoneIndex = 1;
    private int _appliedBottomDeadZoneIndex = 1;
    private byte _appliedDeadZoneRaw = 0x05;
    private bool _snapTapEnabled;
    private bool _confirmedSnapTapEnabled;
    private RazerAnalogSnapTapPair[] _confirmedSnapTapPairs = [];
    private double _actuationMillimeters = 2.0;
    private bool _rapidTriggerEnabled;
    private double _rapidTriggerDownMillimeters = 0.3;
    private double _rapidTriggerUpMillimeters = 0.3;
    private byte? _lastFirstSelectedKeyId;
    private byte? _profileId;
    private bool _profileLoaded;
    private string _statusText = AppStrings.Text("AnalogKeyLayoutPrompt");

    public KeyboardAnalogViewModel(Func<RazerKeyboardService> serviceFactory)
    {
        _serviceFactory = serviceFactory ?? throw new ArgumentNullException(nameof(serviceFactory));
        if (!AnalogKeyboardLayouts.TryGet(ProductId, out _layout))
            throw new InvalidOperationException("The 02D0 analog layout is missing.");
        foreach (var group in _layout.Keys.GroupBy(key => key.Row).OrderBy(group => group.Key))
        {
            var keys = group
                .Select(key => new AnalogKeyKeyViewModel(
                    key.KeyId, key.Label, Math.Max(32, 44 * key.WidthUnits)))
                .ToArray();
            _keys.AddRange(keys);
            _rows.Add(new AnalogKeyRowViewModel(group.Key, keys));
        }
        _snapTapChoices.AddRange(_keys.Where(key => key.KeyId is not (127 or 129)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public IReadOnlyList<AnalogKeyRowViewModel> Rows => _rows;
    public IReadOnlyList<KeyboardSnapTapPairViewModel> SnapTapPairs => _snapTapPairs;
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
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanApplySelection));
            OnPropertyChanged(nameof(CanApplyGlobal));
            OnPropertyChanged(nameof(CanApplySnapTap));
            OnPropertyChanged(nameof(CanAddSnapTapPair));
            OnPropertyChanged(nameof(CanReadSnapTap));
        }
    }

    public bool CanEdit => !IsBusy;
    public bool CanApplySelection => !IsBusy && SelectedCount > 0;
    public bool CanApplyGlobal => !IsBusy && _globalLoaded;
    public bool CanApplySnapTap => !IsBusy && _snapTapLoaded;
    public bool CanReadSnapTap => !IsBusy;
    public bool CanAddSnapTapPair => CanApplySnapTap && _snapTapPairs.Count < RazerAnalogKeyProtocol.MaxSnapTapPairs;
    public int SnapTapPairLimit => RazerAnalogKeyProtocol.MaxSnapTapPairs;
    public string SnapTapPairHelp => AppStrings.FormatText("AnalogKeyPairHelp", SnapTapPairLimit);
    public int SelectedCount => _keys.Count(key => key.IsSelected);
    public string SelectionText => SelectedCount == 0
        ? AppStrings.Text("AnalogKeyNoneSelected")
        : AppStrings.FormatText("AnalogKeySelectedCount", SelectedCount);

    public double ActuationMillimeters
    {
        get => _actuationMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            SetField(ref _actuationMillimeters, Math.Clamp(value, 0.1, 4.0));
        }
    }

    public bool RapidTriggerEnabled
    {
        get => _rapidTriggerEnabled;
        set => SetField(ref _rapidTriggerEnabled, value);
    }

    public double RapidTriggerDownMillimeters
    {
        get => _rapidTriggerDownMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            SetField(ref _rapidTriggerDownMillimeters, Math.Clamp(value, 0.1, 4.0));
        }
    }

    public double RapidTriggerUpMillimeters
    {
        get => _rapidTriggerUpMillimeters;
        set
        {
            if (!double.IsFinite(value)) return;
            SetField(ref _rapidTriggerUpMillimeters, Math.Clamp(value, 0.1, 4.0));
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

    public void SynchronizeSelection(bool force = false)
    {
        var first = _keys.FirstOrDefault(key => key.IsSelected);
        if (first is null)
        {
            _lastFirstSelectedKeyId = null;
        }
        else if (force || _lastFirstSelectedKeyId != first.KeyId)
        {
            ActuationMillimeters = first.ActuationMillimeters;
            RapidTriggerEnabled = first.RapidTriggerEnabled;
            RapidTriggerDownMillimeters = first.RapidTriggerDownSensitivityMillimeters;
            RapidTriggerUpMillimeters = first.RapidTriggerUpSensitivityMillimeters;
            _lastFirstSelectedKeyId = first.KeyId;
        }
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionText));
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
        _snapTapPairs.Add(new KeyboardSnapTapPairViewModel(_snapTapChoices));
        OnPropertyChanged(nameof(CanAddSnapTapPair));
        StatusText = AppStrings.Text("SnapTapNeedTwoKeys");
    }

    public void RemoveSnapTapPair(KeyboardSnapTapPairViewModel pair)
    {
        if (!_snapTapPairs.Remove(pair)) return;
        OnPropertyChanged(nameof(CanAddSnapTapPair));
        if (_snapTapPairs.Count == 0) SnapTapEnabled = false;
    }

    public async Task LoadAsync(CancellationToken cancellationToken = default) =>
        await LoadForProfileAsync(null, cancellationToken).ConfigureAwait(true);

    public async Task RefreshForProfileAsync(
        byte profileId,
        CancellationToken cancellationToken = default)
    {
        if (profileId == 0 || (_profileLoaded && _profileId == profileId) || IsBusy) return;
        await LoadForProfileAsync(profileId, cancellationToken).ConfigureAwait(true);
    }

    private async Task<bool> EnsureActiveProfileAsync(CancellationToken cancellationToken)
    {
        try
        {
            var active = await _serviceFactory().ResolveActiveProfileIdAsync(cancellationToken)
                .ConfigureAwait(true);
            if (_profileLoaded && _profileId == active) return true;
            await LoadForProfileAsync(active, cancellationToken).ConfigureAwait(true);
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = exception.Message;
            return false;
        }
    }

    private async Task<bool> LoadForProfileAsync(byte? requestedProfile, CancellationToken cancellationToken)
    {
        if (IsBusy) return false;
        IsBusy = true;
        _profileLoaded = false;
        var loaded = false;
        try
        {
            var service = _serviceFactory();
            var profile = requestedProfile is { } requested && requested != 0
                ? requested
                : await service.ResolveActiveProfileIdAsync(cancellationToken).ConfigureAwait(true);
            var ids = _keys.Select(key => key.KeyId).ToArray();
            var actuations = await service.GetMappingActuationsAsync(ids, cancellationToken, profile)
                .ConfigureAwait(true);
            foreach (var key in _keys)
            {
                if (!actuations.TryGetValue(key.KeyId, out var band)) continue;
                key.ActuationMillimeters = Math.Round(
                    RazerAnalogActuationCatalog.ToMillimeters(ProductId, band.Press), 1,
                    MidpointRounding.AwayFromZero);
            }

            var read = 0;
            foreach (var batch in ids.Chunk(RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(ProductId)))
            {
                var table = await service.GetAnalogKeyRapidTriggersAsync(batch, cancellationToken, profile)
                    .ConfigureAwait(true);
                var byId = _keys.ToDictionary(key => key.KeyId);
                foreach (var entry in table.Entries)
                {
                    if (!byId.TryGetValue(entry.KeyId, out var key)) continue;
                    key.RapidTriggerEnabled = entry.Enabled;
                    var down = entry.DownSensitivity != 0 ? entry.DownSensitivity : entry.UpSensitivity;
                    var up = entry.UpSensitivity != 0 ? entry.UpSensitivity : entry.DownSensitivity;
                    key.RapidTriggerDownSensitivityMillimeters = Math.Round(
                        RazerAnalogKeyProtocol.ToMillimeters(down), 1, MidpointRounding.AwayFromZero);
                    key.RapidTriggerUpSensitivityMillimeters = Math.Round(
                        RazerAnalogKeyProtocol.ToMillimeters(up), 1, MidpointRounding.AwayFromZero);
                    if (actuations.ContainsKey(entry.KeyId)) read++;
                }
            }

            if (actuations.Count == 0 || read != actuations.Count)
                throw new InvalidDataException("The keyboard did not return the 02D0 analog key table.");
            _profileId = profile;
            _profileLoaded = true;
            loaded = true;

            try
            {
                var continuous = await service.GetAnalogKeyContinuousRapidTriggerAsync(cancellationToken, profile)
                    .ConfigureAwait(true);
                var deadZone = await service.GetAnalogKeyBottomDeadZoneAsync(cancellationToken, profile)
                    .ConfigureAwait(true);
                ContinuousRapidTrigger = continuous.Enabled;
                _appliedContinuousRapidTrigger = continuous.Enabled;
                var deadZoneIndex = Array.IndexOf(DeadZonePresets, deadZone.Value);
                BottomDeadZoneIndex = deadZoneIndex;
                _appliedBottomDeadZoneIndex = deadZoneIndex;
                _appliedDeadZoneRaw = deadZone.Value;
                _globalLoaded = deadZoneIndex >= 0;
                if (deadZoneIndex < 0)
                    StatusText = AppStrings.FormatText("RazerHidAnalogDeadZoneUnknown", deadZone.Value);
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _globalLoaded = false;
                StatusText = exception.Message;
            }

            try
            {
                var snapTap = await service.GetAnalogSnapTapAsync(cancellationToken, profile).ConfigureAwait(true);
                SetSnapTapState(snapTap);
                _snapTapLoaded = true;
            }
            catch (Exception exception) when (IsExpected(exception))
            {
                _snapTapLoaded = false;
                StatusText = exception.Message;
            }

            if (_globalLoaded && _snapTapLoaded)
                StatusText = AppStrings.FormatText("AnalogKeyReadCount", read);
            SynchronizeSelection(force: true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            StatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanApplyGlobal));
            OnPropertyChanged(nameof(CanApplySnapTap));
            OnPropertyChanged(nameof(CanAddSnapTapPair));
        }
        return loaded;
    }

    public async Task ApplySelectionAsync(CancellationToken cancellationToken = default)
    {
        var targets = _keys.Where(key => key.IsSelected).ToArray();
        if (IsBusy || targets.Length == 0) return;
        if (!await EnsureActiveProfileAsync(cancellationToken).ConfigureAwait(true)) return;
        var profile = _profileId ?? RazerHidMappingProtocol.ProfileId;
        var desiredBand = RazerAnalogActuationCatalog.Create(ProductId, ActuationMillimeters);
        var down = RazerAnalogKeyProtocol.ToThreshold(RapidTriggerDownMillimeters);
        var up = RazerAnalogKeyProtocol.ToThreshold(RapidTriggerUpMillimeters);
        var actuationChanged = targets.Where(key =>
            Math.Abs(key.ActuationMillimeters - ActuationMillimeters) > ToleranceMillimeters).ToArray();
        var rapidChanged = targets.Where(key =>
            key.RapidTriggerEnabled != RapidTriggerEnabled ||
            Math.Abs(key.RapidTriggerDownSensitivityMillimeters - RapidTriggerDownMillimeters) >
                ToleranceMillimeters ||
            Math.Abs(key.RapidTriggerUpSensitivityMillimeters - RapidTriggerUpMillimeters) >
                ToleranceMillimeters).ToArray();
        if (actuationChanged.Length == 0 && rapidChanged.Length == 0)
        {
            StatusText = AppStrings.Text("BlackSharkSaved");
            return;
        }

        var previousBands = actuationChanged.ToDictionary(
            key => key.KeyId,
            key => RazerAnalogActuationCatalog.Create(ProductId, key.ActuationMillimeters));
        var previousRapid = rapidChanged.ToDictionary(
            key => key.KeyId,
            key => new RazerAnalogRapidTrigger(
                key.KeyId,
                key.RapidTriggerEnabled,
                RazerAnalogKeyProtocol.ToThreshold(key.RapidTriggerUpSensitivityMillimeters),
                RazerAnalogKeyProtocol.ToThreshold(key.RapidTriggerDownSensitivityMillimeters)));
        IsBusy = true;
        try
        {
            var service = _serviceFactory();
            foreach (var key in actuationChanged)
                await service.SetMappingActuationAsync(
                    key.KeyId, 0, desiredBand, cancellationToken, profile)
                    .ConfigureAwait(true);
            foreach (var batch in rapidChanged.Chunk(RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(ProductId)))
                await service.SetAnalogKeyRapidTriggersAsync(
                    batch.Select(key => new RazerAnalogRapidTrigger(
                        key.KeyId, RapidTriggerEnabled, up, down)).ToArray(), cancellationToken, profile)
                    .ConfigureAwait(true);

            if (actuationChanged.Length > 0)
            {
                var actual = await service.GetMappingActuationsAsync(
                    actuationChanged.Select(key => key.KeyId).ToArray(), cancellationToken, profile)
                    .ConfigureAwait(true);
                if (actuationChanged.Any(key => !actual.TryGetValue(key.KeyId, out var band) ||
                    Math.Abs(RazerAnalogActuationCatalog.ToMillimeters(ProductId, band.Press) -
                        ActuationMillimeters) > ToleranceMillimeters))
                    throw new InvalidDataException("Analog actuation readback did not match the requested value.");
            }

            if (rapidChanged.Length > 0)
            {
                var actualById = new Dictionary<byte, RazerAnalogRapidTrigger>();
                var ids = rapidChanged.Select(key => key.KeyId).ToArray();
                foreach (var batch in ids.Chunk(RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(ProductId)))
                {
                    var table = await service.GetAnalogKeyRapidTriggersAsync(batch, cancellationToken, profile)
                        .ConfigureAwait(true);
                    foreach (var entry in table.Entries) actualById[entry.KeyId] = entry;
                }
                if (rapidChanged.Any(key => !actualById.TryGetValue(key.KeyId, out var entry) ||
                    entry.Enabled != RapidTriggerEnabled ||
                    (RapidTriggerEnabled &&
                        (Math.Abs(RazerAnalogKeyProtocol.ToMillimeters(entry.DownSensitivity) -
                            RapidTriggerDownMillimeters) > ToleranceMillimeters ||
                         Math.Abs(RazerAnalogKeyProtocol.ToMillimeters(entry.UpSensitivity) -
                            RapidTriggerUpMillimeters) > ToleranceMillimeters))))
                    throw new InvalidDataException("Rapid Trigger readback did not match the requested value.");
            }

            foreach (var key in targets)
            {
                key.ActuationMillimeters = ActuationMillimeters;
                key.RapidTriggerEnabled = RapidTriggerEnabled;
                key.RapidTriggerDownSensitivityMillimeters = RapidTriggerDownMillimeters;
                key.RapidTriggerUpSensitivityMillimeters = RapidTriggerUpMillimeters;
            }
            StatusText = AppStrings.FormatText("AnalogKeyAppliedCount", targets.Length, ValueSummary());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var restored = await RestoreSelectionAsync(previousBands, previousRapid, profile).ConfigureAwait(true);
            if (!restored)
                StatusText = AppStrings.FormatText("AnalogKeyApplyMismatch", targets.Length);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            var restored = await RestoreSelectionAsync(previousBands, previousRapid, profile).ConfigureAwait(true);
            StatusText = restored
                ? exception.Message
                : AppStrings.FormatText("AnalogKeyApplyMismatch", targets.Length);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task<bool> RestoreSelectionAsync(
        IReadOnlyDictionary<byte, RazerAnalogActuation> previousBands,
        IReadOnlyDictionary<byte, RazerAnalogRapidTrigger> previousRapid,
        byte profile)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            var service = _serviceFactory();
            foreach (var (keyId, band) in previousBands)
                await service.SetMappingActuationAsync(keyId, 0, band, timeout.Token, profile)
                    .ConfigureAwait(true);
            foreach (var batch in previousRapid.Values.Chunk(
                RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(ProductId)))
                await service.SetAnalogKeyRapidTriggersAsync(batch, timeout.Token, profile)
                    .ConfigureAwait(true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task ApplyGlobalAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplyGlobal || BottomDeadZoneIndex is < 0 or > 2) return;
        if (!await EnsureActiveProfileAsync(cancellationToken).ConfigureAwait(true)) return;
        var profile = _profileId ?? RazerHidMappingProtocol.ProfileId;
        var previousContinuous = _appliedContinuousRapidTrigger;
        var previousDeadZone = _appliedBottomDeadZoneIndex;
        var previousDeadZoneRaw = _appliedDeadZoneRaw;
        var requestedContinuous = ContinuousRapidTrigger;
        var requestedDeadZone = BottomDeadZoneIndex;
        IsBusy = true;
        try
        {
            var service = _serviceFactory();
            await service.SetAnalogKeyContinuousRapidTriggerAsync(
                requestedContinuous, cancellationToken, profile)
                .ConfigureAwait(true);
            await service.SetAnalogKeyBottomDeadZoneAsync(
                DeadZonePresets[requestedDeadZone], cancellationToken, profile).ConfigureAwait(true);
            var continuous = await service.GetAnalogKeyContinuousRapidTriggerAsync(cancellationToken, profile)
                .ConfigureAwait(true);
            var deadZone = await service.GetAnalogKeyBottomDeadZoneAsync(cancellationToken, profile)
                .ConfigureAwait(true);
            if (continuous.Enabled != requestedContinuous ||
                deadZone.Value != DeadZonePresets[requestedDeadZone])
                throw new InvalidDataException("Analog global settings readback did not match.");
            _appliedContinuousRapidTrigger = requestedContinuous;
            _appliedBottomDeadZoneIndex = requestedDeadZone;
            _appliedDeadZoneRaw = DeadZonePresets[requestedDeadZone];
            StatusText = AppStrings.FormatText(
                "AnalogKeyGlobalApplied",
                AppStrings.Text(requestedContinuous ? "DiagnosticProtocolEnabled" : "DiagnosticProtocolDisabled"),
                BottomDeadZoneOptions[requestedDeadZone]);
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                var service = _serviceFactory();
                await service.SetAnalogKeyContinuousRapidTriggerAsync(
                    previousContinuous, timeout.Token, profile)
                    .ConfigureAwait(true);
                if (previousDeadZoneRaw is 0x03 or 0x05 or 0x08)
                    await service.SetAnalogKeyBottomDeadZoneAsync(
                        previousDeadZoneRaw, timeout.Token, profile).ConfigureAwait(true);
            }
            catch (Exception)
            {
                _globalLoaded = false;
            }
            ContinuousRapidTrigger = previousContinuous;
            BottomDeadZoneIndex = previousDeadZone;
            if (!(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
                StatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ApplySnapTapAsync(CancellationToken cancellationToken = default)
    {
        if (!CanApplySnapTap) return;
        if (!await EnsureActiveProfileAsync(cancellationToken).ConfigureAwait(true)) return;
        var profile = _profileId ?? RazerHidMappingProtocol.ProfileId;
        var pairs = new List<RazerAnalogSnapTapPair>(_snapTapPairs.Count);
        var used = new HashSet<byte>();
        foreach (var pair in _snapTapPairs)
        {
            if (pair.Key1 is null && pair.Key2 is null) continue;
            if (pair.Key1 is null || pair.Key2 is null)
            {
                StatusText = AppStrings.Text("SnapTapNeedTwoKeys");
                return;
            }
            if (pair.Key1.KeyId == pair.Key2.KeyId)
            {
                StatusText = AppStrings.Text("SnapTapDuplicateInPair");
                return;
            }
            if (!used.Add(pair.Key1.KeyId) || !used.Add(pair.Key2.KeyId))
            {
                StatusText = AppStrings.Text("SnapTapDuplicateAcrossPairs");
                return;
            }
            pairs.Add(new RazerAnalogSnapTapPair(pair.Key1.KeyId, pair.Key2.KeyId, pair.Mode));
        }
        if (SnapTapEnabled && pairs.Count == 0)
        {
            StatusText = AppStrings.Text("SnapTapNeedPairBeforeEnable");
            return;
        }

        var previousEnabled = _confirmedSnapTapEnabled;
        var previousPairs = _confirmedSnapTapPairs;
        var requestedEnabled = SnapTapEnabled;
        IsBusy = true;
        try
        {
            var service = _serviceFactory();
            await service.SetAnalogSnapTapAsync(
                requestedEnabled, pairs, cancellationToken, profile).ConfigureAwait(true);
            var applied = await service.GetAnalogSnapTapAsync(cancellationToken, profile).ConfigureAwait(true);
            if (applied.Enabled != requestedEnabled || !applied.Pairs.SequenceEqual(pairs))
                throw new InvalidDataException("Snap Tap readback did not match the requested pairs.");
            _confirmedSnapTapEnabled = requestedEnabled;
            _confirmedSnapTapPairs = pairs.ToArray();
            StatusText = AppStrings.FormatText("SnapTapAppliedCount", pairs.Count);
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await _serviceFactory().SetAnalogSnapTapAsync(
                    previousEnabled, previousPairs, timeout.Token, profile).ConfigureAwait(true);
                SetSnapTapState(new RazerAnalogSnapTapState(0, previousEnabled, previousPairs));
            }
            catch (Exception)
            {
                _snapTapLoaded = false;
            }
            if (!(exception is OperationCanceledException && cancellationToken.IsCancellationRequested))
                StatusText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CanApplySnapTap));
            OnPropertyChanged(nameof(CanAddSnapTapPair));
        }
    }

    private void SetSnapTapState(RazerAnalogSnapTapState state)
    {
        SnapTapEnabled = state.Enabled;
        _snapTapPairs.Clear();
        var byId = _snapTapChoices.ToDictionary(key => key.KeyId);
        foreach (var pair in state.Pairs)
        {
            byId.TryGetValue(pair.KeyId1, out var key1);
            byId.TryGetValue(pair.KeyId2, out var key2);
            _snapTapPairs.Add(new KeyboardSnapTapPairViewModel(
                _snapTapChoices, key1, key2, pair.Mode));
        }
        _confirmedSnapTapEnabled = state.Enabled;
        _confirmedSnapTapPairs = state.Pairs.ToArray();
        OnPropertyChanged(nameof(SnapTapPairs));
        OnPropertyChanged(nameof(CanAddSnapTapPair));
    }

    private string ValueSummary() => AppStrings.FormatText(
        RapidTriggerEnabled ? "AnalogKeyTooltip" : "AnalogKeyTooltipRapidTriggerOff",
        ActuationMillimeters,
        RapidTriggerDownMillimeters,
        RapidTriggerUpMillimeters);

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or UnauthorizedAccessException or ArgumentOutOfRangeException or
            System.ComponentModel.Win32Exception;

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
