using System.ComponentModel;
using System.IO;
using Microsoft.UI.Xaml;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Macros;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Input;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    /// <summary>
    /// Keeps driver mode in step with the bindings. A mouse only needs it while a
    /// macro is bound to one of its private keys; otherwise the firmware keeps the
    /// key and nothing changes for the user.
    /// </summary>
    internal async Task SyncPrivateKeyDriverModeAsync(CancellationToken cancellationToken = default,
        bool waitForPendingSync = true, bool macrosChanged = false)
    {
        if (IsDeviceIoPaused) return;
        if (_deviceService is null || _profileMappingTransition) return;
        // Pointer activity can arrive faster than a sleeping device answers.
        if (!await _mouseModeSyncGate.WaitAsync(waitForPendingSync ? Timeout.Infinite : 0, cancellationToken)
                .ConfigureAwait(true)) return;
        try
        {
            var editing = false;
            await RunOnDispatcherAsync(() =>
            {
                editing = Devices.Any(row => row.Detail?.IsMappingOperationActive == true);
                return Task.CompletedTask;
            });
            if (_profileMappingTransition || editing) return;
            if (macrosChanged)
                await _deviceService.RefreshHostKeyboardsAsync(CurrentConnections, ReportOperationError, cancellationToken);
            await SyncPrivateKeyDriverModeCoreAsync(cancellationToken).ConfigureAwait(true);
        }
        finally { _mouseModeSyncGate.Release(); }
    }

    private async Task SyncPrivateKeyDriverModeCoreAsync(CancellationToken cancellationToken)
    {
        if (IsDeviceIoPaused) return;
        var wanted = new HashSet<ushort>();
        await RunOnDispatcherAsync(() =>
        {
            var connections = CurrentConnections;
            foreach (var connection in connections)
            {
                var profile = GetDeviceProfileDefinition(connection);
                // Built-in actions need the same mode ownership as user macros.
                var required = profile.Macros.Concat(profile.SystemMacros).Any(macro =>
                    macro.Enabled && macro.AllTriggers.Any(trigger =>
                        RequiresMouseHostMapping(macro, trigger, connection)));
                if (!required) continue;
                // Binding identities may be BLE aliases; only the actual USB connection selects a mode.
                wanted.Add(connection.Definition.ProductId);
            }
            return Task.CompletedTask;
        }).ConfigureAwait(true);

        try
        {
            await _privateKeyRuntime
                .SyncAsync(wanted, cancellationToken, PrepareMouseHostMappingAsync, StopMouseHostMappingAsync)
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (
            !cancellationToken.IsCancellationRequested &&
            exception is Win32Exception or IOException or InvalidOperationException)
        {
            _diagnosticLog.TryWrite(
                "mouse-private-key",
                $"driver-mode sync failed: {exception.Message}");
        }
    }

    internal async Task<string?> BindSoftwareMacroTriggerAsync(
        string macroId,
        MacroInput input,
        MacroTriggerMode triggerMode,
        MacroPlaybackMode playbackMode,
        int repeatCount,
        bool hyperShiftLayer,
        MacroSoftwareBinding? existingBinding,
        CancellationToken cancellationToken)
    {
        var device = FindDeviceForTrigger(input);
        if (device is null)
        {
            return AppStrings.Text("MacroTriggerDeviceMissing");
        }
        if (!RazerSoftwareMacroAssignmentPolicy.CanAssign(input, device.Connection.Definition.ProductId))
            return AppStrings.Text(input.Kind == MacroInputKind.NagaSideButton
                ? "RazerMappingSoftwareConnectionUnavailable" : "RazerMappingMacroSoftwareUnavailable");
        if (device.MappingVisibility != Visibility.Visible)
        {
            return AppStrings.Text("RazerMappingMacroSoftwareUnavailable");
        }

        return await device.Mapping.BindSoftwareMacroAsync(
                macroId,
                input,
                triggerMode,
                playbackMode,
                repeatCount,
                hyperShiftLayer,
                existingBinding,
                cancellationToken)
            .ConfigureAwait(true);
    }

    internal void InvalidateMappings(string? instanceId = null)
    {
        foreach (var device in Devices.Select(row => row.Detail).Append(SelectedDevice).OfType<RazerHidDeviceViewModel>().Distinct())
        {
            if (instanceId is null)
                device.InvalidateMacroBindings();
            else if (StringComparer.OrdinalIgnoreCase.Equals(device.InstanceId, instanceId))
                device.InvalidateMapping();
        }
    }

    /// <summary>
    /// Driver mode makes the firmware stop applying its own mappings, so a
    /// TurboButton row has to repeat on the host while a macro holds the mouse there.
    /// </summary>
    internal RazerTurboBinding? ResolveTurboBinding(MacroInput input, bool hyperShift)
    {
        if (input.Kind != MacroInputKind.RazerKey ||
            input.DeviceId is not (> 0 and <= ushort.MaxValue))
        {
            return null;
        }

        var productId = (ushort)input.DeviceId;
        if (OpenSynapse.Windows.Protocols.RazerLegacyMouseMappingCatalog.Find(productId) is not null) return null;
        bool Fits(RazerHidDeviceConnection connection) =>
            connection.Definition.ProductId == productId &&
            connection.IsReady &&
            (string.IsNullOrWhiteSpace(input.InstanceId) ||
             StringComparer.OrdinalIgnoreCase.Equals(
                 connection.InstanceId, input.InstanceId));

        var connection = SelectedDevice is { } selected && Fits(selected.Connection)
            ? selected.Connection
            : CurrentConnections.FirstOrDefault(Fits);
        if (connection is null || connection.Definition.Category != DeviceCategory.Mouse)
        {
            return null;
        }
        // The device-scoped mapping runtime already owns Turbo output for this mouse.
        if (_mouseHostSessions.TryGetValue(connection.InstanceId, out var session) && session.IsRunning) return null;

        var key = ProfileResolver.GetDeviceKey(connection.ToDescriptor());
        return GetDeviceProfileDefinition(connection).Devices.TryGetValue(key, out var settings) &&
               settings.Viper.ButtonMappings is { } mappings
            ? RazerTurboBindingResolver.Resolve(
                mappings, productId, input.RazerKeyCode, IsNaga(connection), hyperShift)
            : null;
    }

    private RazerHidDeviceViewModel? FindDeviceForTrigger(MacroInput input)
    {
        if (input.Kind == MacroInputKind.NagaSideButton)
        {
            var matches = Devices.Where(row => row.Connection.IsReady && IsNaga(row.Connection) &&
                RazerNagaSideButtons.MatchesDevice(input.DeviceId, input.InstanceId,
                    row.Connection.Definition.ProductId, row.Connection.InstanceId)).ToArray();
            if (matches.Length != 1) return null;
            var naga = matches[0];
            var device = naga.Detail ?? CreateDeviceViewModel(naga.Connection);
            naga.AttachDetail(device);
            return device;
        }

        if (input.Kind == MacroInputKind.MouseButton && input.MouseButton > 5)
        {
            if (SelectedDevice is { } selected && IsMouse(selected.Connection))
            {
                return selected;
            }

            var mouse = Devices.FirstOrDefault(row =>
                row.Connection.IsReady && IsMouse(row.Connection));
            if (mouse is not null)
            {
                var device = mouse.Detail ?? CreateDeviceViewModel(mouse.Connection);
                mouse.AttachDetail(device);
                return device;
            }
        }

        if (input.DeviceId is > 0 and <= ushort.MaxValue)
        {
            var productId = (ushort)input.DeviceId;
            bool Fits(RazerHidDeviceConnection connection) =>
                connection.Definition.ProductId == productId &&
                connection.IsReady &&
                (string.IsNullOrWhiteSpace(input.InstanceId) ||
                 StringComparer.OrdinalIgnoreCase.Equals(
                     connection.InstanceId, input.InstanceId));
            if (SelectedDevice is { } selected && Fits(selected.Connection))
            {
                return selected;
            }

            var row = Devices.FirstOrDefault(candidate => Fits(candidate.Connection));
            if (row is not null)
            {
                var device = row.Detail ?? CreateDeviceViewModel(row.Connection);
                row.AttachDetail(device);
                return device;
            }
        }

        return null;
    }

    private static bool IsNaga(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Mouse &&
        RazerNagaSideButtons.IsNaga(
            0x1532,
            connection.Definition.ProductId,
            connection.Definition.DisplayName);

    private static bool IsMouse(RazerHidDeviceConnection connection) =>
        connection.Definition.Category == DeviceCategory.Mouse;
}
