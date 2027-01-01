using System.ComponentModel;
using Microsoft.UI.Xaml;
using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerChromaViewModel
{
    private bool _argbDriverDisposed;
    private bool _argbDriverMissing;
    private bool _argbDriverRestartPending;
    private string _argbDriverStatus = string.Empty;
    public DownloadProgressState ArgbDriverProgress { get; private set; } = new();
    public Visibility ArgbDriverVisibility => _argbDriverMissing ? Visibility.Visible : Visibility.Collapsed;
    public bool CanInstallArgbDriver => !IsBusy && !_argbDriverDisposed && _argbDriverMissing &&
        !_argbDriverRestartPending;
    public string ArgbDriverStatusText => _argbDriverStatus.Length > 0 ? _argbDriverStatus
        : _argbDriverRestartPending
            ? AppStrings.Text("RazerDriverRestartRequired") : string.Empty;

    private void NotifyArgbDriverState()
    {
        _argbDriverRestartPending = RazerDriverRestartState.IsPending(ArgbProductId, clearStale: false);
        OnPropertyChanged(nameof(ArgbDriverVisibility));
        OnPropertyChanged(nameof(CanInstallArgbDriver));
        OnPropertyChanged(nameof(ArgbDriverStatusText));
    }

    internal async Task InstallArgbDriverAsync(RazerDriverWorkspace drivers, Func<bool> connected, CancellationToken token)
    {
        if (!CanInstallArgbDriver || !connected() || token.IsCancellationRequested) return;
        bool Current() => !_argbDriverDisposed && !token.IsCancellationRequested && connected();
        IsBusy = true;
        ArgbDriverProgress = drivers.ArgbDownload;
        OnPropertyChanged(nameof(ArgbDriverProgress));
        drivers.PropertyChanged += Update;
        try
        {
            var result = await drivers.InstallArgbAsync(connected, token);
            if (!Current()) return;
            _argbDriverRestartPending = result.Status == ComponentStatus.Restart;
            if (result.Status == ComponentStatus.Installed)
            {
                await LoadArgbAsync(token);
                if (!Current()) return;
                ErrorText = string.Empty;
            }
            _argbDriverStatus = result.Detail ?? drivers.ArgbStatusText;
            OnPropertyChanged(nameof(ArgbDriverStatusText));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (IsExpectedException(error))
        {
            if (!Current()) return;
            _argbDriverStatus = AppStrings.FormatText("RazerDriverInstallFailed", error.Message);
            OnPropertyChanged(nameof(ArgbDriverStatusText));
        }
        finally
        {
            drivers.PropertyChanged -= Update;
            IsBusy = false;
        }

        void Update(object? sender, PropertyChangedEventArgs e)
        {
            if (!Current() || e.PropertyName != nameof(RazerDriverWorkspace.ArgbStatusText)) return;
            _argbDriverStatus = drivers.ArgbStatusText;
            OnPropertyChanged(nameof(ArgbDriverStatusText));
        }
    }
}
