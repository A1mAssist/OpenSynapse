using Microsoft.UI.Dispatching;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidDeviceViewModel
{
    private MouseRotationCapture? _rotationCapture;

    /// <summary>
    /// Starts Razer's sensor-rotation measurement: hold the left button and sweep the
    /// mouse left/right, then press the right button. The measured angle is filled into
    /// the card, never written to the device on its own.
    /// </summary>
    [NotProfileScoped]
    public void BeginRotationCalibration()
    {
        if (!CanEditSensorRotation)
        {
            return;
        }

        // A rotated sensor already compensates the deltas we would measure.
        if (SensorRotationEnabled && Math.Abs(SensorRotationAngle) >= 0.5)
        {
            SensorRotationStatusText = AppStrings.Text("RazerHidSensorRotationCalibrateZeroFirst");
            return;
        }

        CancelRotationCalibration();
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        _rotationCapture = new(Connection.InstanceId, capture =>
        {
            if (dispatcher?.TryEnqueue(() => FinishRotationCalibration(capture)) != true) capture.Dispose();
        });
        SensorRotationStatusText = AppStrings.Text("RazerHidSensorRotationCalibrateHint");
    }

    private void FinishRotationCalibration(MouseRotationCapture capture)
    {
        // A restart clicked before this callback ran must not consume the old sweep.
        if (!ReferenceEquals(capture, _rotationCapture))
        {
            return;
        }

        CancelRotationCalibration();
        if (!IsReady || _service.IsCalibrationLinkDown(Connection)) return;
        if (capture.AverageAngleDegrees is not { } angle)
        {
            SensorRotationStatusText = AppStrings.Text("RazerHidSensorRotationCalibrateTooShort");
            return;
        }

        var rounded = Math.Round(
            Math.Clamp(
                angle,
                RazerProximitySensorProtocol.MinimumSensorRotationAngle,
                RazerProximitySensorProtocol.MaximumSensorRotationAngle),
            1);
        SensorRotationAngle = rounded;
        SensorRotationStatusText = AppStrings.FormatText("RazerHidSensorRotationCalibrated", rounded);
    }

    private void CancelRotationCalibration()
    {
        _rotationCapture?.Dispose();
        _rotationCapture = null;
    }
}
