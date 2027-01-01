using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;

namespace OpenSynapse.App.ViewModels;

/// <summary>Routes the studio stack to the cooling pad's single colour light strip.</summary>
public sealed partial class LightingStudioViewModel
{
    internal Task InvalidateOutputStateAsync() => _playback.InvalidateOutputStateAsync();
}
