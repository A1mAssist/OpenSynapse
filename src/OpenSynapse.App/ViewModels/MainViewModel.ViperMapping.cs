using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// The Viper keeps its Product 184 mapping transport and its profile-level button
/// assignments, but now lives inside the shared RazerHid device page.
/// </summary>
public sealed partial class MainViewModel
{
    private string _viperMappingFingerprint = string.Empty;

    private RazerHidMappingViewModel CreateViperMappingViewModel(RazerHidDeviceConnection connection) =>
        new(
            new RazerViperMappingTransport(_deviceTelemetryReader, () => _deviceDescriptors),
            canWrite: true,
            actionCatalog: RazerViperMappingActionCatalog.Instance,
            productId: 0x00B8,
            deviceKind: RazerMappingDeviceKind.Mouse,
            localMacros: () => Macros.Items.Select(macro => macro.Definition).ToArray(),
            systemMacros: () =>
            {
                var document = _profile;
                return document.Profiles.TryGetValue(document.ActiveProfileName, out var active)
                    ? SystemMacroCatalog.Bindings(active.SystemMacros)
                    : [];
            },
            // The mapping page reports bundle button ids (0x60 DPI cycle up), while the
            // private key stream reports the DKM code (82). Resolve through the bundle map
            // so the DPI keys can host a macro at all.
            softwareTriggerResolver: buttonId =>
                RazerMouseMacroTriggerResolver.Resolve(0x00B8, buttonId, isNaga: false),
            softwareTriggerBinder: Macros.TryApplyMacroBindingAsync,
            softwareTriggerClearer: Macros.TryClearMacroTriggerAsync,
            softwareProfiles: () => ProfileCatalog.GetNames(_profile),
            afterApplyAsync: PersistViperMappingProfileAsync,
            mappingCompletedAsync: token => RazerHid.EnsureMouseHostMappingAsync(0x00B8, token))
        { DeviceInstanceId = connection.InstanceId };

    private async Task PersistViperMappingProfileAsync(CancellationToken cancellationToken)
    {
        var previous = _profile.Global.Viper.ButtonAssignments;
        var actual = await _deviceTelemetryReader.ReadViperButtonAssignmentsAsync(
            _deviceDescriptors, cancellationToken).ConfigureAwait(true);
        _profile.Global.Viper.ButtonAssignments = actual.Select(ToProfileAssignment).ToList();
        try
        {
            if (!await SaveProfileAsync(cancellationToken).ConfigureAwait(true))
            {
                throw new IOException(AppStrings.Text("ViperMappingReadProfileSaveFailed"));
            }
        }
        catch
        {
            _profile.Global.Viper.ButtonAssignments = previous;
            throw;
        }
    }

    private async Task<string?> ApplyViperMappingAsync(
        DeviceDescriptor? viper,
        PowerSourceKind powerState,
        CancellationToken cancellationToken)
    {
        if (viper is null || viper.Access != DeviceAccessState.Available)
        {
            _viperMappingFingerprint = string.Empty;
            return null;
        }

        // The receiver is online but the mouse is asleep: retry quietly once it wakes.
        if (Refresh.LastTelemetry?.ViperWirelessLinkDown == true)
        {
            _viperMappingFingerprint = string.Empty;
            return null;
        }

        var profile = ProfileResolver.Resolve(_profile, viper, powerState).Viper;
        var fingerprint = CreateMappingFingerprint(viper.Id, profile.ButtonAssignments);
        if (StringComparer.Ordinal.Equals(_viperMappingFingerprint, fingerprint))
        {
            return null;
        }

        try
        {
            if (profile.ButtonAssignments is null)
            {
                var actual = await _deviceTelemetryReader.ReadViperButtonAssignmentsAsync(
                    _deviceDescriptors, cancellationToken).ConfigureAwait(true);
                var previous = _profile.Global.Viper.ButtonAssignments;
                _profile.Global.Viper.ButtonAssignments = actual.Select(ToProfileAssignment).ToList();
                if (!await SaveProfileAsync(cancellationToken).ConfigureAwait(true))
                {
                    _profile.Global.Viper.ButtonAssignments = previous;
                    return AppStrings.Text("ViperMappingReadProfileSaveFailed");
                }
                fingerprint = CreateMappingFingerprint(viper.Id, _profile.Global.Viper.ButtonAssignments);
            }
            else
            {
                await _deviceTelemetryReader.SetViperButtonAssignmentsAsync(
                    _deviceDescriptors,
                    profile.ButtonAssignments.Select(ToDeviceAssignment).ToArray(),
                    cancellationToken).ConfigureAwait(true);
            }

            _viperMappingFingerprint = fingerprint;
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            _viperMappingFingerprint = string.Empty;
            return AppStrings.FormatText("ViperMappingProfileError", exception.Message);
        }
    }

    private string CreateMappingFingerprint(
        string devicePath,
        IReadOnlyList<ViperButtonAssignmentProfile>? assignments) =>
        string.Join('|',
            _profile.ActiveProfileName,
            devicePath,
            assignments is null
                ? "unmanaged"
                : string.Join(';', assignments
                    .OrderBy(item => item.ButtonId)
                    .ThenBy(item => item.Layer)
                    .Select(item =>
                        $"{item.ProfileId:X2}:{item.ButtonId:X2}:{(byte)item.Layer:X2}:{(byte)item.Function:X2}:{Convert.ToHexString(item.FunctionData.ToArray())}")));

    private static ViperButtonAssignment ToDeviceAssignment(ViperButtonAssignmentProfile assignment) => new(
        assignment.ProfileId,
        assignment.ButtonId,
        assignment.Layer,
        assignment.Function,
        assignment.FunctionData.ToArray());

    private static ViperButtonAssignmentProfile ToProfileAssignment(ViperButtonAssignment assignment) => new()
    {
        ProfileId = assignment.ProfileId,
        ButtonId = assignment.ButtonId,
        Layer = assignment.Layer,
        Function = assignment.Function,
        FunctionData = assignment.FunctionData.ToList(),
    };
}
