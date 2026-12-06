#if DEBUG
using OpenSynapse.Windows.Displays;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DisplayWorkspace
{
    internal void SetColorCalibrationPreviewState()
    {
        ApplyColorCalibrationSnapshot(new DisplayColorCalibrationSnapshot(
            @"\\.\DISPLAY1", "Blade16-Native.icm",
            [new("Blade16-DisplayP3.icm", false), new("Blade16-Native.icm", true),
             new("Blade16-sRGB.icm", false)], true), null);
        SetColorCalibrationStatus(AppStrings.FormatText("DisplayColorCurrentProfile",
            "Blade16-Native.icm"));
    }
}
#endif
