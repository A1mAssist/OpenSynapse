using Microsoft.UI.Xaml;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    public Visibility KeypadDeadZoneVisibility => VisibleWhen(IsAnalogKeypad);
    public Visibility NumericDeadZoneVisibility => VisibleWhen(!IsAnalogKeypad);
    public bool CanEditKeypadDeadZone => CanEditAnalogKey && _confirmedAnalogDeadZone.HasValue && _confirmedAnalogContinuous.HasValue;
    public IReadOnlyList<string> KeypadDeadZoneOptions =>
        AppStrings.Texts("AnalogDeadZoneResponsive", "AnalogDeadZoneMedium", "AnalogDeadZoneStable");
    public int KeypadDeadZoneIndex
    {
        get => _analogKeyLayout is { } layout ? layout.BottomDeadZonePresets.IndexOf(_analogKeyBottomDeadZone ?? 0) : -1;
        set
        {
            if (IsAnalogKeypad && _analogKeyLayout is { } layout && value >= 0 && value < layout.BottomDeadZonePresets.Length)
                AnalogKeyBottomDeadZoneMillimeters = layout.BottomDeadZonePresets[value] / 10d;
        }
    }

    private async Task RefreshBottomDeadZoneAsync(
        byte profileId,
        CancellationToken cancellationToken)
    {
        if (_analogKeyLayout?.SupportsBottomDeadZone != true)
        {
            // 02A6/02A7/02B0 have no 0xA8; the middleware enables the command
            // only for models whose supportedFeature lists bottomDeadZone.
            _analogDeadZoneUnreadable = false;
            SetAnalogDeadZone(null);
            return;
        }

        try
        {
            var deadZone = await _service.GetAnalogKeyBottomDeadZoneAsync(
                Connection, profileId, cancellationToken);
            if (deadZone.ClassId != profileId || IsAnalogKeypad && !_analogKeyLayout.BottomDeadZonePresets.Contains(deadZone.Value))
                throw new InvalidDataException("Unexpected bottom dead zone or profile.");
            _analogDeadZoneUnreadable = false;
            SetAnalogDeadZone(deadZone.Value);
            _confirmedAnalogDeadZone = _analogKeyBottomDeadZone;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (NotSupportedException)
        {
            _analogDeadZoneUnreadable = true;
            _analogDeadZoneReported = null;
            _analogKeyBottomDeadZone = null;
            _analogKeyBottomDeadZoneMillimeters = double.NaN;
            OnPropertyChanged(nameof(AnalogKeyBottomDeadZoneMillimeters));
            NotifyAnalogDeadZone();
        }
        catch (Exception)
        {
            if (IsAnalogKeypad)
            {
                _confirmedAnalogDeadZone = _analogKeyBottomDeadZone = null;
                _analogDeadZoneUnreadable = true;
                NotifyAnalogDeadZone();
            }
            // Keep the last value. A timeout is not the same as an unsupported read.
        }
    }
}
