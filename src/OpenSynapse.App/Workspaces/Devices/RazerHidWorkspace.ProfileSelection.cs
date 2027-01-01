using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private readonly object _deviceProfileDocumentGate = new();
    private ProfileDocument? _deviceProfileDocumentSource;
    private readonly Dictionary<string, ProfileDocument> _deviceProfileDocuments =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Resolves the profile that currently owns one device, including an active
    /// per-application rule. Falls back to the manual profile outside MainViewModel.
    /// </summary>
    internal Func<RazerHidDeviceConnection, string>? DeviceProfileNameResolver { get; set; }

    private string ResolveDeviceProfileName(
        ProfileDocument document,
        RazerHidDeviceConnection connection)
    {
        var preferred = DeviceProfileNameResolver?.Invoke(connection)
            ?? MouseLightingProfileName?.Invoke(connection);
        if (!string.IsNullOrWhiteSpace(preferred) &&
            document.Profiles.ContainsKey(preferred))
        {
            return preferred;
        }
        if (DeviceProfileNameResolver is null && MouseLightingProfileName is null)
        {
            var active = _getActiveProfile();
            foreach (var pair in document.Profiles)
            {
                if (ReferenceEquals(pair.Value, active)) return pair.Key;
            }
        }
        if (document.Profiles.ContainsKey(document.ActiveProfileName))
        {
            return document.ActiveProfileName;
        }
        return document.Profiles.Keys.FirstOrDefault()
            ?? throw new InvalidOperationException(
                "The profile catalog does not contain a profile for this device.");
    }

    /// <summary>
    /// Read-only document view with ActiveProfileName set to this device's
    /// effective profile. The referenced profile object is live, not a copy.
    /// </summary>
    internal ProfileDocument GetDeviceProfileDocument(RazerHidDeviceConnection connection)
    {
        var source = _getProfile();
        var name = ResolveDeviceProfileName(source, connection);
        lock (_deviceProfileDocumentGate)
        {
            if (!ReferenceEquals(source, _deviceProfileDocumentSource))
            {
                _deviceProfileDocuments.Clear();
                _deviceProfileDocumentSource = source;
            }
            if (!_deviceProfileDocuments.TryGetValue(name, out var document) ||
                !source.Profiles.TryGetValue(name, out var current) ||
                !document.Profiles.TryGetValue(name, out var cached) ||
                !ReferenceEquals(cached, current))
            {
                document = DeviceProfileSelection.For(source, name);
                _deviceProfileDocuments[name] = document;
            }
            return document;
        }
    }

    internal ProfileDefinition GetDeviceProfileDefinition(RazerHidDeviceConnection connection)
    {
        var document = GetDeviceProfileDocument(connection);
        return document.Profiles[document.ActiveProfileName];
    }

    internal bool IsDeviceExcluded(RazerHidDeviceConnection connection) =>
        ProfileDeviceBindings.IsExcluded(
            GetDeviceProfileDefinition(connection),
            ProfileResolver.GetDeviceKey(connection.ToDescriptor()));

    /// <summary>
    /// Device-scoped input must use the effective profile's triggers even when a
    /// per-application rule differs from the globally selected manual profile.
    /// </summary>
    internal IReadOnlyList<MacroDefinition>? ResolveDeviceMacros(MacroInput input)
    {
        if (string.IsNullOrWhiteSpace(input.InstanceId) ||
            input.DeviceId is not (> 0 and <= ushort.MaxValue))
        {
            return null;
        }
        var productId = (ushort)input.DeviceId;
        var connection = CurrentConnections.FirstOrDefault(candidate =>
            StringComparer.OrdinalIgnoreCase.Equals(candidate.InstanceId, input.InstanceId) &&
            (candidate.Definition.ProductId == productId ||
             RazerProductAliases.Canonical(candidate.Definition.ProductId) ==
             RazerProductAliases.Canonical(productId)));
        if (connection is null) return null;
        var profile = GetDeviceProfileDefinition(connection);
        return profile.Macros.Concat(SystemMacroCatalog.Bindings(profile.SystemMacros))
            .Select(macro =>
            {
                var runtime = OpenSynapse.Windows.Macros.RazerKeypadMacroMigration.ForRuntime(macro);
                return ReferenceEquals(runtime, macro)
                    ? MacroDocumentService.Clone(macro)
                    : runtime;
            })
            .ToArray();
    }
}
