using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DiagnosticsWorkspace
{
    private readonly List<DiagnosticRowViewModel> _razerHidRows = [];

    internal void EnsureRazerHidRows()
    {
        if (_lastSnapshot is { } snapshot && _lastTelemetry is { } telemetry)
        {
            Rebuild(snapshot, telemetry, _lastErrors);
            return;
        }

        RebuildCurrentRows();
    }

    private void RebuildCurrentRows()
    {
        Rows.Clear();
        _razerHidRows.Clear();
        var current = _currentDevices();
        var detailProductIds = current
            .Where(row => row.ProtocolDetails.Any(detail => detail.IsAvailable))
            .Select(row => row.ProductId)
            .ToHashSet();
        var razerHidProductIds = _razerHid.Devices
            .Select(row => row.Connection.Definition.ProductId)
            .ToHashSet();
        foreach (var row in current)
        {
            if (!detailProductIds.Contains(row.ProductId) && razerHidProductIds.Contains(row.ProductId))
            {
                continue;
            }
            Rows.Add(CreateDeviceRow(row));
        }
        AddRazerHidRows(
            new Dictionary<string, DiagnosticRowViewModel>(StringComparer.OrdinalIgnoreCase),
            new SolidColorBrush(Color.FromArgb(255, 255, 107, 107)),
            detailProductIds);
        RefreshAccessoryRows();
        if (Rows.Count == 0) AddFallbackRow();
    }

    private void AddRazerHidRows(
        Dictionary<string, DiagnosticRowViewModel> groups,
        Brush errorBrush,
        IReadOnlySet<ushort>? skipProductIds = null)
    {
        foreach (var row in _razerHid.Devices)
        {
            if (skipProductIds?.Contains(row.Connection.Definition.ProductId) == true) continue;
            var detail = row.Detail ??
                (_razerHid.SelectedDevice?.InstanceId == row.Connection.InstanceId
                    ? _razerHid.SelectedDevice
                    : null);
            var capability = detail is { RequiresRescan: false, ProtocolTotalCount: > 0 } capabilityDetail
                ? AppStrings.FormatText(
                    capabilityDetail.ProtocolAvailableCount == capabilityDetail.ProtocolTotalCount
                        ? "ProtocolAvailableCount"
                        : "ProtocolPartiallyAvailableCount",
                    capabilityDetail.ProtocolAvailableCount,
                    capabilityDetail.ProtocolTotalCount)
                : row.Status;
            var status = detail is { RequiresRescan: true } rescanDetail
                ? rescanDetail.StatusText
                : row.Connection.IsReady
                    ? AppStrings.Text("BlackSharkStatusConnected")
                    : row.Status;
            var group = new DiagnosticRowViewModel(
                row.Name,
                capability,
                status,
                row.Identity,
                row.StatusBrush);
            Rows.Add(group);
            _razerHidRows.Add(group);
            groups.TryAdd(row.Name, group);
            var details = detail?.ProtocolDetails ?? RazerHidDeviceViewModel.BuildProtocolDetails(row.Connection);
            foreach (var protocolDetail in details) group.AddProtocolDetail(protocolDetail);
            if (row.HasError)
            {
                group.AddIssue(new DiagnosticRowViewModel(row.Name, group.Capability,
                    AppStrings.Text("Text_6027BEB0"), row.Error, errorBrush));
            }
            if (detail is { HasError: true } &&
                !StringComparer.Ordinal.Equals(detail.ErrorText, row.Error))
            {
                group.AddIssue(new DiagnosticRowViewModel(row.Name, group.Capability,
                    AppStrings.Text("Text_6027BEB0"), DescribeFailedReads(detail), errorBrush));
            }
        }

        foreach (var row in _razerHid.KrakenDevices)
        {
            var group = new DiagnosticRowViewModel(
                row.Name,
                row.CapabilityText,
                row.Connection.IsReady
                    ? AppStrings.Text("BlackSharkStatusConnected")
                    : row.Status,
                row.Identity,
                row.StatusBrush);
            Rows.Add(group);
            _razerHidRows.Add(group);
            if (!string.IsNullOrWhiteSpace(row.Error))
            {
                group.AddIssue(new DiagnosticRowViewModel(row.Name, group.Capability,
                    AppStrings.Text("Text_6027BEB0"), row.Error, errorBrush));
            }
        }
    }

    private void AddFallbackRow() => Rows.Add(new DiagnosticRowViewModel(
        AppStrings.Text("Text_CAF15352"),
        AppStrings.Text("Text_DA035EAB"),
        AppStrings.Text("Text_76BEF6E0"),
        AppStrings.Text("Text_4DC4534C"),
        new SolidColorBrush(Color.FromArgb(255, 255, 181, 71))));
}
