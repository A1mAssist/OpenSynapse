namespace OpenSynapse.App;

public sealed partial class NotificationOsdWindow
{
    internal void RefreshUiFont() => AppFontService.ApplyToTree(OsdRoot);
}
