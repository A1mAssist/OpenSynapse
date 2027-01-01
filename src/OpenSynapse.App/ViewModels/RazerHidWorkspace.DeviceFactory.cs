using System.Globalization;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;
using OpenSynapse.App.Runtime;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerHidWorkspace
{
    private RazerHidDeviceViewModel CreateDeviceViewModel(
        RazerHidDeviceConnection connection)
    {
        RazerHidDeviceViewModel device = new(
            _deviceService ?? throw new InvalidOperationException("RazerHid service is unavailable."),
            connection,
            _currentPowerSource,
            (powerState, zone) => ProfileResolver.ResolveRazerHidLighting(
                GetDeviceProfileDocument(connection),
                connection.ToDescriptor(),
                powerState,
                ((byte)zone).ToString(CultureInfo.InvariantCulture),
                ((byte)connection.Definition.DefaultLedZone).ToString(CultureInfo.InvariantCulture)),
            (powerState, zone, profile, token) => SaveLightingAsync(
                connection,
                powerState,
                zone,
                profile,
                token),
            () => IsLightingEnabled(connection),
            () => IsChromaOverrideEnabled(connection),
            (lightingEnabled, chromaOverrideEnabled, token) => SaveLightingSettingsAsync(
                connection,
                lightingEnabled,
                chromaOverrideEnabled,
                token),
            _chromaIntegrationEnabled(),
            () => GetDeviceProfileDefinition(connection).Macros,
            () => GetDeviceProfileDefinition(connection),
            _saveProfileAsync,
            _getMachineSettings,
            _saveMachineSettingsAsync,
            () => GetDeviceProfileDocument(connection),
            message => _diagnosticLog.TryWrite("mapping", message),
            (apply, token) => ChromaLightingSettingsApplier?.Invoke(connection.InstanceId, apply, token) ?? apply(),
            profileOperationGate: _profileOperationGate,
            mappingFactory: MappingFactory is { } factory ? () => factory(connection) : null,
            driverModeResolver: productId => _privateKeyRuntime.IsDriverMode(productId),
            driverModeRestore: RestoreMouseNormalModeAsync,
            mouseDockLighting: _mouseDockLighting,
            getSoftwareProfileNames: () => ProfileCatalog.GetNames(_getProfile()),
            lightingSession: _softwareLightingOwner.GetOrCreate(connection));
        device.LightingPowerProfile = () => GetDeviceProfileDefinition(connection);
        device.LoadLightingPower();
        device.BrightnessProfileSaver = (power, zone, profile, token) =>
            SaveLightingBrightnessAsync(connection, power, zone, profile, token);
        device.StudioBrightnessApplier = (zone, brightness, token) =>
            BrightnessStudioApplier?.Invoke(connection.InstanceId, zone, brightness, token) ??
            Task.FromResult(false);
        if (connection.Definition.Category == OpenSynapse.Core.Devices.DeviceCategory.Mouse)
        {
            if (OpenSynapse.Windows.Protocols.RazerLegacyMouseMappingCatalog.Find(connection.Definition.ProductId) is not null)
            {
                device.MappingAppliedAsync = _ => Task.CompletedTask;
                device.SoftwareMappingPreflightAsync = token => _deviceService!.GetMappingButtonIdsAsync(connection, token);
            }
            else
            {
                device.MappingAppliedAsync = token => EnsureMouseHostMappingAsync(connection.Definition.ProductId, token);
                device.SoftwareMappingPreflightAsync = token => ValidateMouseHostPrerequisitesAsync(connection, token);
            }
        }
        device.AttachMatrixLayout((pid, token) => _matrixLayoutLoader.LoadLayoutAsync(pid, token,
            OpenSynapse.Core.Devices.RazerProductEditions.ArtworkEdition(pid, connection.EditionId)), _dispatcherQueue);
        device.KeyboardMappingPolicy = KeyboardMappingPolicy;
        if (CommandDialHost is { } commandDialHost)
        {
            device.AttachCommandDial(
                commandDialHost,
                token => LoadCommandDialSettingsAsync(connection, token),
                (settings, token) => SaveCommandDialSettingsAsync(connection, settings, token));
        }
        device.Onboard.LocalMacroProvider = _localMacros;
        device.SoftwareMacroBinder = _softwareMacroBinder;
        device.SoftwareMacroClearer = _softwareMacroClearer;
        if (KeypadMacroTransactionFactory is { } begin)
            device.KeypadMacroTransactionFactory = token => begin(connection.UsesHostKeyboard
                ? () => GetDeviceProfileDefinition(connection) : null, token);
        device.ChromaOutputRetry = token =>
            ChromaOutputRetry?.Invoke(connection.InstanceId, token) ?? Task.CompletedTask;
        device.SetChromaOutputError(_chromaOutputErrors.GetValueOrDefault(connection.InstanceId));
        device.HapticBrowserForegroundCandidateProvider = () =>
            _hapticBrowserEvents?.RecentExecutables.FirstOrDefault();
        device.HapticBrowserRuntimeRefresh = token =>
            EvaluateHapticBrowserModesAsync(force: true, token);
        device.DpiMatcherMouseProvider = () => CurrentConnections
            .Where(item => item.IsReady && item.Definition.Category == OpenSynapse.Core.Devices.DeviceCategory.Mouse)
            .Select(item => (item.InstanceId, item.DisplayName))
            .ToArray();
        return device;
    }

    private RazerHidLightingSession CreateLightingSession(RazerHidDeviceConnection connection) => new(
        _deviceService!, connection,
        () => CurrentConnections.Any(current => !current.IsDisconnected && current.IsReady &&
            current.Definition.ProductId == connection.Definition.ProductId && current.IsSameEndpoint(connection)),
        () => IsLightingEnabled(connection), () => IsChromaOverrideEnabled(connection),
        message => _diagnosticLog.TryWrite("software-lighting", message));

    private async Task<bool> RestoreLightingSessionAsync(RazerHidDeviceConnection connection,
        RazerHidLightingSession session, bool requireRestore, CancellationToken token)
    {
        var document = GetDeviceProfileDocument(connection);
        var power = _currentPowerSource();
        var descriptor = connection.ToDescriptor();
        var zone = connection.Definition.DefaultLedZone;
        var profile = ProfileResolver.ResolveRazerHidLighting(document, descriptor, power,
            ((byte)zone).ToString(CultureInfo.InvariantCulture), ((byte)zone).ToString(CultureInfo.InvariantCulture));
        session.LightingEnabled = IsLightingEnabled(connection);
        session.ChromaOverrideEnabled = IsChromaOverrideEnabled(connection);
        if (session.LightingEnabled && profile is not null &&
            Enum.TryParse<RazerHidLightingEffect>(profile.Effect, true, out var effect) &&
            effect.ToString().StartsWith("Software", StringComparison.Ordinal))
        {
            await session.StartAsync(profile, token);
            if (!session.IsRunning) return false;
            if (profile.Parameters.TryGetValue("brightness", out var raw) && byte.TryParse(raw, out var brightness) &&
                !RazerHidLightingProtocol.UsesSoftwareBrightness(connection.Definition.ProductId) &&
                connection.LightingZones.GetValueOrDefault(zone)?.CanWriteBrightness == true)
                await _deviceService!.SetBrightnessAsync(connection, brightness, connection.Definition.DefaultStorage, zone, token);
            if (profile.Parameters.TryGetValue("enabled", out raw) && bool.TryParse(raw, out var enabled) &&
                connection.LightingZones.GetValueOrDefault(zone)?.CanWriteState == true)
                await _deviceService!.SetLedStateAsync(connection, connection.Definition.DefaultStorage, zone, enabled, token);
            return true;
        }
        if (profile is null && session.LightingEnabled) return !requireRestore;
        var applier = new RazerHidProfileApplier(_deviceService!, device => ResolveConnection(device),
            null, KeyboardMappingPolicy, _mouseDockLighting);
        var context = new DeviceProfileApplyContext(document, descriptor, power,
            ProfileResolver.Resolve(document, descriptor, power)) { ForceLighting = true };
        var result = await applier.ApplyLightingOnlyAsync(context, token);
        return result.Status == ProfileDeviceApplyStatus.Applied &&
            result.Items.Any(item => item.Status is ProfileSettingApplyStatus.Applied or ProfileSettingApplyStatus.AppliedUnverified);
    }
}
