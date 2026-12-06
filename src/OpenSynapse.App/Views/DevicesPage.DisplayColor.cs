using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App.Views;

public sealed partial class DevicesPage
{
    private bool _colorCalibrationRead;

    private async Task EnsureDisplayColorCalibrationAsync()
    {
        if (_colorCalibrationRead || Host is null || DataContext is not MainViewModel model) return;
        _colorCalibrationRead = true;
        try
        {
            await model.Display.RefreshColorAsync(Lifetime);
        }
        catch (OperationCanceledException) when (Lifetime.IsCancellationRequested)
        {
        }
    }

    private void OpenWindowsColorManagementClick(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Display.CanRefreshColor) return;
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Path.Combine(Environment.SystemDirectory, "colorcpl.exe")) { UseShellExecute = true });
        }
        catch (Exception exception) when (OpenSynapse.Windows.Displays.BladeDisplayColorHelper.IsExpected(exception))
        {
            ViewModel.ReportApplicationError(AppStrings.FormatText("BladeColorFailed", exception.Message));
        }
    }
}
