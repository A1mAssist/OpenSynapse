using System.ComponentModel;
using Microsoft.UI.Xaml;

namespace OpenSynapse.App.ViewModels;

public interface ICpuPowerLimitEditorTarget : INotifyPropertyChanged
{
    double Pl1Watts { get; set; }
    double Pl2Watts { get; set; }
    bool IsAuto { get; set; }
    bool CanEditNumbers { get; }
    bool CanEditPl2 { get; }
    bool CanApply { get; }
    double MinimumWatts { get; }
    double MaximumWatts { get; }
    double MaximumPl1Watts { get; }
    double MinimumPl2Watts { get; }
    IntelXtuEditor Xtu { get; }
    Visibility XtuInstallVisibility { get; }
    bool CanInstallXtu { get; }
    Task InstallXtuAsync(CancellationToken cancellationToken);
    double StepWatts { get; }
    string ReadbackText { get; }
    string DetailText { get; }
    string StatusText { get; }
    Visibility AmdInstallVisibility { get; }
    bool CanInstallAmd { get; }
    Task InstallAmdAsync(CancellationToken cancellationToken);
    Visibility PawnIoInstallVisibility { get; }
    bool CanInstallPawnIo { get; }
    Task InstallPawnIoAsync(CancellationToken cancellationToken);
    Task ApplyCpuPowerLimitAsync(CancellationToken cancellationToken);
}
