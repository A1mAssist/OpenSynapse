using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace OpenSynapse.App.ViewModels;

public sealed class DiagnosticRowViewModel(
    string device,
    string capability,
    string status,
    string detail,
    Brush statusBrush,
    string? reportDetail = null) : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    public string Device => device;
    public string Capability { get; private set; } = capability;
    public string Status => status;
    public string Detail => detail;
    /// <summary>Full text for the exported report; the card may show a shorter form.</summary>
    internal string ReportDetail => reportDetail ?? detail;
    public Brush StatusBrush { get; private set; } = statusBrush;
    public ObservableCollection<DiagnosticRowViewModel> Issues { get; } = new();
    public ObservableCollection<DeviceProtocolDetailViewModel> ProtocolDetails { get; } = new();
    public Visibility IssueCountVisibility => Issues.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public string IssueCountText => AppStrings.FormatText("DiagnosticIssueCount", Issues.Count);
    public Visibility ProtocolDetailsVisibility => ProtocolDetails.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    public void AddIssue(DiagnosticRowViewModel issue)
    {
        Issues.Add(issue);
        PropertyChanged?.Invoke(this, new(nameof(IssueCountVisibility)));
        PropertyChanged?.Invoke(this, new(nameof(IssueCountText)));
    }

    public void AddProtocolDetail(DeviceProtocolDetailViewModel detail)
    {
        ProtocolDetails.Add(detail);
        PropertyChanged?.Invoke(this, new(nameof(ProtocolDetailsVisibility)));
    }

    public void UpdateProtocolDetails(IReadOnlyList<DeviceProtocolDetailViewModel> details)
    {
        var hadDetails = ProtocolDetails.Count != 0;
        for (var i = 0; i < details.Count; i++)
        {
            var detail = details[i];
            // The descriptor fixes the order; a refusal removes rows and a full probe can restore them.
            var index = i;
            while (index < ProtocolDetails.Count && ProtocolDetails[index].CapabilityKey != detail.CapabilityKey) index++;
            if (index == ProtocolDetails.Count) ProtocolDetails.Insert(i, detail);
            else
            {
                for (; index > i; index--) ProtocolDetails.RemoveAt(i);
                ProtocolDetails[i].UpdateFrom(detail);
            }
        }
        while (ProtocolDetails.Count > details.Count) ProtocolDetails.RemoveAt(ProtocolDetails.Count - 1);
        if (hadDetails != (ProtocolDetails.Count != 0))
            PropertyChanged?.Invoke(this, new(nameof(ProtocolDetailsVisibility)));
    }

    /// <summary>
    /// A card created before its telemetry arrived reads "已发现 · Feature 接口可打开"
    /// with nineteen unread rows; when the live tick fills them in the header and the
    /// accent colour have to follow.
    /// </summary>
    internal void UpdateSummary(DeviceRowViewModel source)
    {
        // The capability text encodes the state, so an unchanged text needs no repaint.
        var newCapability = source.Capability;
        if (string.Equals(Capability, newCapability, StringComparison.Ordinal)) return;

        Capability = newCapability;
        StatusBrush = source.StatusBrush;
        PropertyChanged?.Invoke(this, new(nameof(Capability)));
        PropertyChanged?.Invoke(this, new(nameof(StatusBrush)));
    }

    public void RefreshLocalization()
    {
        PropertyChanged?.Invoke(this, new(string.Empty));
        foreach (var detail in ProtocolDetails) detail.RefreshLocalization();
        foreach (var issue in Issues) issue.RefreshLocalization();
    }
}
