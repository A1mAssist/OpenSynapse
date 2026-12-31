using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.DevicePacks;

namespace OpenSynapse.App.ViewModels;

internal sealed class PackPreview(PackMouseState state) : IPackMouseReader
{
    public Task<PackMouseState> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(state);
    public void Dispose() { }

    internal static PackMouseViewModel Create(DevicePack pack, PackMouseState sample)
    {
        var device = new DeviceDescriptor("preview", pack.DisplayName(AppLanguageSettings.Effective), 0, 0,
            DeviceAccessState.Available, DeviceCapabilityState.Blocked, 0, 0, 0, DeviceProtocolFamilies.DevicePack, DeviceCategory.Mouse);
        var session = new PackMouseSession(pack, new(device, "preview", () => new PackPreview(sample)), 0, _ => { });
        var document = ProfileDocument.CreateDefault();
        var editor = new PackMouseEditor(session, new(), () => document, _ => document.ActiveProfileName,
            () => PowerSourceKind.Battery, _ => throw new InvalidOperationException("Read-only preview"));
        _ = session.RefreshAsync(); // The memory reader always completes inline.
        return new(editor);
    }
}
