using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

internal static partial class DeviceComponents
{
    private static async Task<IReadOnlyList<ComponentOption>> ScanArgbAsync(MainViewModel model,
        CancellationToken token, IReadOnlySet<ushort>? added)
    {
        if (added is not null && !added.Contains(RazerFilterDriverAdmission.ArgbProductId)) return [];
        var device = model.Accessories.ChromaDevices.FirstOrDefault(row =>
            row.Connection.ProductId == RazerFilterDriverAdmission.ArgbProductId);
        if (device is null) return [];
        bool Present() => model.Accessories.ChromaDevices.Any(row => row.Connection == device.Connection);
        return [await CheckOptionAsync(ComponentKind.Argb, device.Name, Present,
            RazerDriverWorkspace.CheckArgbAsync, (_, ct) => model.RazerDrivers.InstallArgbAsync(Present, ct),
            token, model.RazerDrivers.ArgbDownload)];
    }
}
