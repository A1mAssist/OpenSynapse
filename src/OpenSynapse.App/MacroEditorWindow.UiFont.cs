namespace OpenSynapse.App;

public sealed partial class MacroEditorWindow
{
    internal void RefreshUiFont()
    {
        AppFontService.ApplyToTree(RootLayout);
        _mousePathEditorWindow?.RefreshUiFont();
    }
}
