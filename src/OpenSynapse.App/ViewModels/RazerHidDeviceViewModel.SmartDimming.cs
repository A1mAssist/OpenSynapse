using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private static readonly MouseSmartDimmingMode[] SmartDimmingModes =
    [
        MouseSmartDimmingMode.Off,
        MouseSmartDimmingMode.Quarter,
        MouseSmartDimmingMode.Half,
    ];

    private bool _isSmartDimmingBusy;
    private bool _smartDimmingEnabled = true;
    private int _selectedSmartDimmingModeIndex = 1;
    private MouseSmartDimmingMode? _confirmedSmartDimmingMode;
    private bool _confirmedSmartDimmingEnabled = true;
    private string _smartDimmingHardwareText = "--";

    public Visibility SmartDimmingVisibility => VisibleWhen(
        RazerHidDeviceService.SupportsSmartDimming(Connection.Definition.ProductId) &&
        HasAny(RazerHidBackendCapability.SmartDimmingRead, RazerHidBackendCapability.SmartDimmingWrite));

    public bool SmartDimmingEnabled
    {
        get => _smartDimmingEnabled;
        set
        {
            if (SetField(ref _smartDimmingEnabled, value))
            {
                OnPropertyChanged(nameof(CanEditSmartDimming));
            }
        }
    }

    public IReadOnlyList<string> SmartDimmingModeOptions =>
    [
        AppStrings.Text("RazerHidSmartDimmingOff"),
        AppStrings.Text("RazerHidSmartDimmingQuarter"),
        AppStrings.Text("RazerHidSmartDimmingHalf"),
    ];

    public int SelectedSmartDimmingModeIndex
    {
        get => _selectedSmartDimmingModeIndex;
        set
        {
            if (SetField(ref _selectedSmartDimmingModeIndex, Math.Clamp(value, 0, 2)))
            {
                OnPropertyChanged(nameof(CanEditSmartDimming));
            }
        }
    }

    public string SmartDimmingHardwareText
    {
        get => _smartDimmingHardwareText;
        private set => SetField(ref _smartDimmingHardwareText, value);
    }

    public bool IsSmartDimmingBusy
    {
        get => _isSmartDimmingBusy;
        private set => SetBusy(ref _isSmartDimmingBusy, value,
            nameof(CanEditSmartDimming), nameof(CanApplySmartDimming));
    }

    public bool CanApplySmartDimming =>
        CanUse(RazerHidBackendCapability.SmartDimmingWrite) && !IsSmartDimmingBusy &&
        _confirmedSmartDimmingMode is not null;

    public bool CanEditSmartDimming => CanApplySmartDimming && SelectedSmartDimmingModeIndex is >= 0 and <= 2;

    public async Task LoadSmartDimmingAsync(CancellationToken cancellationToken = default)
    {
        if (!CanUse(RazerHidBackendCapability.SmartDimmingRead) || IsSmartDimmingBusy)
        {
            return;
        }

        IsSmartDimmingBusy = true;
        // Never let a stale slot snapshot become the rollback baseline if this read fails.
        _confirmedSmartDimmingMode = null;
        try
        {
            var state = await _service.GetActiveSmartDimmingAsync(Connection, cancellationToken);
            if (cancellationToken.IsCancellationRequested || _disposed != 0) return;
            var saved = ReadProfile(settings => settings.Viper.SmartDimming);
            SmartDimmingEnabled = saved?.Enabled ?? true;
            var mode = FromProtocolMode(state.Mode);
            SelectedSmartDimmingModeIndex = ModeIndex(mode);
            _confirmedSmartDimmingMode = mode;
            _confirmedSmartDimmingEnabled = SmartDimmingEnabled;
            SmartDimmingHardwareText = StateText(mode);
            ErrorText = string.Empty;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception)
        {
            if (!IsOptionalReadIdle(exception))
            {
                ErrorText = exception.Message;
            }
        }
        finally
        {
            IsSmartDimmingBusy = false;
        }
    }

    [ProfileSetting("mouse.smart-dimming", DeviceCategory.Mouse)]
    public Task ApplySmartDimmingAsync(CancellationToken cancellationToken = default) =>
        RunWriteAsync(RazerHidBackendCapability.SmartDimmingWrite,
            () => IsSmartDimmingBusy, value => IsSmartDimmingBusy = value,
            () => _service.RunExclusiveAsync(Connection, async _ =>
            {
                if (SelectedSmartDimmingModeIndex is < 0 or > 2)
                {
                    throw new ArgumentOutOfRangeException(nameof(SelectedSmartDimmingModeIndex));
                }

                var enabled = SmartDimmingEnabled;
                var mode = SmartDimmingModes[SelectedSmartDimmingModeIndex];
                var protocolMode = ToProtocolMode(mode);
                var profile = _getActiveProfile?.Invoke();
                var previousSaved = ReadProfile(settings => settings.Viper.SmartDimming, profile);
                var previousMode = _confirmedSmartDimmingMode ?? mode;
                var previousEnabled = _confirmedSmartDimmingEnabled;
                var update = await _service.ApplySmartDimmingWithSnapshotAsync(
                    Connection, enabled, protocolMode, previousEnabled, cancellationToken);
                await SaveProfileAsync(
                    settings => settings.Viper.SmartDimming = new MouseSmartDimmingProfile
                    {
                        Enabled = enabled,
                        Mode = mode,
                    },
                    settings => settings.Viper.SmartDimming = previousSaved,
                    () =>
                    {
                        SmartDimmingEnabled = previousEnabled;
                        SelectedSmartDimmingModeIndex = ModeIndex(previousMode);
                    },
                    token => _service.RestoreSmartDimmingAsync(Connection, update, token),
                    cancellationToken, profile);
                _confirmedSmartDimmingMode = mode;
                _confirmedSmartDimmingEnabled = enabled;
                SmartDimmingHardwareText = StateText(mode);
            }, cancellationToken), cancellationToken);

    private static MouseSmartDimmingMode FromProtocolMode(RazerSmartDimmingMode mode) => mode switch
    {
        RazerSmartDimmingMode.Off => MouseSmartDimmingMode.Off,
        RazerSmartDimmingMode.Quarter => MouseSmartDimmingMode.Quarter,
        RazerSmartDimmingMode.Half => MouseSmartDimmingMode.Half,
        _ => MouseSmartDimmingMode.Quarter,
    };

    private static RazerSmartDimmingMode ToProtocolMode(MouseSmartDimmingMode mode) => mode switch
    {
        MouseSmartDimmingMode.Off => RazerSmartDimmingMode.Off,
        MouseSmartDimmingMode.Quarter => RazerSmartDimmingMode.Quarter,
        MouseSmartDimmingMode.Half => RazerSmartDimmingMode.Half,
        _ => throw new InvalidDataException("Unknown smart dimming mode."),
    };

    private static int ModeIndex(MouseSmartDimmingMode mode) => mode switch
    {
        MouseSmartDimmingMode.Off => 0,
        MouseSmartDimmingMode.Quarter => 1,
        MouseSmartDimmingMode.Half => 2,
        _ => 1,
    };

    private static string StateText(MouseSmartDimmingMode mode) => mode switch
    {
        MouseSmartDimmingMode.Off => "0%",
        MouseSmartDimmingMode.Quarter => "25%",
        MouseSmartDimmingMode.Half => "50%",
        _ => "--",
    };
}
