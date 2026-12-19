using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerGamepadViewModel : INotifyPropertyChanged
{
    private readonly RazerGamepadConnection _connection;
    private readonly RazerGamepadService _service;
    private readonly Func<ProfileDocument>? _getProfile;
    private readonly Func<CancellationToken, Task<bool>>? _saveProfile;
    private bool _isBusy;
    private string _errorText = string.Empty;
    private string _operationStatusText = string.Empty;
    private bool _ignoreDPadDiagonals;
    private int _socdIndex;
    private int _vibrationIndex;
    private string _adcMaskText = "--";
    private string _rawInputText = "--";
    private bool _hasDpad;
    private bool _hasIgnoreDPad;
    private bool _hasSocd;
    private bool _hasVibration;
    private bool _hasAdc;
    private bool _hasRaw;
    private int? _batteryPercent;

    internal RazerGamepadViewModel(
        RazerGamepadConnection connection,
        RazerGamepadService service,
        Func<ProfileDocument>? getProfile = null,
        Func<CancellationToken, Task<bool>>? saveProfileAsync = null)
    {
        _connection = connection;
        _service = service ?? throw new ArgumentNullException(nameof(service));
        _getProfile = getProfile;
        _saveProfile = saveProfileAsync;
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<RazerGamepadStickRowViewModel> Sticks { get; } = [];
    public ObservableCollection<RazerGamepadTriggerRowViewModel> Triggers { get; } = [];
    public ObservableCollection<RazerGamepadButtonAssignmentRowViewModel> ButtonAssignments { get; } = [];
    public string Name => _connection.Name;
    public string CategoryText => AppStrings.Text("RazerGamepadCategory");
    public string Identity => $"VID_1532 / PID_{_connection.ProductId:X4}";
    public string DevicePath => _connection.DevicePath;
    public string StatusText => AppStrings.Text("BlackSharkStatusConnected");
    public int ProtocolTotalCount => 6;
    public int ProtocolAvailableCount =>
        (Sticks.Any(row => row.IsAvailable) ? 1 : 0) +
        (Triggers.Any(row => row.IsAvailable) ? 1 : 0) +
        (_hasDpad ? 1 : 0) +
        (_hasVibration ? 1 : 0) +
        (ButtonAssignments.Count > 0 ? 1 : 0) +
        (_hasLighting ? 1 : 0);
    public string CapabilityText =>
        AppStrings.FormatText("ProtocolAvailableCount", ProtocolAvailableCount, ProtocolTotalCount);

    public Visibility SticksVisibility =>
        Sticks.Any(row => row.IsAvailable) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility TriggersVisibility =>
        Triggers.Any(row => row.IsAvailable) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ButtonAssignmentsVisibility =>
        ButtonAssignments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DpadVisibility => _hasDpad ? Visibility.Visible : Visibility.Collapsed;
    public Visibility IgnoreDPadVisibility => _hasIgnoreDPad ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SocdVisibility => _hasSocd ? Visibility.Visible : Visibility.Collapsed;
    public Visibility VibrationVisibility => _hasVibration ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AdcVisibility => _hasAdc ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RawInputVisibility => _hasRaw || _hasAdc ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RawTextVisibility => _hasRaw ? Visibility.Visible : Visibility.Collapsed;
    public string BatteryText => _batteryPercent is { } percent ? $"{percent}%" : "--";
    public Visibility BatteryVisibility =>
        _batteryPercent is not null ? Visibility.Visible : Visibility.Collapsed;

    public bool IgnoreDPadDiagonals
    {
        get => _ignoreDPadDiagonals;
        set => SetField(ref _ignoreDPadDiagonals, value);
    }

    public int SocdIndex
    {
        get => _socdIndex;
        set => SetField(ref _socdIndex, Math.Clamp(value, 0, 4));
    }

    public IReadOnlyList<string> SocdOptions =>
    [
        AppStrings.Text("RazerGamepadSocdNeutral"),
        AppStrings.Text("RazerGamepadSocdLast"),
        AppStrings.Text("RazerGamepadSocdFirst"),
        AppStrings.Text("RazerGamepadSocdNone"),
        AppStrings.Text("RazerGamepadSocdAbsoluteUp"),
    ];

    public int VibrationIndex
    {
        get => _vibrationIndex;
        set
        {
            if (!SetField(ref _vibrationIndex, Math.Clamp(value, 0, 6))) return;
            OnPropertyChanged(nameof(VibrationText));
        }
    }

    public IReadOnlyList<string> VibrationOptions => ["0%", "17%", "33%", "50%", "67%", "83%", "100%"];
    public string VibrationText => VibrationOptions[VibrationIndex];
    public string AdcMaskText { get => _adcMaskText; private set => SetField(ref _adcMaskText, value); }
    public string RawInputText { get => _rawInputText; private set => SetField(ref _rawInputText, value); }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetField(ref _isBusy, value)) return;
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(CanStartCalibration));
            OnPropertyChanged(nameof(CanApplyCalibration));
        }
    }

    public bool CanEdit => !IsBusy;
    public string ErrorText { get => _errorText; private set => SetField(ref _errorText, value); }
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);
    public string OperationStatusText
    {
        get => _operationStatusText;
        private set
        {
            if (SetField(ref _operationStatusText, value))
            {
                OnPropertyChanged(nameof(OperationStatusVisibility));
            }
        }
    }

    public Visibility OperationStatusVisibility =>
        string.IsNullOrWhiteSpace(OperationStatusText) ? Visibility.Collapsed : Visibility.Visible;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        if (!BeginOperation()) return;
        try
        {
            await ReloadActiveProfileContextAsync(cancellationToken, applyPersistedProfile: true);
            ErrorText = Sticks.All(row => !row.IsAvailable) &&
                Triggers.All(row => !row.IsAvailable) &&
                !_hasDpad && !_hasVibration && !_hasAdc && !_hasRaw
                    ? AppStrings.Text("RazerHeadsetReadFailed")
                    : string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(ProtocolAvailableCount));
            OnPropertyChanged(nameof(CapabilityText));
        }
    }

    /// <summary>
    /// Reads every hardware-backed row for the active on-device profile. A profile
    /// switch uses this without replaying persisted settings, so old rows can never
    /// be applied to the newly selected profile.
    /// </summary>
    private async Task ReloadActiveProfileContextAsync(
        CancellationToken cancellationToken,
        bool applyPersistedProfile)
    {
        var state = await _service.ReadStateAsync(cancellationToken);
        ApplyState(state);
        await LoadBatteryAsync(cancellationToken);
        await LoadAudioHapticsAsync(cancellationToken);
        await LoadPollingProfileCoreAsync(cancellationToken);
        await LoadLightingCoreAsync(cancellationToken);
        await LoadButtonAssignmentsCoreAsync(state, cancellationToken);
        if (applyPersistedProfile)
        {
            await ApplyPersistedProfileAsync(PowerSourceKind.Unknown, cancellationToken);
        }

        await LoadCalibrationCoreAsync(cancellationToken);
    }

    private async Task LoadButtonAssignmentsCoreAsync(
        RazerGamepadState state,
        CancellationToken cancellationToken)
    {
        if (state.ButtonIds.Count > 0)
        {
            try
            {
                var assignments = await _service.ReadButtonAssignmentsAsync(
                    RazerGamepadButtonMode.Normal,
                    cancellationToken);
                ApplyButtonAssignments(assignments);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                // Mapping is optional; a device that refuses the read keeps the page usable.
                ApplyButtonAssignments([]);
            }
        }
        else
        {
            ApplyButtonAssignments([]);
        }
    }

    private void ClearProfileContext()
    {
        Sticks.Clear();
        Triggers.Clear();
        ButtonAssignments.Clear();
        _selectedMappingButton = null;
        _isMappingEditorOpen = false;
        _hasDpad = false;
        _hasIgnoreDPad = false;
        _hasSocd = false;
        _hasVibration = false;
        _hasAdc = false;
        _hasRaw = false;
        _hasLighting = false;
        _lightingRegions = [];
        _hasAudioHaptics = false;
        _currentCalibration = null;
        _hasPollingProfile = false;
        _profileIds = [];
        _activeProfileId = null;
        OnPropertyChanged(string.Empty);
    }

    public async Task RefreshButtonAssignmentsAsync(CancellationToken cancellationToken = default)
    {
        if (!BeginOperation()) return;
        try
        {
            var assignments = await _service.ReadButtonAssignmentsAsync(
                RazerGamepadButtonMode.Normal,
                cancellationToken);
            ApplyButtonAssignments(assignments);
            OperationStatusText = assignments.Count == 0
                ? AppStrings.Text("RazerGamepadAssignmentsReadFailed")
                : AppStrings.Text("RazerGamepadAssignmentsRefreshed");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
        }
    }

    [ProfileSetting("gamepad.buttons", DeviceCategory.Gamepad)]
    public async Task ApplyButtonAssignmentAsync(
        RazerGamepadButtonAssignmentRowViewModel row,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!BeginOperation()) return;
        try
        {
            var preset = row.SelectedPreset;
            if (preset.IsUnchanged) return;

            var previous = row.Assignment;
            var encoded = preset.Encode();
            await _service.SetButtonAssignmentAsync(
                row.Assignment.ButtonId,
                row.Assignment.Mode,
                encoded,
                cancellationToken);

            // The service only returns after its readback matched, so the encoded block is the device state.
            var assignment = new RazerGamepadButtonAssignment(
                row.Assignment.ButtonId,
                row.Assignment.Mode,
                encoded.Function,
                encoded.Size,
                encoded.Data.ToArray());
            row.UpdateAssignment(assignment);
            if (!await SaveButtonAssignmentProfileAsync(assignment, cancellationToken))
            {
                try
                {
                    await _service.SetButtonAssignmentAsync(
                        previous.ButtonId,
                        previous.Mode,
                        new RazerGamepadFunctionData(
                            previous.Function,
                            previous.DataSize,
                            previous.Data.ToArray()),
                        CancellationToken.None);
                }
                catch (Exception exception) when (IsExpectedException(exception))
                {
                    // The save error is the one the caller must see; rollback is best effort.
                }

                row.UpdateAssignment(previous);
                ErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
                OperationStatusText = string.Empty;
                return;
            }

            ErrorText = string.Empty;
            OperationStatusText = AppStrings.Text("BlackSharkSaved");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            OperationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(MappingHotspots));
        }
    }

    public void RefreshLocalization()
    {
        OnPropertyChanged(string.Empty);
        foreach (var row in ButtonAssignments)
        {
            row.RefreshLocalization(MappingButtonLabel(row.ButtonId));
        }
    }

    private void ApplyButtonAssignments(IReadOnlyList<RazerGamepadButtonAssignment> assignments)
    {
        var wasEditorOpen = IsMappingEditorOpen;
        _isApplyingMappingAssignments = true;
        try
        {
            var selected = SelectedMappingButton?.ButtonId;
            var rows = assignments.Select(assignment =>
            {
                var row = ButtonAssignments.FirstOrDefault(row =>
                    row.ButtonId == assignment.ButtonId && row.Assignment.Mode == assignment.Mode);
                if (row is null) return new RazerGamepadButtonAssignmentRowViewModel(
                    assignment, MappingButtonLabel(assignment.ButtonId));
                row.UpdateAssignment(assignment);
                return row;
            }).ToArray();
            ButtonAssignments.Clear();
            foreach (var row in rows)
            {
                ButtonAssignments.Add(row);
            }
            SelectedMappingButton = rows.FirstOrDefault(row => row.ButtonId == selected) ?? rows.FirstOrDefault();
            OnPropertyChanged(nameof(MappingHotspots));
            OnPropertyChanged(nameof(ButtonAssignmentsVisibility));
        }
        finally
        {
            _isApplyingMappingAssignments = false;
            IsMappingEditorOpen = wasEditorOpen && SelectedMappingButton is not null;
        }
    }

    private void ApplyState(RazerGamepadState state)
    {
        Sticks.Clear();
        Triggers.Clear();
        foreach (var stick in state.Sticks)
        {
            var row = new RazerGamepadStickRowViewModel(stick.ControlId, stick);
            row.ApplyHandler = ApplyStickAsync;
            Sticks.Add(row);
        }

        foreach (var trigger in state.Triggers)
        {
            var row = new RazerGamepadTriggerRowViewModel(trigger.ControlId, trigger);
            row.ApplyHandler = ApplyTriggerAsync;
            Triggers.Add(row);
        }

        _hasIgnoreDPad = state.IgnoreDPadDiagonals is not null;
        _hasSocd = state.SocdMode is not null;
        _hasDpad = _hasIgnoreDPad || _hasSocd;
        _hasVibration = state.VibrationScale is not null;
        _hasAdc = state.AdcMask is not null;
        _hasRaw = state.RawInput is not null;
        IgnoreDPadDiagonals = state.IgnoreDPadDiagonals ?? false;
        SocdIndex = (int)(state.SocdMode ?? RazerGamepadSocdMode.Neutral);
        VibrationIndex = RazerGamepadProtocol.ToVibrationIndex(state.VibrationScale ?? 0);
        AdcMaskText = state.AdcMask is ushort mask ? $"0x{mask:X4}" : "--";
        RawInputText = state.RawInput is { } raw
            ? $"LX {raw.LeftX}  LY {raw.LeftY}  RX {raw.RightX}  RY {raw.RightY}  LT {raw.LeftTrigger}  RT {raw.RightTrigger}"
            : "--";
        OnPropertyChanged(nameof(SticksVisibility));
        OnPropertyChanged(nameof(TriggersVisibility));
        OnPropertyChanged(nameof(DpadVisibility));
        OnPropertyChanged(nameof(IgnoreDPadVisibility));
        OnPropertyChanged(nameof(SocdVisibility));
        OnPropertyChanged(nameof(VibrationVisibility));
        OnPropertyChanged(nameof(AdcVisibility));
        OnPropertyChanged(nameof(RawInputVisibility));
        OnPropertyChanged(nameof(RawTextVisibility));
        OnPropertyChanged(nameof(VibrationText));
    }

    private bool BeginOperation()
    {
        if (IsBusy) return false;
        IsBusy = true;
        OperationStatusText = string.Empty;
        return true;
    }

    private async Task LoadBatteryAsync(CancellationToken cancellationToken)
    {
        _batteryPercent = await _service.ReadBatteryPercentAsync(cancellationToken);
        OnPropertyChanged(nameof(BatteryText));
        OnPropertyChanged(nameof(BatteryVisibility));
    }

    private static bool IsExpectedException(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or Win32Exception or UnauthorizedAccessException;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new(propertyName));
        if (propertyName == nameof(ErrorText)) OnPropertyChanged(nameof(HasError));
    }
}
