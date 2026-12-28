namespace OpenSynapse.App;

public partial class App
{
    internal void RefreshUiFontAfterChange()
    {
        _window?.RefreshUiFont();
        _trayMenuWindow?.RefreshUiFont();
        _notificationOsd?.RefreshUiFont();
    }
}
