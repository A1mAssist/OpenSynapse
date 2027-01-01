namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerDriverWorkspace
{
    internal async Task<IReadOnlyList<ComponentOption>> ScanFiltersAsync(CancellationToken token, IReadOnlySet<ushort>? only = null)
    {
        // Onboarding and hot-plug hints must not start services or request manifests.
        var checks = await Task.Run(() => ScanAsync(token, passive: true, selected: only), token);
        return checks.Select(row =>
        {
            var status = row.Status switch
            {
                FilterStatus.Ready => ComponentStatus.Installed,
                FilterStatus.RestartRequired => ComponentStatus.Restart,
                FilterStatus.Missing => ComponentStatus.Missing,
                _ => ComponentStatus.Repair,
            };
            return new ComponentOption(ComponentKind.Filters, row.Name, status,
                status is ComponentStatus.Missing or ComponentStatus.Repair
                    ? ct => InstallFilterAsync(row.ProductId, ct) : null, Download);
        }).ToArray();
    }

    private async Task<ComponentResult> InstallFilterAsync(ushort pid, CancellationToken token)
    {
        var selected = new HashSet<ushort> { pid };
        if (!await RefreshRowsAsync(token, selected)) return new(ComponentStatus.Unavailable, StatusText);
        token.ThrowIfCancellationRequested();
        var row = _missing.FirstOrDefault(item => item.ProductIdValue == pid);
        if (row is null)
        {
            var current = (await ScanFiltersAsync(token, selected)).SingleOrDefault();
            return current?.Status == ComponentStatus.Installed ? new(ComponentStatus.Installed)
                : new(ComponentStatus.Unavailable, AppStrings.Text("ComponentsChanged"));
        }
        await InstallRowsAsync(selected, token);
        token.ThrowIfCancellationRequested();
        if (!_missing.Contains(row)) return new(ComponentStatus.Installed);
        if (row.RestartPending && !row.InstallFailed) return new(ComponentStatus.Restart, AppStrings.Text("RazerDriverRestartRequired"));
        return new(ComponentStatus.Failed, row.Package is null ? row.Detail : row.StatusText);
    }
}
