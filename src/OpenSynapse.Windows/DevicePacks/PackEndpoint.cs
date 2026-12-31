using OpenSynapse.Core.DevicePacks;
using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.DevicePacks;

internal interface IPackMouseReader : IDisposable
{
    Task<PackMouseState> ReadAsync(CancellationToken cancellationToken);
}

internal interface IPackTableWriter : IPackMouseReader
{
    Task WriteTableAsync(PackStageTable table, CancellationToken cancellationToken);
}

internal interface IPackStageSelector : IPackMouseReader
{
    Task SelectStageAsync(byte stage, CancellationToken cancellationToken);
}

internal interface IPackPollingWriter : IPackMouseReader
{
    Task WritePollingAsync(int hertz, CancellationToken cancellationToken);
}

internal interface IPackDpiWriter : IPackMouseReader
{
    // True requires a positive device response. A timeout must throw, never return false.
    Task<bool> SetDpiAsync(int x, int y, CancellationToken cancellationToken);
}

internal sealed record PackEndpoint(DeviceDescriptor Device, string EndpointKey, Func<IPackMouseReader> Open)
{
    internal string? ReadConstraint { get; init; }
}
