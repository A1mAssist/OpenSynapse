using System.Globalization;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerGamepadViewModel
{
    private static readonly RazerGamepadCalibrationPart[] CalibrationParts =
    [
        RazerGamepadCalibrationPart.LeftJoystick,
        RazerGamepadCalibrationPart.RightJoystick,
        RazerGamepadCalibrationPart.LeftTrigger,
        RazerGamepadCalibrationPart.RightTrigger,
    ];

    private readonly RazerGamepadCalibrationWizard _calibrationWizard = new();
    private ushort[]? _currentCalibration;
    private int _selectedCalibrationPartIndex;
    private bool _isCalibrationSampling;
    private bool _calibrationSampleInFlight;
    private int _calibrationRevision;
    private string _calibrationStatusText = string.Empty;

    public bool SupportsCalibration => _service.SupportsCalibration;
    public Visibility CalibrationVisibility =>
        SupportsCalibration ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CalibrationActiveVisibility =>
        _calibrationWizard.Step != RazerGamepadCalibrationWizardStep.Idle
            ? Visibility.Visible
            : Visibility.Collapsed;

    public IReadOnlyList<string> CalibrationPartOptions =>
    [
        AppStrings.Text("RazerGamepadLeftStick"),
        AppStrings.Text("RazerGamepadRightStick"),
        AppStrings.Text("RazerGamepadLeftTrigger"),
        AppStrings.Text("RazerGamepadRightTrigger"),
    ];

    public int SelectedCalibrationPartIndex
    {
        get => _selectedCalibrationPartIndex;
        set
        {
            if (IsCalibrationSampling) return;
            var index = Math.Clamp(value, 0, CalibrationParts.Length - 1);
            if (!SetField(ref _selectedCalibrationPartIndex, index)) return;
            _calibrationWizard.Cancel();
            CalibrationStatusText = string.Empty;
            RefreshCalibrationState();
        }
    }

    public bool IsCalibrationSampling
    {
        get => _isCalibrationSampling;
        private set
        {
            if (!SetField(ref _isCalibrationSampling, value)) return;
            OnPropertyChanged(nameof(CanStartCalibration));
            OnPropertyChanged(nameof(CanApplyCalibration));
        }
    }

    public bool CanStartCalibration =>
        CanEdit && SupportsCalibration && !IsCalibrationSampling;
    public bool CanApplyCalibration =>
        CanEdit && !IsCalibrationSampling && _calibrationWizard.IsComplete;
    public Visibility CalibrationCancelVisibility => CalibrationActiveVisibility;

    public string CalibrationPromptText => _calibrationWizard.Step switch
    {
        RazerGamepadCalibrationWizardStep.JoystickRight =>
            AppStrings.Text("RazerGamepadCalibrationRightPrompt"),
        RazerGamepadCalibrationWizardStep.JoystickDown =>
            AppStrings.Text("RazerGamepadCalibrationDownPrompt"),
        RazerGamepadCalibrationWizardStep.JoystickLeft =>
            AppStrings.Text("RazerGamepadCalibrationLeftPrompt"),
        RazerGamepadCalibrationWizardStep.JoystickUp =>
            AppStrings.Text("RazerGamepadCalibrationUpPrompt"),
        RazerGamepadCalibrationWizardStep.JoystickRotate =>
            AppStrings.Text("RazerGamepadCalibrationRotatePrompt"),
        RazerGamepadCalibrationWizardStep.TriggerPress =>
            AppStrings.Text("RazerGamepadCalibrationPressPrompt"),
        RazerGamepadCalibrationWizardStep.TriggerRelease =>
            AppStrings.Text("RazerGamepadCalibrationReleasePrompt"),
        RazerGamepadCalibrationWizardStep.Complete =>
            AppStrings.Text("RazerGamepadCalibrationCompletePrompt"),
        RazerGamepadCalibrationWizardStep.Error => _calibrationWizard.Error,
        _ => AppStrings.Text("RazerGamepadCalibrationIdlePrompt"),
    };

    public string CalibrationSnapshotText
    {
        get
        {
            if (_currentCalibration is not { Length: 16 } values)
            {
                return "--";
            }

            return string.Format(
                CultureInfo.InvariantCulture,
                "LX {0}/{1}-{2} · LY {3}/{4}-{5}\nRX {6}/{7}-{8} · RY {9}/{10}-{11}\nLT {12}-{13} · RT {14}-{15}",
                values[0], values[1], values[2],
                values[3], values[4], values[5],
                values[6], values[7], values[8],
                values[9], values[10], values[11],
                values[12], values[13], values[14], values[15]);
        }
    }

    public string CalibrationStatusText
    {
        get => _calibrationStatusText;
        private set
        {
            if (SetField(ref _calibrationStatusText, value))
            {
                OnPropertyChanged(nameof(CalibrationStatusVisibility));
            }
        }
    }

    public Visibility CalibrationStatusVisibility =>
        string.IsNullOrWhiteSpace(CalibrationStatusText)
            ? Visibility.Collapsed
            : Visibility.Visible;

    public async Task StartCalibrationAsync(CancellationToken cancellationToken = default)
    {
        if (!BeginOperation()) return;
        var revision = ++_calibrationRevision;
        try
        {
            if (!SupportsCalibration)
            {
                throw new NotSupportedException(
                    $"Product 0x{_connection.ProductId:X4} does not expose gamepad calibration.");
            }

            var raw = await _service.ReadRawInputAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != _calibrationRevision) return;
            ApplyRawInput(raw);
            _calibrationWizard.Start(
                _connection.ProductId,
                CalibrationParts[SelectedCalibrationPartIndex],
                raw);
            CalibrationStatusText = string.Empty;
            ErrorText = string.Empty;
            IsCalibrationSampling = _calibrationWizard.IsActive;
            RefreshCalibrationState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (revision != _calibrationRevision) return;
            _calibrationWizard.Cancel();
            IsCalibrationSampling = false;
            RefreshCalibrationState();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (revision != _calibrationRevision) return;
            _calibrationWizard.Cancel();
            IsCalibrationSampling = false;
            ErrorText = exception.Message;
            RefreshCalibrationState();
        }
        finally
        {
            IsBusy = false;
            RefreshCalibrationState();
        }
    }

    public async Task SampleCalibrationAsync(CancellationToken cancellationToken = default)
    {
        if (!IsCalibrationSampling || _calibrationSampleInFlight || IsBusy) return;
        var revision = _calibrationRevision;
        _calibrationSampleInFlight = true;
        try
        {
            var raw = await _service.ReadRawInputAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (revision != _calibrationRevision) return;
            ApplyRawInput(raw);
            if (_calibrationWizard.IsActive)
            {
                _calibrationWizard.Observe(raw);
            }

            IsCalibrationSampling = _calibrationWizard.IsActive;
            if (_calibrationWizard.Step == RazerGamepadCalibrationWizardStep.Error)
            {
                ErrorText = _calibrationWizard.Error;
                CalibrationStatusText = string.Empty;
            }

            RefreshCalibrationState();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (revision != _calibrationRevision) return;
            _calibrationWizard.Cancel();
            IsCalibrationSampling = false;
            CalibrationStatusText = AppStrings.Text("RazerGamepadCalibrationCancelled");
            RefreshCalibrationState();
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (revision != _calibrationRevision) return;
            _calibrationWizard.Cancel();
            IsCalibrationSampling = false;
            ErrorText = exception.Message;
            CalibrationStatusText = string.Empty;
            RefreshCalibrationState();
        }
        finally
        {
            _calibrationSampleInFlight = false;
        }
    }

    public void CancelCalibration()
    {
        _calibrationRevision++;
        _calibrationWizard.Cancel();
        IsCalibrationSampling = false;
        CalibrationStatusText = AppStrings.Text("RazerGamepadCalibrationCancelled");
        ErrorText = string.Empty;
        RefreshCalibrationState();
    }

    [ProfileSetting("gamepad.calibration", DeviceCategory.Gamepad)]
    public async Task ApplyCalibrationAsync(CancellationToken cancellationToken = default)
    {
        if (!BeginOperation()) return;
        RazerGamepadCalibrationPart? changedPart = null;
        ushort[]? previousBlock = null;
        var hardwareCommitted = false;
        try
        {
            if (!SupportsCalibration)
            {
                throw new NotSupportedException(
                    $"Product 0x{_connection.ProductId:X4} does not expose gamepad calibration.");
            }

            if (!_calibrationWizard.TryGetCalibration(out var block, out var error) || block is null)
            {
                CalibrationStatusText = error;
                return;
            }

            var previous = await _service.ReadCalibrationSnapshotAsync(cancellationToken);
            previousBlock = RazerGamepadCalibrationRules.Extract(previous.Values, block.Part);
            var result = await _service.SetCalibrationAsync(
                RazerGamepadCalibrationRules.ControlFor(block.Part),
                block.Values,
                cancellationToken);
            hardwareCommitted = true;
            changedPart = block.Part;
            UpdateCalibrationSnapshot(result.Calibration);

            bool saved;
            try
            {
                saved = await SaveProfileAsync(
                    profile => profile.Calibration = new GamepadCalibrationProfileSettings
                    {
                        Values = result.Calibration.Values.Select(value => (int)value).ToList(),
                    },
                    cancellationToken);
            }
            catch
            {
                saved = false;
            }

            if (!saved)
            {
                var restored = await RestoreCalibrationAfterSaveFailureAsync(
                    block.Part,
                    previousBlock!);
                ErrorText = AppStrings.Text("RazerHidSettingProfileSaveFailed");
                CalibrationStatusText = AppStrings.Text(
                    restored
                        ? "RazerGamepadCalibrationRestored"
                        : "RazerGamepadCalibrationRestoreFailed");
                if (restored)
                {
                    _calibrationWizard.Cancel();
                }

                return;
            }

            CalibrationStatusText = AppStrings.Text("RazerGamepadCalibrationSaved");
            ErrorText = string.Empty;
            _calibrationWizard.Cancel();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (hardwareCommitted &&
                changedPart is { } part &&
                previousBlock is not null)
            {
                var restored = await RestoreCalibrationAfterSaveFailureAsync(part, previousBlock);
                CalibrationStatusText = AppStrings.Text(
                    restored
                        ? "RazerGamepadCalibrationRestored"
                        : "RazerGamepadCalibrationRestoreFailed");
            }
            else
            {
                CalibrationStatusText = AppStrings.Text("RazerGamepadCalibrationCancelled");
            }
        }
        catch (RazerGamepadCalibrationWriteException exception)
        {
            if (exception.RecoverySucceeded && exception.PreviousCalibration is { } restored)
            {
                UpdateCalibrationSnapshot(restored);
            }
            else
            {
                await RefreshCalibrationSnapshotAfterRecoveryFailureAsync();
            }

            _calibrationWizard.Cancel();
            ErrorText = exception.Message;
            CalibrationStatusText = AppStrings.Text(
                exception.RecoverySucceeded
                    ? "RazerGamepadCalibrationRestored"
                    : "RazerGamepadCalibrationRestoreFailed");
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            CalibrationStatusText = string.Empty;
        }
        finally
        {
            IsBusy = false;
            RefreshCalibrationState();
        }
    }

    private async Task<bool> RestoreCalibrationAfterSaveFailureAsync(
        RazerGamepadCalibrationPart part,
        IReadOnlyList<ushort> previousBlock)
    {
        try
        {
            var restored = await _service.SetCalibrationAsync(
                RazerGamepadCalibrationRules.ControlFor(part),
                previousBlock,
                CancellationToken.None);
            UpdateCalibrationSnapshot(restored.Calibration);
            return true;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            ErrorText = exception.Message;
            await RefreshCalibrationSnapshotAfterRecoveryFailureAsync();
            return false;
        }
    }

    private async Task RefreshCalibrationSnapshotAfterRecoveryFailureAsync()
    {
        try
        {
            var actual = await _service.ReadCalibrationSnapshotAsync(CancellationToken.None);
            UpdateCalibrationSnapshot(actual);
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            // Recovery already failed; keep the original error visible.
        }
    }

    private async Task LoadCalibrationCoreAsync(CancellationToken cancellationToken)
    {
        if (!SupportsCalibration) return;
        try
        {
            var snapshot = await _service.ReadCalibrationSnapshotAsync(cancellationToken);
            UpdateCalibrationSnapshot(snapshot);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            CalibrationStatusText = exception.Message;
        }
    }

    private void UpdateCalibrationSnapshot(RazerGamepadCalibration snapshot)
    {
        _currentCalibration = snapshot.Values.Take(16).ToArray();
        OnPropertyChanged(nameof(CalibrationSnapshotText));
    }

    private void ApplyRawInput(RazerGamepadRawInput raw)
    {
        RawInputText =
            $"LX {raw.LeftX}  LY {raw.LeftY}  RX {raw.RightX}  RY {raw.RightY}  LT {raw.LeftTrigger}  RT {raw.RightTrigger}";
        RefreshCalibrationState();
    }

    private void RefreshCalibrationState()
    {
        OnPropertyChanged(nameof(CalibrationPromptText));
        OnPropertyChanged(nameof(CalibrationActiveVisibility));
        OnPropertyChanged(nameof(CalibrationCancelVisibility));
        OnPropertyChanged(nameof(CanStartCalibration));
        OnPropertyChanged(nameof(CanApplyCalibration));
    }
}
