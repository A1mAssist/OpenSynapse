using OpenSynapse.Windows.Devices;

namespace OpenSynapse.App.ViewModels;

/// <summary>
/// Keeps software frame-pump view models alive between applies. Native effects are
/// one-shot; only a running frame loop needs an owner that outlives the refresh.
/// </summary>
internal sealed class RazerHidSoftwareLightingOwner : IAsyncDisposable
{
    private readonly Dictionary<string, RazerHidDeviceViewModel> _devices =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<RazerHidDeviceConnection, RazerHidDeviceViewModel> _create;
    private readonly Action<string>? _diagnostic;

    internal RazerHidSoftwareLightingOwner(
        Func<RazerHidDeviceConnection, RazerHidDeviceViewModel> create,
        Action<string>? diagnostic = null)
    {
        _create = create ?? throw new ArgumentNullException(nameof(create));
        _diagnostic = diagnostic;
    }

    internal RazerHidDeviceViewModel? Take(string instanceId) =>
        _devices.Remove(instanceId, out var device) ? device : null;

    internal async Task<bool> RetainIfRunningAsync(
        RazerHidDeviceViewModel device, IReadOnlyList<RazerHidDeviceConnection> connections)
    {
        if (device.Connection.IsDisconnected || !device.HasRunningSoftwareLighting ||
            !connections.Any(connection => connection.IsReady &&
                connection.IsSameEndpoint(device.Connection)))
        {
            return false;
        }

        if (_devices.TryGetValue(device.InstanceId, out var retained) &&
            !ReferenceEquals(retained, device))
        {
            _devices.Remove(device.InstanceId);
            await retained.DisposeAsync().ConfigureAwait(true);
        }

        _devices[device.InstanceId] = device;
        return true;
    }

    internal bool HasRunning(string instanceId) =>
        _devices.TryGetValue(instanceId, out var device) && device.HasRunningSoftwareLighting;

    internal bool HasAnyRunning =>
        _devices.Values.Any(device => device.HasRunningSoftwareLighting);

    internal void RearmSoftwareLighting()
    {
        foreach (var device in _devices.Values)
            device.RearmSoftwareLighting();
    }

    internal async Task<IReadOnlySet<string>> RestoreAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        RazerHidDeviceViewModel? selected,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? instanceIds = null,
        bool requireRestore = false)
    {
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var work = new List<(RazerHidDeviceConnection Connection, RazerHidDeviceViewModel Device)>();
        foreach (var connection in connections)
        {
            if (!connection.IsReady ||
                (instanceIds is not null && !instanceIds.Contains(connection.InstanceId)))
            {
                continue;
            }

            var selectedMatches = selected is { Connection.IsDisconnected: false } current &&
                StringComparer.OrdinalIgnoreCase.Equals(current.InstanceId, connection.InstanceId) &&
                StringComparer.OrdinalIgnoreCase.Equals(current.Connection.DevicePath, connection.DevicePath);
            // A software frame pump owns these LEDs until the user stops it or the
            // device disconnects. Every caller of this method is a background replay
            // (startup, window/display refresh, Chroma or rule hand-back); an explicit
            // apply/stop goes straight to the device view model, so it must not be
            // replaced here by the saved static profile.
            if (selectedMatches && selected!.HasRunningSoftwareLighting)
            {
                continue;
            }
            if (_devices.TryGetValue(connection.InstanceId, out var retained) &&
                StringComparer.OrdinalIgnoreCase.Equals(retained.Connection.DevicePath, connection.DevicePath) &&
                retained.HasRunningSoftwareLighting)
            {
                continue;
            }

            RazerHidDeviceViewModel device;
            if (selectedMatches)
            {
                device = selected!;
                if (_devices.Remove(connection.InstanceId, out var duplicate))
                {
                    await duplicate.DisposeAsync().ConfigureAwait(true);
                }
            }
            else if (_devices.TryGetValue(connection.InstanceId, out var cached) &&
                StringComparer.OrdinalIgnoreCase.Equals(cached.Connection.DevicePath, connection.DevicePath))
            {
                device = cached;
            }
            else
            {
                if (_devices.Remove(connection.InstanceId, out var stale))
                    await stale.DisposeAsync().ConfigureAwait(true);
                device = _create(connection);
            }

            // A failed Chroma write may have raised this flag; the connection is
            // still current, so give the saved profile one chance to land.
            device.ClearRequiresRescan();
            work.Add((connection, device));
        }

        var results = await Task.WhenAll(work.Select(async item =>
        {
            try
            {
                var applied = await (requireRestore
                        ? item.Device.RestoreConfiguredLightingAfterExternalAsync(cancellationToken)
                        : item.Device.ApplyConfiguredLightingAsync(cancellationToken)).ConfigureAwait(true);
                return (Item: item, Applied: applied, Error: (Exception?)null);
            }
            catch (Exception exception)
            {
                return (Item: item, Applied: false, Error: exception);
            }
        })).ConfigureAwait(true);

        Exception? restoreError = null;
        foreach (var result in results)
        {
            restoreError ??= result.Error;
            if (result.Error is null && !result.Applied)
            {
                failed.Add(result.Item.Connection.InstanceId);
            }

            var device = result.Item.Device;
            if (!ReferenceEquals(device, selected))
            {
                if (device.HasRunningSoftwareLighting)
                    _devices[result.Item.Connection.InstanceId] = device;
                else
                {
                    _devices.Remove(result.Item.Connection.InstanceId);
                    await device.DisposeAsync().ConfigureAwait(true);
                }
            }
        }

        if (restoreError is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(restoreError).Throw();
        }

        await PruneAsync(connections, cancellationToken, instanceIds).ConfigureAwait(false);
        return failed;
    }

    internal async Task PruneAsync(
        IReadOnlyList<RazerHidDeviceConnection> connections,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? instanceIds = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var livePaths = connections
            .Where(connection => connection.IsReady)
            .ToDictionary(connection => connection.InstanceId, connection => connection.DevicePath,
                StringComparer.OrdinalIgnoreCase);
        foreach (var (instanceId, device) in _devices.ToArray())
        {
            if (instanceIds is not null && !instanceIds.Contains(instanceId)) continue;
            if (!device.Connection.IsDisconnected && livePaths.TryGetValue(instanceId, out var devicePath) &&
                StringComparer.OrdinalIgnoreCase.Equals(devicePath, device.Connection.DevicePath))
            {
                continue;
            }

            _devices.Remove(instanceId);
            await device.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Stops every frame pump without disposing its view model. Shutdown needs the
    /// last frame to stop before the firmware Off write can take effect.
    /// </summary>
    internal async Task StopAllAsync(
        CancellationToken cancellationToken,
        bool restore = true,
        IReadOnlySet<string>? instanceIds = null)
    {
        Exception? firstFailure = null;
        foreach (var device in _devices.Values.ToArray())
        {
            if (instanceIds is not null && !instanceIds.Contains(device.InstanceId)) continue;
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await device.StopLightingRuntimeAsync(cancellationToken, restore).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                firstFailure ??= exception;
                _diagnostic?.Invoke($"{device.InstanceId}: stop failed: {exception.Message}");
            }
        }
        if (firstFailure is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(firstFailure).Throw();
        }
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var device in _devices.Values)
        {
            await device.DisposeAsync().ConfigureAwait(false);
        }
        _devices.Clear();
    }
}
