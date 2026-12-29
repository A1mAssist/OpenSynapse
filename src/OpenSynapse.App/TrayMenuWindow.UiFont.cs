namespace OpenSynapse.App;

public sealed partial class TrayMenuWindow
{
    internal void RefreshUiFont() => AppFontService.ApplyToTree(MenuRoot);
}
