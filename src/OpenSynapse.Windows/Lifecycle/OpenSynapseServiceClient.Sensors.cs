using OpenSynapse.Core.Sensors;

namespace OpenSynapse.Windows.Lifecycle;

public static partial class OpenSynapseServiceClient
{
    /// <summary>
    /// Asks the machine-wide service for the CPU package temperature. Only an elevated
    /// process can open PawnIO, so the app cannot read it locally. Null means the
    /// service is unavailable or could not read the sensor; the caller keeps its own value.
    /// </summary>
    public static async Task<double?> TryReadCpuTemperatureAsync(
        CancellationToken cancellationToken = default) =>
        (await TryReadCpuSensorsAsync(false, cancellationToken).ConfigureAwait(false))?.PackageCelsius;

    internal static async Task<CpuSensorData?> TryReadCpuSensorsAsync(
        bool includeSensors, CancellationToken cancellationToken)
    {
        var request = new OpenSynapseServiceRequest(
            OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.ReadCpuTemperatureOperation,
            Enabled: null, IncludeCpuSensors: includeSensors);

        var response = await SendForResponseAsync(
                request, cancellationToken, TimeSpan.FromSeconds(2))
            .ConfigureAwait(false);
        if (response?.Handled != true) return null;
        // Older services still return the original scalar, including for a detailed request.
        var sensors = response.CpuSensors ?? new CpuSensorData();
        sensors.PackageCelsius = response.CpuTemperatureCelsius;
        return sensors;
    }
}
