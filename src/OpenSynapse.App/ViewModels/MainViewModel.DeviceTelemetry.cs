using OpenSynapse.Core.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class MainViewModel
{
    private void ApplyDeviceTelemetry(RazerDeviceTelemetry telemetry)
    {
        _lastDeviceTelemetry = telemetry;
        if (Refresh.DiagnosticsRebuildEnabled)
        {
            Diagnostics.UpdateDeviceTelemetry(_deviceDescriptors, telemetry);
        }
        if (!IsLiteMode && _deviceDescriptors.Any(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily)))
            Blade.ApplyTelemetry(telemetry);

        DeviceTelemetryTimeText = AppStrings.FormatText("HardwareQueryTime",
            telemetry.CapturedAt.ToLocalTime());
    }

    private void ResetDeviceTelemetry()
    {
        Blade.ResetTelemetry();
        Firmware.ResetMcu();
        DeviceTelemetryTimeText = AppStrings.Text("Text_4E7B2B0B");
    }

}




