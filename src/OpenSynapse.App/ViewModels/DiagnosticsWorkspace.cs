using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Microsoft.UI.Xaml.Media;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Windows.Lighting;
using Windows.UI;

namespace OpenSynapse.App.ViewModels;

public sealed partial class DiagnosticsWorkspace
{
    private readonly RazerHidWorkspace _razerHid;
    private readonly IReadOnlyList<string> _startupDiagnostics;
    private readonly Func<string> _lastRefreshText;
    private readonly Func<string> _telemetryTimeText;
    private readonly Func<IReadOnlyList<DeviceRowViewModel>> _currentDevices;
    private readonly Dictionary<string, DiagnosticRowViewModel> _telemetryRows = new(StringComparer.OrdinalIgnoreCase);
    private readonly DiagnosticReadouts _readouts = new();
    private DeviceSnapshot? _lastSnapshot;
    private IReadOnlyList<string> _lastErrors = [];

    internal DiagnosticsWorkspace(
        RazerHidWorkspace razerHid,
        IReadOnlyList<string> startupDiagnostics,
        Func<string> lastRefreshText,
        Func<string> telemetryTimeText,
        Func<IEnumerable<AccessoryDiagnostic>> readAccessories,
        Func<IReadOnlyList<DeviceRowViewModel>> currentDevices)
    {
        _razerHid = razerHid;
        _startupDiagnostics = startupDiagnostics;
        _lastRefreshText = lastRefreshText;
        _telemetryTimeText = telemetryTimeText;
        _readAccessories = readAccessories;
        _currentDevices = currentDevices;
    }

    public ObservableCollection<DiagnosticRowViewModel> Rows { get; } = new();

    private static string CurrentVersion =>
        typeof(DiagnosticsWorkspace).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(DiagnosticsWorkspace).Assembly.GetName().Version?.ToString(3) ?? "--";

    public string CreateReport()
    {
        EnsureRazerHidRows();
        var report = new StringBuilder();
        report.AppendLine(AppStrings.Text("DiagnosticsReportTitle"));
        report.AppendLine(AppStrings.FormatText("DiagnosticsReportGenerated",
            DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm")));
        report.AppendLine(AppStrings.FormatText("DiagnosticsReportVersion", CurrentVersion));
        report.AppendLine(AppStrings.FormatText(
            "DiagnosticsReportChroma",
            ChromaOfficialDllInstaller.CoreVersion,
            ChromaDeviceCatalog.SourceVersion));
        report.AppendLine(AppStrings.FormatText("DiagnosticsReportDeviceRefresh", _lastRefreshText()));
        report.AppendLine(AppStrings.FormatText("DiagnosticsReportDeviceTelemetry", _telemetryTimeText()));
        try
        {
            using var process = Process.GetCurrentProcess();
            report.AppendLine($"Process: pid={process.Id}, privateBytes={process.PrivateMemorySize64}, " +
                $"workingSetBytes={process.WorkingSet64}, peakWorkingSetBytes={process.PeakWorkingSet64}, " +
                $"managedBytes={GC.GetTotalMemory(forceFullCollection: false)}, handles={process.HandleCount}, " +
                $"started={process.StartTime:O}");
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or
            InvalidOperationException or NotSupportedException)
        {
            report.AppendLine($"Process: memory snapshot unavailable ({exception.GetType().Name})");
        }
        report.AppendLine();
        foreach (var row in Rows)
        {
            AppendDiagnostic(report, row, 0);
        }

        return report.ToString().TrimEnd();
    }

    /// <summary>
    /// Refreshes only the readout values. Error rows stay in place so a live
    /// tachometer refresh cannot erase a communication failure from diagnostics.
    /// </summary>
    internal void UpdateDeviceTelemetry(
        IReadOnlyList<DeviceDescriptor> descriptors,
        RazerDeviceTelemetry telemetry)
    {
        _lastSnapshot = new DeviceSnapshot(descriptors, telemetry.CapturedAt);
        UpdateTelemetryRows(descriptors, _readouts.Capture(descriptors, telemetry));
    }

    internal void UpdateLiveTelemetry(
        IReadOnlyList<DeviceDescriptor> descriptors, RazerDeviceLiveTelemetry live, DeviceQueryStatus status)
    {
        if (_readouts.ApplyLive(live, status) && _readouts.Current is { } current)
            UpdateTelemetryRows(descriptors, current);
    }

    private void UpdateTelemetryRows(IReadOnlyList<DeviceDescriptor> descriptors, RazerDeviceTelemetry telemetry)
    {
        foreach (var descriptor in descriptors)
        {
            if (!_telemetryRows.TryGetValue(descriptor.Id, out var row)) continue;
            var fresh = new DeviceRowViewModel(descriptor, telemetry);
            row.UpdateProtocolDetails(fresh.ProtocolDetails);
            row.UpdateSummary(fresh);
        }
    }

    internal void Rebuild(
        DeviceSnapshot snapshot,
        RazerDeviceTelemetry telemetry,
        IReadOnlyList<string> errors,
        bool render = true)
    {
        _lastSnapshot = snapshot;
        _lastErrors = errors;
        var current = _readouts.Capture(snapshot.Devices, telemetry);
        if (render) RebuildRows(snapshot, current, errors);
    }

    private void RebuildRows(DeviceSnapshot snapshot, RazerDeviceTelemetry telemetry, IReadOnlyList<string> errors)
    {
        Rows.Clear();
        _telemetryRows.Clear();
        _accessoryRows.Clear();
        var groups = new Dictionary<string, DiagnosticRowViewModel>(StringComparer.OrdinalIgnoreCase);
        var profileGroups = new Dictionary<string, (DeviceDescriptor Device, DiagnosticRowViewModel Row)>(StringComparer.OrdinalIgnoreCase);
        var errorBrush = new SolidColorBrush(Color.FromArgb(255, 255, 107, 107));
        var bladeName = snapshot.Devices.FirstOrDefault(device => DeviceProtocolFamilies.IsBlade(device.ProtocolFamily))?.Name
            ?? "Razer Blade";
        var viperName = snapshot.Devices.FirstOrDefault(device => device.ProtocolFamily == DeviceProtocolFamilies.Viper)?.Name
            ?? "Razer Viper";
        var deviceRows = snapshot.Devices
            .Select(device => new DeviceRowViewModel(device, telemetry))
            .ToArray();
        var detailProductIds = deviceRows
            .Where(row => row.ProtocolDetails.Any(detail => detail.IsAvailable))
            .Select(row => row.ProductId)
            .ToHashSet();
        var razerHidProductIds = _razerHid.Devices
            .Select(row => row.Connection.Definition.ProductId)
            .ToHashSet();
        foreach (var (descriptor, row) in snapshot.Devices.Zip(deviceRows))
        {
            if (!detailProductIds.Contains(row.ProductId) && razerHidProductIds.Contains(row.ProductId))
            {
                continue;
            }
            var group = CreateDeviceRow(row);
            Rows.Add(group);
            groups.TryAdd(row.Name, group);
            profileGroups[row.Id] = (descriptor, group);
        }

        AddRazerHidRows(groups, errorBrush, detailProductIds, profileGroups);

        var profilePrefix = AppStrings.FormatText("ProfileApplyError", string.Empty);
        foreach (var error in errors)
        {
            var isProfile = error.StartsWith(profilePrefix, StringComparison.Ordinal);
            var message = isProfile ? error[profilePrefix.Length..].TrimStart() : error;
            var separator = FindDiagnosticSeparator(message);
            var rawCapability = separator > 0 ? message[..separator] : string.Empty;
            var detail = LocalizeDiagnosticDetail(separator > 0 ? message[(separator + 1)..].TrimStart() : message);
            var (capability, deviceName) = LocalizeTelemetryError(rawCapability, bladeName, viperName);
            var group = ProfileErrorGroup(rawCapability, profileGroups);
            if (group is not null || rawCapability.StartsWith(ProfileDeviceKeyPrefix, StringComparison.OrdinalIgnoreCase) ||
                rawCapability.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                deviceName = group?.Device ?? AppStrings.Text("Text_CAF15352");
                capability = AppStrings.Text("Text_23A7CCBC");
            }
            else if (isProfile && message.StartsWith("Blade", StringComparison.OrdinalIgnoreCase) ||
                error.StartsWith(AppStrings.FormatText("LightingError", string.Empty), StringComparison.Ordinal) ||
                error.StartsWith(AppStrings.FormatText("FanControlError", string.Empty), StringComparison.Ordinal))
            {
                deviceName = bladeName;
                capability = rawCapability;
            }
            else if (isProfile && message.StartsWith("Viper", StringComparison.OrdinalIgnoreCase) ||
                error.StartsWith(AppStrings.FormatText("ViperMappingProfileError", string.Empty), StringComparison.Ordinal) ||
                error == AppStrings.Text("ViperMappingReadProfileSaveFailed"))
            {
                deviceName = viperName;
                capability = string.IsNullOrEmpty(rawCapability)
                    ? AppStrings.Text("Text_23A7CCBC")
                    : rawCapability;
            }
            else if (isProfile)
            {
                capability = AppStrings.Text("Text_23A7CCBC");
            }
            if (group is null && !groups.TryGetValue(deviceName, out group))
            {
                group = new DiagnosticRowViewModel(deviceName, AppStrings.Text("Text_DA035EAB"),
                    AppStrings.Text("Text_6027BEB0"), string.Empty, errorBrush);
                Rows.Add(group);
                groups.Add(deviceName, group);
            }
            group.AddIssue(new DiagnosticRowViewModel(deviceName, capability,
                AppStrings.Text("Text_6027BEB0"), detail, errorBrush));
        }

        DiagnosticRowViewModel? startupGroup = null;
        foreach (var error in _startupDiagnostics)
        {
            var separator = FindDiagnosticSeparator(error);
            var source = separator > 0 ? error[..separator] : AppStrings.Text("Text_23A7CCBC");
            var detail = separator > 0 ? error[(separator + 1)..] : error;
            if (startupGroup is null)
            {
                startupGroup = new DiagnosticRowViewModel(AppStrings.Text("Text_6634ED40"),
                    AppStrings.Text("Text_23A7CCBC"), AppStrings.Text("Text_4B4189B0"),
                    string.Empty, errorBrush);
                Rows.Add(startupGroup);
            }
            startupGroup.AddIssue(new DiagnosticRowViewModel(startupGroup.Device, source,
                AppStrings.Text("Text_4B4189B0"), detail, errorBrush));
        }

        RefreshAccessoryRows();
        if (Rows.Count == 0) AddFallbackRow();
    }

    private DiagnosticRowViewModel CreateDeviceRow(DeviceRowViewModel row)
    {
        var group = new DiagnosticRowViewModel(
            row.Name,
            row.Capability,
            row.IsPresent
                ? AppStrings.Text("BlackSharkStatusConnected")
                : row.Access,
            $"{row.Access} · {row.ReportInfo}",
            row.StatusBrush);
        foreach (var detail in row.ProtocolDetails)
        {
            group.AddProtocolDetail(detail);
        }
        if (group.ProtocolDetails.Count > 0 || DeviceProtocolFamilies.IsBlade(row.ProtocolFamily))
            _telemetryRows[row.Id] = group;
        return group;
    }

    private static void AppendDiagnostic(
        StringBuilder report,
        DiagnosticRowViewModel row,
        int depth)
    {
        report.Append(' ', depth * 2)
            .Append(row.Device)
            .Append(" | ")
            .Append(row.Capability)
            .Append(" | ")
            .Append(row.Status)
            .Append(" | ")
            .AppendLine(row.ReportDetail);
        foreach (var protocol in row.ProtocolDetails)
        {
            report.Append(' ', (depth + 1) * 2)
                .Append(protocol.Capability)
                .Append(" | ")
                .Append(protocol.Status)
                .Append(" | ")
                .AppendLine(protocol.Detail);
        }
        foreach (var issue in row.Issues)
        {
            AppendDiagnostic(report, issue, depth + 1);
        }
    }

    /// <summary>
    /// Names the capabilities that actually failed. The generic "writes are paused" text
    /// alone leaves a device owner with nothing to act on.
    /// </summary>
    private static string DescribeFailedReads(RazerHidDeviceViewModel device)
    {
        var failures = device.BasicErrors;
        return failures.Count == 0
            ? device.ErrorText
            : AppStrings.FormatText("RazerHidFailedReadsDetail",
                string.Join("; ", failures.Select(read =>
                    $"{AppStrings.Text("RazerHidCapability" + read.Key)}: {read.Value}")));
    }

    private static DiagnosticRowViewModel? ProfileErrorGroup(string source,
        Dictionary<string, (DeviceDescriptor Device, DiagnosticRowViewModel Row)> devices)
    {
        if (devices.TryGetValue(source, out var found)) return found.Row;
        var split = source.LastIndexOf('/'); // DeviceProfileApplyCoordinator emits <device id>/<setting key>.
        if (split > 0 && devices.TryGetValue(source[..split], out found)) return found.Row;
        if (!source.StartsWith(ProfileDeviceKeyPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = source[ProfileDeviceKeyPrefix.Length..].Split('/', 4);
        if (parts.Length < 2 || !ushort.TryParse(parts[0], System.Globalization.NumberStyles.HexNumber, null, out var vendor) ||
            !ushort.TryParse(parts[1], System.Globalization.NumberStyles.HexNumber, null, out var product)) return null;
        var candidates = devices.Values.Where(item => item.Device.VendorId == vendor && item.Device.ProductId == product);
        if (parts.Length > 2 && parts[2].Length > 0)
        {
            var instance = Uri.UnescapeDataString(parts[2]);
            var exact = candidates.FirstOrDefault(item => string.Equals(item.Device.InstanceId, instance, StringComparison.OrdinalIgnoreCase));
            if (exact.Row is not null) return exact.Row;
            // Older discovery snapshots carry only VID/PID. A known, different instance is not an alias.
            candidates = candidates.Where(item => string.IsNullOrEmpty(item.Device.InstanceId));
        }
        var rows = candidates.Select(item => item.Row).Distinct().Take(2).ToArray();
        return rows.Length == 1 ? rows[0] : null;
    }

    private static (string Capability, string Device) LocalizeTelemetryError(
        string rawCapability,
        string bladeName,
        string viperName)
    {
        var mapping = rawCapability switch
        {
            "Keyboard brightness" => ("Text_5F0C27DB", bladeName),
            "Keyboard effect" => ("DiagnosticKeyboardEffect", bladeName),
            "Performance and fan state" => ("DiagnosticPerformanceFan", bladeName),
            "Performance mode" => ("DiagnosticPerformanceFan", bladeName),
            "Fan mode" => ("DiagnosticPerformanceFan", bladeName),
            "Fan target" => ("BladeFanTargetRpmLabel", bladeName),
            "Current CPU fan speed" => ("Text_5FCEEE13", bladeName),
            "Current GPU fan speed" => ("Text_737DBF87", bladeName),
            "CPU advanced fan mode" => ("Text_BE0A43ED", bladeName),
            "GPU advanced fan mode" => ("Text_37B37761", bladeName),
            "CPU/GPU Boost" => ("Text_1DE2FEA3", bladeName),
            "Charge limit" => ("Text_DEE979FD", bladeName),
            "Power Mode Control" => ("DiagnosticPowerModeControl", bladeName),
            "Startup animation" => ("Text_AA91A1FF", bladeName),
            "Native display mode" => ("Text_24A8C247", bladeName),
            "SKU hardware configuration" => ("Text_9D1351CB", bladeName),
            "Blade Logo" => ("DiagnosticBladeLogo", bladeName),
            "Blade display brightness" => ("ProfileSummary_Item_DisplayBrightness", bladeName),
            "Gaming mode" => ("ProfileSummary_Item_GamingMode", bladeName), "Adapter power" => ("DiagnosticAdapterPower", bladeName),
            "Auto sleep" => ("BladeAutoSleepTitle/Text", bladeName), "Time to dim" => ("BladeTimeToDimTitle/Text", bladeName),
            "Indicator LED" => ("BladeIndicatorLedTitle/Text", bladeName), "GPU card detection" => ("BladeGpuCardDetectionTitle/Text", bladeName),
            "Fn row behavior" => ("BladeFnKeyLabel", bladeName), "MCU firmware version" => ("FirmwareMcuLabel", bladeName),
            "Mouse battery" => ("Text_8B2E15F8", viperName),
            "Mouse polling rate" => ("DiagnosticMousePollingRate", viperName),
            "Mouse DPI" => ("Text_25083B1F", viperName),
            "Mouse idle timeout" => ("DiagnosticMouseIdleTimeout", viperName),
            "Mouse DPI stages" => ("Text_6D7EF7B5", viperName),
            "Mouse low-battery threshold" => ("Text_B98036FA", viperName),
            "Mouse link" => ("DiagnosticMouseLink", viperName),
            _ => ("Text_D0003708", AppStrings.Text("Text_CAF15352")),
        };
        return (AppStrings.Text(mapping.Item1), mapping.Item2);
    }

    private static string LocalizeDiagnosticDetail(string detail) =>
        detail.StartsWith("The device timed out", StringComparison.OrdinalIgnoreCase)
            ? AppStrings.Text("DiagnosticDeviceTimedOut")
            : detail.StartsWith("The device is asleep or powered off", StringComparison.OrdinalIgnoreCase)
                ? AppStrings.Text("DiagnosticDeviceWirelessIdle")
                : detail.StartsWith("The RazerHid connection is not available", StringComparison.OrdinalIgnoreCase)
                    ? AppStrings.Text("RazerHidProtocolRescanRequired")
                    : detail.StartsWith("Windows did not report one active internal display path", StringComparison.OrdinalIgnoreCase)
                        ? AppStrings.Text("DiagnosticNoActiveInternalDisplay")
                        : detail.Contains("does not support this command", StringComparison.OrdinalIgnoreCase) ? AppStrings.Text("Text_43154C61") : detail;

    private static int FindDiagnosticSeparator(string value)
    {
        // A profile device key starts with "opensynapse://"; its scheme colon is not
        // the capability/detail separator.
        var start = value.StartsWith(ProfileDeviceKeyPrefix, StringComparison.OrdinalIgnoreCase) ? ProfileDeviceKeyPrefix.Length : 0;
        var index = value.AsSpan(start).IndexOfAny(':', '\uFF1A');
        return index < 0 ? -1 : start + index;
    }

    private const string ProfileDeviceKeyPrefix = "opensynapse://";
}
