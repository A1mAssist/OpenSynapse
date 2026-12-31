using Cap = OpenSynapse.Windows.Devices.RazerHidBackendCapability;

namespace OpenSynapse.Windows.Devices;

// Independent readback affects verification, never permission to send a DPI write.
internal readonly record struct HidDpiAccess(IReadOnlySet<Cap> Available, IReadOnlySet<Cap>? Rejected = null)
{
    private bool Has(Cap capability) => Available.Contains(capability) && Rejected?.Contains(capability) != true;

    internal Cap? Missing(bool table, bool live) =>
        table && !Has(Cap.DpiStagesRead) ? Cap.DpiStagesRead :
        table && !Has(Cap.DpiStagesWrite) ? Cap.DpiStagesWrite :
        live && !Has(Cap.DpiWrite) ? Cap.DpiWrite : null;

    internal bool CanEditTable => Missing(table: true, live: false) is null;
    internal bool CanSetCurrent => Missing(table: false, live: true) is null;
}
