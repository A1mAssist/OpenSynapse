using System.Collections.Frozen;
using OpenSynapse.Core.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

public sealed partial class RazerHidDeviceService
{
    private static readonly IReadOnlySet<RazerHidBackendCapability> IndicatorLedCapabilities =
        new HashSet<RazerHidBackendCapability>
        {
            RazerHidBackendCapability.IndicatorLedConfigurationRead,
            RazerHidBackendCapability.IndicatorLedConfigurationWrite,
        }.ToFrozenSet();

    private static readonly IReadOnlySet<RazerHidBackendCapability> OptionalStateCapabilities =
        new HashSet<RazerHidBackendCapability>
        {
            RazerHidBackendCapability.AutoSleepRead,
            RazerHidBackendCapability.AutoSleepWrite,
            RazerHidBackendCapability.TimeToDimRead,
            RazerHidBackendCapability.TimeToDimWrite,
            RazerHidBackendCapability.IndicatorLedConfigurationRead,
            RazerHidBackendCapability.IndicatorLedConfigurationWrite,
            RazerHidBackendCapability.ProximitySensorRead,
            RazerHidBackendCapability.ProximitySensorWrite,
            RazerHidBackendCapability.SensorRotationRead,
            RazerHidBackendCapability.SensorRotationWrite,
            RazerHidBackendCapability.DynamicSensitivityRead,
            RazerHidBackendCapability.DynamicSensitivityWrite,
            RazerHidBackendCapability.SmartDimmingRead,
            RazerHidBackendCapability.SmartDimmingWrite,
            RazerHidBackendCapability.HapticBrowserModeRead,
            RazerHidBackendCapability.HapticBrowserModeWrite,
        }.ToFrozenSet();

    internal static bool ShouldExposeProximity(ushort productId, bool probeSucceeded) =>
        RazerCapabilityExposure.ShouldExpose(
            productId,
            RazerHidBackendCapability.ProximitySensorRead,
            probeSucceeded);

    /// <summary>
    /// Probes the optional power/indicator settings that otherwise leak from the shared
    /// middleware command table onto devices whose firmware does not implement them.
    /// </summary>
    internal async Task<IReadOnlySet<RazerHidBackendCapability>> ProbeOptionalStateCapabilitiesAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        CancellationToken cancellationToken = default)
    {
        if (definition.Category is not (DeviceCategory.Mouse or DeviceCategory.Keyboard) || RazerHidDeviceCatalog.IsReadProbe(definition))
        {
            return FrozenSet<RazerHidBackendCapability>.Empty;
        }

        var result = new HashSet<RazerHidBackendCapability>();

        if (definition.Category == DeviceCategory.Mouse)
        {
            var proximityProbeSucceeded = await ProbeProximitySensorAsync(
                    definition, devicePath, cancellationToken)
                .ConfigureAwait(false);
            if (RazerCapabilityExposure.ShouldExpose(
                    definition.ProductId,
                    RazerHidBackendCapability.ProximitySensorRead,
                    proximityProbeSucceeded))
            {
                result.Add(RazerHidBackendCapability.ProximitySensorRead);
                result.Add(RazerHidBackendCapability.ProximitySensorWrite);
            }

            if (await ProbeSensorRotationAsync(definition, devicePath, cancellationToken)
                    .ConfigureAwait(false))
            {
                result.Add(RazerHidBackendCapability.SensorRotationRead);
                result.Add(RazerHidBackendCapability.SensorRotationWrite);
            }

            var dynamicSensitivityProbeSucceeded = await ProbeDynamicSensitivityAsync(
                    definition, devicePath, cancellationToken)
                .ConfigureAwait(false);
            if (RazerCapabilityExposure.ShouldExpose(
                    definition.ProductId,
                    RazerHidBackendCapability.DynamicSensitivityRead,
                    dynamicSensitivityProbeSucceeded))
            {
                result.Add(RazerHidBackendCapability.DynamicSensitivityRead);
                result.Add(RazerHidBackendCapability.DynamicSensitivityWrite);
            }

            if (RazerHidDeviceService.SupportsSmartDimming(definition.ProductId) &&
                await ProbeSmartDimmingAsync(definition, devicePath, cancellationToken).ConfigureAwait(false))
            {
                result.Add(RazerHidBackendCapability.SmartDimmingRead);
                result.Add(RazerHidBackendCapability.SmartDimmingWrite);
            }
        }

        if (definition.HasSourceCapability("get_auto_sleep") &&
            definition.Transactions.ContainsKey(RazerFeatureReport.Operations.CatalogName("get_auto_sleep")) &&
            await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "misc.autoSleep",
                RazerHidMouseProtocol.GetAutoSleep(definition).Report,
                response =>
                {
                    _ = RazerHidMouseProtocol.ParseAutoSleepEnabled(response);
                    return true;
                }, cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.AutoSleepRead);
            result.Add(RazerHidBackendCapability.AutoSleepWrite);
        }

        if (definition.HasSourceCapability("get_time_to_dim") &&
            definition.Transactions.ContainsKey(RazerFeatureReport.Operations.CatalogName("get_time_to_dim")) &&
            await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
                "misc.timeToDim",
                RazerHidMouseProtocol.GetTimeToDim(definition).Report,
                response =>
                {
                    _ = RazerHidMouseProtocol.ParseTimeToDim(response);
                    return true;
                }, cancellationToken).ConfigureAwait(false))
        {
            result.Add(RazerHidBackendCapability.TimeToDimRead);
            result.Add(RazerHidBackendCapability.TimeToDimWrite);
        }

        if (await ProbeIndicatorLedAsync(definition, devicePath, cancellationToken).ConfigureAwait(false) == true)
        {
            result.UnionWith(IndicatorLedCapabilities);
        }

        return result.ToFrozenSet();
    }

    private Task<bool> ProbeSmartDimmingAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        if (!SupportsSmartDimming(definition.ProductId))
        {
            return Task.FromResult(false);
        }

        var request = RazerSmartDimmingProtocol.CreateGetRequest(MiddlewareTransactionId, 1);
        return ProbeMiddlewareAsync(
            definition.ProductId,
            devicePath,
            definition.DeviceWait,
            "mouse.smartDimming",
            request,
            response =>
            {
                _ = RazerSmartDimmingProtocol.Parse(response, request);
                return true;
            },
            cancellationToken);
    }

    private async Task<bool?> ProbeIndicatorLedAsync(
        RazerHidDeviceDefinition definition, string devicePath, CancellationToken cancellationToken)
    {
        if (!definition.HasSourceCapability("get_indicator_led_configuration") ||
            !definition.Transactions.ContainsKey(RazerFeatureReport.Operations.CatalogName("get_indicator_led_configuration")))
            return null;

        var rejected = false;
        var supported = await ProbeMiddlewareAsync(definition.ProductId, devicePath, definition.DeviceWait,
            "misc.indicatorLed",
            RazerHidMouseProtocol.GetIndicatorLedConfiguration(definition).Report,
            response =>
            {
                _ = RazerHidMouseProtocol.ParseIndicatorLedConfiguration(response);
                return true;
            }, cancellationToken, (_, error) => rejected = error is NotSupportedException).ConfigureAwait(false);
        // An unanswered or busy probe must stay retryable rather than declaring the endpoint unsupported.
        return supported ? true : rejected ? false : null;
    }

    private Task<bool> ProbeProximitySensorAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        var classId = RazerProximitySensorProtocol.DefaultProximityClassId;
        var sensorId = RazerProximitySensorProtocol.AvagoProximitySensorId;
        if (RazerProximitySensorProfiles.TryGet(definition.ProductId, out var profile))
        {
            classId = profile.ClassId;
            sensorId = profile.SensorId;
        }

        var request = RazerProximitySensorProtocol.CreateGetProximitySensorConfigurationRequest(
            MiddlewareTransactionId,
            classId,
            sensorId);
        return ProbeMiddlewareAsync(
            definition.ProductId,
            devicePath,
            definition.DeviceWait,
            "mouse.proximitySensor",
            request,
            response =>
            {
                _ = RazerProximitySensorProtocol.ParseConfiguration(response, request);
                return true;
            },
            cancellationToken,
            (response, error) =>
            {
                if (error is not null)
                {
                    WriteDiagnostic(definition.ProductId,
                        RazerFeatureResponseDiagnostics.DescribeCapabilityProbeFailure(
                            definition.ProductId, "mouse.proximitySensor", request, response, error));
                }
            });
    }

    private Task<bool> ProbeSensorRotationAsync(
        RazerHidDeviceDefinition definition,
        string devicePath,
        CancellationToken cancellationToken)
    {
        var request = RazerProximitySensorProtocol.CreateGetSensorRotationRequest(
            MiddlewareTransactionId);
        return ProbeMiddlewareAsync(
            definition.ProductId,
            devicePath,
            definition.DeviceWait,
            "mouse.sensorRotation",
            request,
            response =>
            {
                _ = RazerProximitySensorProtocol.ParseSensorRotation(response, request);
                return true;
            },
            cancellationToken,
            (response, error) =>
            {
                if (error is not null)
                {
                    WriteDiagnostic(definition.ProductId,
                        RazerFeatureResponseDiagnostics.DescribeCapabilityProbeFailure(
                            definition.ProductId, "mouse.sensorRotation", request, response, error));
                }
            });
    }
}
