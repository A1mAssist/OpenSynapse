using Microsoft.UI.Xaml;
using OpenSynapse.App.ViewModels;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private readonly HashSet<string> _knownComponentDevices = new(StringComparer.OrdinalIgnoreCase);
    private bool _componentBaselineReady;
    private bool _componentCheckPending;
    private bool _componentCheckAgain;
    private string[] _noticeDevices = [];

    private static string ComponentIdentity(ConnectedDeviceRowViewModel row) =>
        MainViewModel.DeviceSourceIdentity(row.Source, row.Name);

    private void RememberComponentDevices()
    {
        _componentBaselineReady = true;
        foreach (var row in _viewModel.ConnectedDevices) _knownComponentDevices.Add(ComponentIdentity(row));
    }

    // A USB re-enumeration may publish several snapshots. Inspect only new arrivals,
    // once per instance, after discovery has settled and the shell is visible.
    private async void CheckNewDeviceComponents()
    {
        if (_exitRequested || _lifetime.IsCancellationRequested) return;
        if (ComponentNotice?.IsOpen == true && _noticeDevices.Any(id => !_viewModel.ConnectedDevices.Any(
                d => StringComparer.OrdinalIgnoreCase.Equals(ComponentIdentity(d), id))))
            ComponentNotice.IsOpen = false;
        if (!_componentBaselineReady || _launchPromptBusy || !CanShowLaunchDialog ||
            _settingsPage?.InstallingComponents == true || !_viewModel.ConnectedDevices.Any(IsNew)) return;
        if (_componentCheckPending) { _componentCheckAgain = true; return; }
        var token = _lifetime.Token;
        _componentCheckPending = true;
        try
        {
            await Task.Delay(1200, token);
            _componentCheckAgain = false;
            if (!CanShowLaunchDialog || _launchPromptBusy || _settingsPage?.InstallingComponents == true) return;
            var devices = _viewModel.ConnectedDevices.Where(IsNew).ToArray();
            if (devices.Length == 0) return;
            if (_settingsPage?.ComponentsVisible == true)
            {
                _settingsPage.RefreshComponentsIfIdle();
                RememberComponentDevices();
                return;
            }
            var items = await DeviceComponents.ScanAsync(_viewModel, token, devices.Select(d => d.ProductId).ToHashSet());
            if (!CanShowLaunchDialog || _launchPromptBusy) return;
            var current = _viewModel.ConnectedDevices.Select(ComponentIdentity).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (devices.Any(d => !current.Contains(ComponentIdentity(d)))) return;
            foreach (var device in devices) _knownComponentDevices.Add(ComponentIdentity(device));
            if (_settingsPage?.ComponentsVisible == true || !items.Any(item => item.Install is not null)) return;
            _noticeDevices = devices.Select(ComponentIdentity).ToArray();
            if (RootLayout.FindName(nameof(ComponentNotice)) is not Microsoft.UI.Xaml.Controls.InfoBar notice) return;
            notice.Message = AppStrings.FormatText("ComponentsNotice", string.Join(" · ",
                items.Where(i => i.Install is not null).Select(i => i.Device).Distinct()));
            notice.IsOpen = true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { _diagnosticLog.TryWrite("components", error.Message); }
        finally
        {
            _componentCheckPending = false;
            if (_componentCheckAgain) CheckNewDeviceComponents();
        }

        bool IsNew(ConnectedDeviceRowViewModel row) => row.ProductId != 0 && !_knownComponentDevices.Contains(ComponentIdentity(row));
    }

    private void OpenComponentsClick(object sender, RoutedEventArgs args)
    {
        ComponentNotice.IsOpen = false;
        RequestNavigation("components");
    }

    internal void DismissComponentNotice()
    {
        if (ComponentNotice is not null) ComponentNotice.IsOpen = false;
    }
}
