using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private const byte AnalogKeyDataType = 0x00;
    private const double AnalogKeyToleranceMillimeters = 0.05;
    private readonly ObservableCollection<AnalogKeyRowViewModel> _analogKeyRows = [];
    private readonly List<AnalogKeyKeyViewModel> _analogKeyKeys = [];
    private AnalogKeyboardLayout? _analogKeyLayout;
    private StudioKeyboardVisual? _analogKeyVisual;
    private bool _analogKeyLayoutLoaded;
    private byte? _analogKeyProfileId;
    private byte? _analogKeymap;
    private bool IsAnalogKeypad => Connection.Definition.ProductId == 0x02EB;
    private bool _analogKeyVisualLoaded;
    private bool _updatingAnalogKeySelection;
    private byte? _lastFirstSelectedKeyId;
    private bool _isAnalogKeyBusy;
    private bool _analogKeyContinuousRapidTrigger;
    private bool _confirmedHuntsmanV3ProKeyL;
    private byte? _analogKeyBottomDeadZone;
    private byte? _analogDeadZoneReported;
    private bool _analogDeadZoneUnreadable;
    private double _analogKeyBottomDeadZoneMillimeters = 0.3;
    private double _analogKeyActuationPointMillimeters = 2.0;
    private bool _analogKeyRapidTriggerEnabled;
    private double _analogKeyRapidTriggerDownSensitivityMillimeters = 0.3;
    private double _analogKeyRapidTriggerUpSensitivityMillimeters = 0.3;
    private string _analogKeyLayoutStatusText = AppStrings.Text("AnalogKeyLayoutPrompt");
    private string? _lastAnalogAppliedSummary;

    public Visibility AnalogKeyVisibility => VisibleWhen(IsSnapTapOnly || HasAny(
        RazerHidBackendCapability.AnalogKeyRead, RazerHidBackendCapability.AnalogKeyWrite));
    public Visibility KeyEditorVisibility => MappingVisibility == Visibility.Visible ? Visibility.Visible : AnalogKeyVisibility;
    public Visibility AnalogKeyWriteVisibility => VisibleWhen(Has(RazerHidBackendCapability.AnalogKeyWrite));
    public Visibility AnalogKeyLayoutVisibility => VisibleWhen(_analogKeyLayout is not null);
    public Visibility AnalogKeyLayoutMissingVisibility => VisibleWhen(!IsSnapTapOnly && _analogKeyLayout is null);
    public Visibility AnalogGlobalsVisibility => VisibleWhen(!IsSnapTapOnly);
    public Visibility AnalogKeyVisualVisibility => VisibleWhen(_analogKeyVisual is not null);
    public Visibility AnalogKeyFallbackVisibility => VisibleWhen(_analogKeyVisual is null);
    public Visibility AnalogKeyBottomDeadZoneVisibility =>
        VisibleWhen(_analogKeyLayout?.SupportsBottomDeadZone == true);
    internal StudioKeyboardVisual? AnalogKeyVisual => _analogKeyVisual;
    public string AnalogKeyLayoutName => _analogKeyLayout?.Name ?? string.Empty;
    public IReadOnlyList<AnalogKeyRowViewModel> AnalogKeyRows => _analogKeyRows;

    public bool AnalogKeyContinuousRapidTrigger
    {
        get => _analogKeyContinuousRapidTrigger;
        set => SetField(ref _analogKeyContinuousRapidTrigger, value);
    }

    public double AnalogKeyBottomDeadZoneMillimeters
    {
        get => _analogKeyBottomDeadZoneMillimeters;
        set
        {
            // Clearing a NumberBox sends NaN; keep the last valid value.
            if (double.IsNaN(value))
            {
                return;
            }

            var snapped = Math.Round(
                Math.Clamp(value, 0.1, 1.0), 1, MidpointRounding.AwayFromZero);
            if (!SetField(ref _analogKeyBottomDeadZoneMillimeters, snapped))
            {
                return;
            }

            _analogKeyBottomDeadZone = RazerAnalogKeyProtocol.ToBottomDeadZone(snapped);
            _analogDeadZoneReported = null;
            NotifyAnalogDeadZone();
        }
    }

    public string AnalogDeadZoneStatusText => _analogDeadZoneUnreadable
        ? AppStrings.Text("RazerHidAnalogDeadZoneUnreadable")
        : _analogDeadZoneReported is byte raw &&
            raw is < RazerAnalogKeyProtocol.MinimumBottomDeadZone
                or > RazerAnalogKeyProtocol.MaximumBottomDeadZone
            ? AppStrings.FormatText("RazerHidAnalogDeadZoneUnknown", raw / 10d)
            : string.Empty;

    public Visibility AnalogDeadZoneUnknownVisibility => VisibleWhen(AnalogDeadZoneStatusText.Length > 0);

    private void SetAnalogDeadZone(byte? value)
    {
        _analogDeadZoneReported = value;
        if (value is byte raw &&
            raw is >= RazerAnalogKeyProtocol.MinimumBottomDeadZone
                and <= RazerAnalogKeyProtocol.MaximumBottomDeadZone)
        {
            _analogKeyBottomDeadZone = raw;
            _analogKeyBottomDeadZoneMillimeters =
                RazerAnalogKeyProtocol.BottomDeadZoneMillimeters(raw);
            OnPropertyChanged(nameof(AnalogKeyBottomDeadZoneMillimeters));
        }
        NotifyAnalogDeadZone();
    }

    private void NotifyAnalogDeadZone()
    {
        OnPropertyChanged(nameof(KeypadDeadZoneIndex));
        OnPropertyChanged(nameof(AnalogDeadZoneStatusText));
        OnPropertyChanged(nameof(AnalogDeadZoneUnknownVisibility));
    }

    public double AnalogKeyActuationPointMillimeters
    {
        get => _analogKeyActuationPointMillimeters;
        set => SetAnalogMillimeters(ref _analogKeyActuationPointMillimeters, value);
    }

    public bool AnalogKeyRapidTriggerEnabled
    {
        get => _analogKeyRapidTriggerEnabled;
        set { if (SetField(ref _analogKeyRapidTriggerEnabled, value)) PreviewAnalogSelection(); }
    }

    public double AnalogKeyRapidTriggerDownSensitivityMillimeters
    {
        get => _analogKeyRapidTriggerDownSensitivityMillimeters;
        set => SetAnalogMillimeters(ref _analogKeyRapidTriggerDownSensitivityMillimeters, value);
    }

    public double AnalogKeyRapidTriggerUpSensitivityMillimeters
    {
        get => _analogKeyRapidTriggerUpSensitivityMillimeters;
        set => SetAnalogMillimeters(ref _analogKeyRapidTriggerUpSensitivityMillimeters, value);
    }

    private void SetAnalogMillimeters(ref double field, double value, [CallerMemberName] string? property = null)
    {
        if (double.IsFinite(value) && SetField(ref field, Math.Clamp(value, 0.1, 4.0), property)) PreviewAnalogSelection();
    }

    public string AnalogKeyLayoutStatusText
    {
        get => _analogKeyLayoutStatusText;
        internal set => SetField(ref _analogKeyLayoutStatusText, value);
    }

    internal int SelectedAnalogKeyCount => _analogKeyKeys.Count(key => key.IsSelected);
    public string AnalogKeySelectionText => AnalogKeyKeyViewModel.SelectionText(_analogKeyKeys);
    public bool CanApplyAnalogKeySelection => CanEditAnalogKey && SelectedAnalogKeyCount > 0 &&
        _analogKeyKeys.All(key => !key.IsSelected || key.HasTriggerReadback);

    internal bool IsAnalogKeyBusy
    {
        get => _isAnalogKeyBusy;
        private set
        {
            var changed = _isAnalogKeyBusy != value;
            SetBusy(ref _isAnalogKeyBusy, value,
                nameof(CanEditAnalogKey), canWriteProperty: nameof(CanApplyAnalogKeySelection));
            if (changed)
            {
                _analogReadRevision++;
                OnPropertyChanged(nameof(CanApplyAnalogSnapTap));
                OnPropertyChanged(nameof(CanAddAnalogSnapTapPair));
                OnPropertyChanged(nameof(CanReadAnalogSnapTap));
                OnPropertyChanged(nameof(CanEditKeypadDeadZone));
            }
        }
    }

    public bool CanEditAnalogKey => CanUse(RazerHidBackendCapability.AnalogKeyWrite) && !IsAnalogKeyBusy && CardReady(RazerHidBackendCapability.AnalogKeyRead);

    internal void SelectAllAnalogKeys() => SetAnalogKeySelection(true);

    internal void ClearAnalogKeySelection() => SetAnalogKeySelection(false);

    internal void SynchronizeAnalogKeySelection() =>
        SynchronizeAnalogKeySelection(force: false);

    private void PreviewAnalogSelection()
    {
        if (AnalogKeyLayoutStatusText == _lastAnalogAppliedSummary) AnalogKeyLayoutStatusText = string.Empty;
        if (_analogSelectionBaseline is not { } baseline) return;
        AnalogKeyKeyViewModel.PreviewSelection(_analogKeyKeys, baseline, AnalogSelectionDraft);
        OnPropertyChanged(nameof(AnalogKeySelectionText));
    }

    private void ShowAnalogSelection(AnalogKeyKeyViewModel first)
    {
        _analogSelectionBaseline = null;
        AnalogKeyActuationPointMillimeters = first.ActuationMillimeters;
        AnalogKeyRapidTriggerEnabled = first.RapidTriggerEnabled;
        AnalogKeyRapidTriggerDownSensitivityMillimeters = first.RapidTriggerDownSensitivityMillimeters;
        AnalogKeyRapidTriggerUpSensitivityMillimeters = first.RapidTriggerUpSensitivityMillimeters;
        _analogSelectionBaseline = AnalogSelectionDraft;
        PreviewAnalogSelection();
    }

    private void SynchronizeAnalogKeySelection(bool force)
    {
        if (_updatingAnalogKeySelection)
        {
            return;
        }

        var ids = _analogKeyKeys.Where(key => key.IsSelected).Select(key => key.KeyId).ToArray();
        var selectionChanged = !_analogSelectionIds.SequenceEqual(ids);
        if (selectionChanged)
        {
            _analogSelectionIds = ids;
            _analogSelectionRevision++;
        }
        var first = _analogKeyKeys.FirstOrDefault(key => key.IsSelected);
        if (first is not null &&
            (force || selectionChanged || _lastFirstSelectedKeyId is null || first.KeyId != _lastFirstSelectedKeyId))
        {
            ShowAnalogSelection(first);
        }

        _lastFirstSelectedKeyId = first?.KeyId;
        SynchronizeAnalogDynamicKeystrokeKey(first);
        if (first is null)
        {
            _analogSelectionBaseline = null;
            if (AnalogKeyLayoutStatusText == _lastAnalogAppliedSummary) AnalogKeyLayoutStatusText = string.Empty;
        }
        OnPropertyChanged(nameof(SelectedAnalogKeyCount));
        OnPropertyChanged(nameof(AnalogKeySelectionText));
        OnPropertyChanged(nameof(CanApplyAnalogKeySelection));
    }

    public async Task LoadAnalogKeyAsync(CancellationToken cancellationToken = default)
    {
        InitializeAnalogKeyLayout();
        if (MappingVisibility != Visibility.Visible) _ = LoadAnalogKeyVisualAsync(cancellationToken);
        if (!CanReadAnalogSnapTap)
        {
            return;
        }

        IsAnalogKeyBusy = true;
        try
        {
            await RefreshAnalogKeyAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (IsSnapTapOnly)
            {
                _analogSnapTapAvailable = false;
                AnalogSnapTapStatusText = LocalizeProtocolError(exception);
                return;
            }
            AnalogKeyLayoutStatusText = LocalizeProtocolError(
                exception, RazerHidBackendCapability.AnalogKeyRead);
        }
        finally
        {
            IsAnalogKeyBusy = false;
        }
    }

    private async Task LoadAnalogKeyVisualAsync(CancellationToken cancellationToken)
    {
        if (_analogKeyVisualLoaded || _analogKeyLayout is null)
        {
            return;
        }

        _analogKeyVisualLoaded = true;
        try
        {
            var visual = await RazerMappingAssetService.Shared.GetAsync(
                Connection.Definition.ProductId,
                RazerMappingDeviceKind.Keyboard,
                cancellationToken: cancellationToken).ConfigureAwait(true);
            if (visual.Keyboard?.Visual is not { Paths.Count: > 0 } keyboard)
            {
                return;
            }

            _analogKeyVisual = keyboard;
            OnPropertyChanged(nameof(AnalogKeyVisual));
            OnPropertyChanged(nameof(AnalogKeyVisualVisibility));
            OnPropertyChanged(nameof(AnalogKeyFallbackVisibility));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _analogKeyVisualLoaded = false;
        }
        catch (Exception)
        {
            // The SVG is optional art. Keep the rectangular fallback when it is unavailable.
        }
    }

    [ProfileSetting("keyboard.analog-key", DeviceCategory.Keyboard, powerScoped: true)]
    public Task ApplyAnalogKeyAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.AnalogKeyWrite,
            () => IsAnalogKeyBusy, value => IsAnalogKeyBusy = value,
            async () =>
            {
                var previousRapidTrigger = _confirmedAnalogContinuous ?? AnalogKeyContinuousRapidTrigger;
                var previousDeadZone = _confirmedAnalogDeadZone;
                var requestedContinuous = AnalogKeyContinuousRapidTrigger;
                var requestedDeadZone = _analogKeyBottomDeadZone;
                var profile = _getActiveProfile?.Invoke();
                var previousProfile = ReadProfile(settings => settings.Keyboard.AnalogKeyEnabled, profile);
                var profileId = await ResolveAnalogKeyProfileIdAsync(cancellationToken);
                if (profileId != _analogKeyProfileId)
                    throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
                // Use the same two-copy transaction as profile replay. A physical slot
                // switch after the first write must also undo the old preset.
                Task SetContinuousAsync(bool enabled, CancellationToken token) =>
                    RazerHidDeviceService.UsesOnboardProfilePointer(Connection.Definition.ProductId)
                        ? _service.RunExclusiveAsync(Connection, ct => RazerKeyboardContinuousRapidTrigger.ApplyAsync(
                            _service, Connection, profileId, enabled, ct), token)
                        : _service.SetAnalogKeyContinuousRapidTriggerAsync(Connection, profileId, enabled, token);
                await SetContinuousAsync(requestedContinuous, cancellationToken);
                if (requestedDeadZone is { } deadZone)
                {
                    await _service.SetAnalogKeyBottomDeadZoneAsync(
                        Connection, profileId, deadZone, cancellationToken,
                        mirrorActiveSlot: true);
                }
                // The global apply writes two short settings. Reading the whole
                // per-key layout here makes a busy 0x99 response roll back a write
                // that already succeeded; per-key values have their own apply path.
                await SaveProfileAsync(
                    settings => settings.Keyboard.AnalogKeyEnabled = requestedContinuous,
                    settings => settings.Keyboard.AnalogKeyEnabled = previousProfile,
                    () =>
                    {
                        AnalogKeyContinuousRapidTrigger = previousRapidTrigger;
                        SetAnalogDeadZone(previousDeadZone);
                    },
                    async token =>
                    {
                        await SetContinuousAsync(previousRapidTrigger, token);
                        if (previousDeadZone is { } deadZoneToRestore)
                        {
                            await _service.SetAnalogKeyBottomDeadZoneAsync(
                                Connection, profileId, deadZoneToRestore, token,
                                mirrorActiveSlot: true);
                        }
                    },
                    cancellationToken, profile);
                var rapidTrigger = AnalogKeyContinuousRapidTrigger
                    ? AppStrings.Text("DiagnosticProtocolEnabled")
                    : AppStrings.Text("DiagnosticProtocolDisabled");
                _confirmedAnalogContinuous = requestedContinuous;
                _confirmedAnalogDeadZone = requestedDeadZone;
                AnalogKeyLayoutStatusText = _lastAnalogAppliedSummary = _analogKeyBottomDeadZone is null
                    ? AppStrings.FormatText("AnalogKeySettingsAppliedNoDeadZone", rapidTrigger)
                    : AppStrings.FormatText(
                        "AnalogKeySettingsApplied", rapidTrigger, AnalogKeyBottomDeadZoneMillimeters);
            }, cancellationToken);

    public Task ApplyAnalogKeyToSelectionAsync(CancellationToken cancellationToken = default) =>
        ApplyAnalogKeyToKeysAsync(_analogKeyKeys.Where(key => key.IsSelected).ToArray(), cancellationToken);

    public Task ApplyAnalogKeyToAllAsync(CancellationToken cancellationToken = default) =>
        ApplyAnalogKeyToKeysAsync(_analogKeyKeys, cancellationToken, all: true);

    private Task ApplyAnalogKeyToKeysAsync(
        IReadOnlyList<AnalogKeyKeyViewModel> keys,
        CancellationToken cancellationToken, bool all = false)
    {
        // The visible selection can change while the device transaction is queued.
        var draft = AnalogSelectionDraft;
        var baseline = _analogSelectionBaseline;
        var revision = _analogSelectionRevision;
        return RunWriteAsync(RazerHidBackendCapability.AnalogKeyWrite,
            () => IsAnalogKeyBusy, value => IsAnalogKeyBusy = value,
            () => _service.RunAnalogKeymapAsync(Connection, _analogKeyProfileId ?? 0, _analogKeymap, async map =>
            {
                if (keys.Count == 0 || map != _analogKeymap || keys.Any(key => !key.HasTriggerReadback))
                    throw new InvalidOperationException(AppStrings.Text("MappingActuationReadRequired"));
                var values = draft.Summary;
                var profileId = await ResolveAnalogKeyProfileIdAsync(cancellationToken);
                if (profileId != _analogKeyProfileId)
                    throw new InvalidOperationException(AppStrings.Text("SettingAutoApplyCancelled"));
                var changeBand = all || baseline?.Actuation != draft.Actuation;
                var actuationKeys = keys.Where(key => changeBand &&
                    Math.Abs(key.ActuationMillimeters - draft.Actuation) > AnalogKeyToleranceMillimeters)
                    .Select(key => key.KeyId).ToArray();
                async Task SaveActuationAsync()
                {
                    if (actuationKeys.Length > 0 && !await Mapping.ApplyActuationToKeysAsync(
                        actuationKeys, 0, draft.Actuation, cancellationToken))
                        throw new IOException(Mapping.ErrorText);
                }

                var rapid = keys.Select(key => key.EditRapid(
                        all || baseline?.RapidTrigger != draft.RapidTrigger ? draft.RapidTrigger : null,
                        all || baseline?.UpSensitivity != draft.UpSensitivity ? draft.UpSensitivity : null,
                        all || baseline?.DownSensitivity != draft.DownSensitivity ? draft.DownSensitivity : null))
                    .OfType<RazerAnalogRapidTrigger>().ToDictionary(entry => entry.KeyId);
                try
                {
                    await AnalogKeyKeyViewModel.WriteRapidBatchesAsync(Connection.Definition.ProductId, keys, rapid.Values,
                        (batch, token) => _service.SetAnalogKeyRapidTriggersAsync(Connection, AnalogKeyDataType,
                            profileId, batch, token, mirrorActiveSlot: true), cancellationToken, SaveActuationAsync);
                }
                catch
                {
                    _analogKeyLayoutLoaded = false;
                    throw;
                }

                foreach (var key in keys)
                {
                    if (changeBand) key.ActuationMillimeters = draft.Actuation;
                    if (rapid.TryGetValue(key.KeyId, out var edited)) key.SetRapid(edited);
                }
                var rememberedKey = keys.FirstOrDefault(key => key.IsSelected) ?? keys[0];
                await RememberAnalogKeyAsync(rememberedKey.KeyId, cancellationToken);

                int read;
                try
                {
                    read = await ReadAnalogKeyLayoutAsync(keys, profileId, cancellationToken);
                }
                catch (Exception exception) when (IsAnalogKeyReadbackFailure(exception))
                {
                    // A readback failure is not a write failure; keep the write capability
                    // so the user can retry instead of losing the whole analog card.
                    AnalogKeyLayoutStatusText = AppStrings.FormatText(
                        "AnalogKeyAppliedUnverified", keys.Count, values);
                    _operationStatusOverride = AnalogKeyLayoutStatusText;
                    return;
                }
                finally
                {
                    // An apply-to-all may finish after the user has selected another key.
                    var expected = revision == _analogSelectionRevision ? draft : _analogSelectionBaseline;
                    if (expected == AnalogSelectionDraft && _analogKeyKeys.FirstOrDefault(key => key.IsSelected) is { } first)
                        ShowAnalogSelection(first);
                }

                var matches = read == keys.Count && keys.All(key =>
                    (!changeBand || Math.Abs(key.ActuationMillimeters - draft.Actuation) <= AnalogKeyToleranceMillimeters) &&
                    (!rapid.TryGetValue(key.KeyId, out var edited) || key.MatchesRapid(edited)));
                if (!matches)
                    _operationStatusOverride = AnalogKeyLayoutStatusText = AppStrings.FormatText("AnalogKeyApplyMismatch", keys.Count);
                else if (revision == _analogSelectionRevision)
                    AnalogKeyLayoutStatusText = _lastAnalogAppliedSummary = AppStrings.FormatText("AnalogKeyAppliedCount", keys.Count, values);
            }, cancellationToken), cancellationToken);
    }

    private async Task RefreshAnalogKeyAsync(CancellationToken cancellationToken)
    {
        var profileId = await ResolveAnalogKeyProfileIdAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (_analogKeyProfileId != profileId)
        {
            _analogLive = new();
            _analogKeyProfileId = profileId;
            _analogKeymap = null;
            _analogSelectionRevision++;
            _analogSelectionBaseline = null;
            _confirmedAnalogContinuous = null;
            AnalogKeyContinuousRapidTrigger = false;
            _confirmedAnalogDeadZone = _analogKeyBottomDeadZone = null;
            _analogKeyLayoutLoaded = false;
            _analogDynamicKeystrokeLoaded = false;
            foreach (var key in _analogKeyKeys) key.HasTriggerReadback = false;
            ResetVerifiedAnalogJoystickKeys();
            _analogSnapTapAvailable = false;
            _confirmedAnalogSnapTap = null;
            _analogSnapTapPairs.Clear();
            AnalogSnapTapEnabled = false;
        }
        // Snap Tap is independent of actuation/RT and must retry even after the layout was cached.
        if ((_analogKeyLayout is not null || IsSnapTapOnly) && !_analogSnapTapAvailable)
            await RefreshAnalogSnapTapAsync(cancellationToken);
        if (IsSnapTapOnly) return;
        try
        {
            var state = await _service.GetAnalogKeyContinuousRapidTriggerAsync(Connection, profileId, cancellationToken);
            if (state.ClassId != profileId) throw new InvalidDataException("Unexpected RT profile.");
            cancellationToken.ThrowIfCancellationRequested();
            if (_confirmedAnalogContinuous is null || _confirmedAnalogContinuous == AnalogKeyContinuousRapidTrigger)
                _confirmedAnalogContinuous = AnalogKeyContinuousRapidTrigger = state.Enabled;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _log?.Invoke($"Continuous RT read failed: {error.Message}");
        }
        await RefreshBottomDeadZoneAsync(profileId, cancellationToken);
        if (_analogKeyLayout is not null && !_analogKeyLayoutLoaded)
        {
            SelectAnalogKeyForDisplay();
            try
            {
                await _service.RunAnalogKeymapAsync(Connection, profileId, null, async map =>
                {
                    _analogKeymap = map;
                    var read = await ReadAnalogKeyLayoutAsync(_analogKeyKeys, profileId, cancellationToken);
                    AnalogKeyLayoutStatusText = AppStrings.FormatText("AnalogKeyReadCount", read);
                }, cancellationToken);
                SynchronizeAnalogKeySelection(force: true);
                if (_analogJoystickRows.Count > 0)
                {
                    await ReadAnalogJoystickRowsAsync(profileId, cancellationToken)
                        .ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                AnalogKeyLayoutStatusText = LocalizeProtocolError(exception);
            }
        }
        if (!_analogDynamicKeystrokeLoaded && _analogKeyLayout is not null)
        {
            LoadAnalogDynamicKeystrokeFromProfile();
        }
    }

    private async Task<int> ReadAnalogKeyLayoutAsync(
        IReadOnlyList<AnalogKeyKeyViewModel> keys,
        byte profileId,
        CancellationToken cancellationToken)
    {
        var keyIds = keys.Select(key => key.KeyId).ToArray();
        var bands = new List<RazerAnalogActuationPoint>();
        var rapid = new List<RazerAnalogRapidTrigger>();
        var pid = Connection.Definition.ProductId;
        foreach (var batch in keyIds.Chunk(RazerAnalogKeyProtocol.MaxActuationPointsFor(pid)))
        {
            var table = await _service.GetAnalogKeyActuationPointsAsync(
                Connection, AnalogKeyDataType, profileId, batch, cancellationToken);
            bands.AddRange(table.Points);
        }
        foreach (var batch in keyIds.Chunk(RazerAnalogKeyProtocol.MaxRapidTriggerKeysFor(pid)))
        {
            var table = await _service.GetAnalogKeyRapidTriggersAsync(
                Connection, AnalogKeyDataType, profileId, batch, cancellationToken);
            rapid.AddRange(table.Entries);
        }
        cancellationToken.ThrowIfCancellationRequested();
        PublishAnalogKeyReadback(keys, bands, rapid);
        return keys.Count;
    }

    private void PublishAnalogKeyReadback(IReadOnlyList<AnalogKeyKeyViewModel> keys,
        IReadOnlyList<RazerAnalogActuationPoint>? bands, IReadOnlyList<RazerAnalogRapidTrigger>? rapid)
    {
        var pid = Connection.Definition.ProductId;
        var points = bands?.ToDictionary(point => point.KeyId);
        var triggers = rapid?.ToDictionary(entry => entry.KeyId);
        foreach (var key in keys)
        {
            if (points is not null)
            {
                var point = points[key.KeyId];
                key.ActuationMillimeters = RazerAnalogActuationCatalog.ToMillimeters(pid,
                    point.ThresholdL != 0 ? point.ThresholdL : point.ThresholdH);
            }
            if (triggers is not null) key.SetRapid(triggers[key.KeyId]);
            if (points is null || triggers is null) continue;
            key.HasTriggerReadback = true;
            if (!_confirmedHuntsmanV3ProKeyL && RazerAnalogJoystickProtocol.SupportsExtraJoystickKey(pid, key.KeyId, readbackConfirmed: true))
            {
                _confirmedHuntsmanV3ProKeyL = true;
                SynchronizeVerifiedAnalogJoystickKeys();
            }
        }
        if (!_analogKeyLayoutLoaded && _analogKeyKeys.All(key => key.HasTriggerReadback))
            _analogKeyLayoutLoaded = true;
    }

    private Task<byte> ResolveAnalogKeyProfileIdAsync(CancellationToken cancellationToken) =>
        _service.ResolveActiveProfileIdAsync(Connection, allowFallback: !IsAnalogKeypad && !IsSnapTapOnly, cancellationToken);

    private static bool IsAnalogKeyReadbackFailure(Exception exception) =>
        exception is RazerCommandRejectedException or NotSupportedException or
            RazerDeviceTimeoutException or RazerReportMismatchException or
            InvalidDataException or InvalidOperationException or IOException;

    private void InitializeAnalogKeyLayout()
    {
        if (_analogKeyLayout is not null ||
            !AnalogKeyboardLayouts.TryGet(Connection.Definition.ProductId, out var layout))
        {
            return;
        }

        _analogKeyLayout = layout;
        InitializeAnalogDynamicKeystrokeOptions();
        foreach (var group in layout.Keys.GroupBy(key => key.Row).OrderBy(group => group.Key))
        {
            var keys = group.Select(key => new AnalogKeyKeyViewModel(
                key.KeyId,
                key.Label,
                Math.Max(32, 44 * key.WidthUnits))).ToArray();
            foreach (var key in keys)
            {
                key.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(AnalogKeyKeyViewModel.IsSelected))
                    {
                        SynchronizeAnalogKeySelection();
                    }
                };
                _analogKeyKeys.Add(key);
            }

            _analogKeyRows.Add(new AnalogKeyRowViewModel(group.Key, keys));
        }

        SynchronizeAnalogKeySelection();
        if (!_analogKeyProfileId.HasValue)
        {
            LoadAnalogDynamicKeystrokeFromProfile();
        }
        OnPropertyChanged(nameof(AnalogKeyRows));
        OnPropertyChanged(nameof(AnalogKeyLayoutName));
        OnPropertyChanged(nameof(AnalogKeyLayoutVisibility));
        // AnalogSnapTapVisibility also depends on _analogKeyLayout; keep it in
        // sync even when the snap-tap probe has already completed.
        NotifyStateChanged();
    }

    internal void SetAnalogKeySelection(bool selected, byte? onlyKey = null)
    {
        _updatingAnalogKeySelection = true;
        try
        {
            foreach (var key in _analogKeyKeys)
                key.IsSelected = selected && (onlyKey is null || key.KeyId == onlyKey);
        }
        finally
        {
            _updatingAnalogKeySelection = false;
        }

        _lastFirstSelectedKeyId = null;
        SynchronizeAnalogKeySelection();
    }
}
