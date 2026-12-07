using Microsoft.UI.Input;
using Microsoft.UI.Xaml.Controls;

namespace OpenSynapse.App;

public sealed class PerformanceOverlayResizeThumb : Control
{
    public PerformanceOverlayResizeThumb() =>
        ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeNorthwestSoutheast);
}
