namespace OpenSynapse.App;

public sealed partial class MousePathEditorWindow
{
    internal void RefreshUiFont() => AppFontService.ApplyToTree(RootLayout);
}
