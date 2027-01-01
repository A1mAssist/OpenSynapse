using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.ViewModels;

internal interface IPackMouseEditor
{
    DeviceDescriptor Device { get; }
    DevicePack Pack { get; }
    PackCapabilities Capabilities { get; }
    PackMouseState State { get; }
    (PackStageTable? Current, PackStageTable? Remembered) SavedStages { get; }
    string StatusText { get; }
    bool CanRetrySave { get; }
    bool CanWrite { get; }
    event Action? Changed;
    long BeginEdit();
    bool RestoreDpi { get; }
    Task<bool> ApplyAsync(long edit, PackStageTable? stages, int? pollingRate, PackStageTable? remembered = null,
        (int X, int Y)? dpi = null, bool restore = false);
    Task RetrySaveAsync();
    Task RefreshAsync();
}
