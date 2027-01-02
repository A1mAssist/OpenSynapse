using Microsoft.UI.Xaml;
using OpenSynapse.App.Runtime;
using OpenSynapse.App.ViewModels;
using OpenSynapse.App.Views;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Lighting;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Storage;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App;

public sealed partial class MainWindow
{
    private StudioPlaybackSession? _studioSession;
    private Task? _studioShutdown;
    private StudioPlaybackSession EnsureStudioSession()
    {
        if (_studioSession is { } existing) return existing;
        var sampler = new StudioInputSampler();
        sampler.SetCaptureRegion(_behaviorSettings.AmbientCaptureRegion);
        _studioInputSampler = sampler;
        return _studioSession = new StudioPlaybackSession(
            _bladeLightingController, () => _viewModel.CurrentDeviceDescriptors, BuildStudioDevices,
            CreateStudioHidRouter(sampler), sampler, CreateStudioArgbRouter(sampler),
            CreateStudioHeadsetRouter(sampler), CreateStudioChromaRouter(sampler),
            _viewModel.RestoreStudioLightingAsync, CreateStudioIotRouter(sampler),
            CreateStudioAsRockRouter(sampler), ReadStudioOnboardProfileAsync, CreateStudioCoolingPadRouter(sampler))
        {
            Log = message => _diagnosticLog.TryWrite("lighting-studio", message),
            BeforeApply = () => _viewModel.CancelRuleLightingTakeoverAsync(),
            IsRuleLightingActive = () => _viewModel.RuleLightingActive,
            IsExternalLightingActive = () => !_viewModel.Refresh.IsDisplayAvailable ||
                _viewModel.Refresh.IsDeviceIoPaused ||
                (!_viewModel.RuleLightingActive && _viewModel.ChromaLightingActive?.Invoke() == true),
        };
    }

    internal Task ShutdownStudioAsync() => _studioShutdown ??= StopStudioSessionAsync();
    private async Task StopStudioSessionAsync()
    {
        _lightingStudioPage?.Shutdown();
        if (_studioSession is { } session) await session.DisposeAsync();
        _studioInputSampler = null;
    }

    private static string? CategoryName(DeviceCategory category) =>
        category == DeviceCategory.Unknown ? null : category.ToString().ToLowerInvariant();

    internal Task SuspendStudioLightingAsync() =>
        _studioSession?.SuspendOutputAsync() ?? Task.CompletedTask;

    private bool _studioOwnedLightingBeforeDeviceIoPause;

    private async Task<bool> OnRazerDeviceIoPauseChangedAsync(bool paused)
    {
        var succeeded = true;
        if (paused)
        {
            _studioOwnedLightingBeforeDeviceIoPause = _studioSession is { } studio &&
                (studio.IsApplied || studio.HasSuspendedOutput);
            if (Application.Current is App app)
            {
                try
                {
                    await app.SetBladeDeviceIoPausedAsync(true).ConfigureAwait(true);
                }
                catch (Exception error) when (RuntimeErrors.IsExpected(error))
                {
                    succeeded = false;
                    _diagnosticLog.TryWrite("audio-mute-sync", $"Idle Fn suspend failed: {error.Message}");
                }
            }
            try
            {
                await SuspendStudioLightingForDisplayAsync().ConfigureAwait(true);
            }
            catch (Exception error) when (RuntimeErrors.IsExpected(error))
            {
                succeeded = false;
                _diagnosticLog.TryWrite("lighting-studio", $"Idle suspend failed: {error.Message}");
            }
            try
            {
                await _viewModel.Accessories.SuspendLightingForSystemPauseAsync().ConfigureAwait(true);
            }
            catch (Exception error) when (RuntimeErrors.IsExpected(error))
            {
                succeeded = false;
                _diagnosticLog.TryWrite("lighting-chroma", $"Idle accessory suspend failed: {error.Message}");
            }
            return succeeded;
        }

        // Restore keyboard input before lighting: a failed or stalled Studio
        // replay must not leave the Fn runtime latched in its paused state.
        if (Application.Current is App resumingApp)
        {
            try
            {
                await resumingApp.SetBladeDeviceIoPausedAsync(false).ConfigureAwait(true);
            }
            catch (Exception error) when (RuntimeErrors.IsExpected(error))
            {
                succeeded = false;
                _diagnosticLog.TryWrite("audio-mute-sync", $"Idle Fn resume failed: {error.Message}");
            }
        }

        var studioClaimed = _studioOwnedLightingBeforeDeviceIoPause;
        _studioOwnedLightingBeforeDeviceIoPause = false;
        var externalOwner = _viewModel.RuleLightingActive ||
            _viewModel.ChromaLightingActive?.Invoke() == true;
        if (!studioClaimed && !externalOwner)
        {
            try
            {
                await _viewModel.Accessories.ResumeLightingForSystemPauseAsync().ConfigureAwait(true);
            }
            catch (Exception error) when (RuntimeErrors.IsExpected(error))
            {
                succeeded = false;
                _diagnosticLog.TryWrite("lighting-chroma", $"Idle accessory resume failed: {error.Message}");
            }
        }
        await ResumeStudioLightingAfterExternalAsync().ConfigureAwait(true);
        return succeeded;
    }

    /// <summary>Replay the applied snapshot without constructing an editor or a page.</summary>
    internal async Task RestoreAppliedStudioLightingAsync()
    {
        if (LightingHardwareControlPolicy.IsDisabled || !StudioPlaybackSession.HasAppliedProject) return;
        try
        {
            var studio = EnsureStudioSession();
            studio.RefreshDevices();
            if (await studio.RestoreAppliedEffectAsync() && studio.IsManualReplayPending)
                await RetryStartupStudioLightingAsync(studio);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception error)
        {
            _diagnosticLog.TryWrite("lighting-studio", $"Startup playback failed: {error.Message}");
        }
    }

    // A ready endpoint may reject its first request without changing its identity.
    // Retry the pending selection on the discovery schedule without restarting live output.
    private async Task RetryStartupStudioLightingAsync(StudioPlaybackSession studio)
    {
        var recovery = new StartupDeviceRecovery(DateTimeOffset.UtcNow);
        while (studio.IsManualReplayPending && recovery.GetDelay(DateTimeOffset.UtcNow) is { } delay)
        {
            await Task.Delay(delay, _lifetime.Token);
            if (!recovery.TryRetry(DateTimeOffset.UtcNow, studio.IsManualReplayPending)) continue;
            await RebindManualStudioLightingAsync(studio, retryOnly: true);
            recovery.CompleteAttempt(DateTimeOffset.UtcNow, studio.IsManualReplayPending);
        }
    }

    private async Task RebindManualStudioLightingAsync(StudioPlaybackSession studio, bool retryOnly = false)
    {
        if (LightingHardwareControlPolicy.IsDisabled || _lifetime.IsCancellationRequested) return;
        try
        {
            var pending = studio.IsManualReplayPending;
            await studio.RebindManualOutputAsync(retryOnly);
            if (pending && studio.IsApplied) _diagnosticLog.TryWrite("lighting-studio", "Playback resumed after device recovery.");
        }
        catch (Exception error) when (RuntimeErrors.IsExpected(error))
        {
            _studioDevicesDirty = true;
            _diagnosticLog.TryWrite("lighting-studio", $"Device refresh failed: {error.Message}");
        }
    }


    private async Task<string?> SetStudioLightingTargetAsync(StudioLightingTarget? target, bool defer)
    {
        string? error = null;
        await _viewModel.RunLightingOnDispatcherAsync(async () =>
        {
            // A disabled profile must intercept the later startup replay as well.
            if (_studioSession is null && target?.PlaysEffect != true &&
                !StudioPlaybackSession.HasAppliedProject) return;
            var studio = EnsureStudioSession();

            // A rule without a Studio snapshot explicitly yields to the selected
            // device profile. A manual profile with no snapshot returns to the
            // Studio project the user had applied before the rule.
            var lighting = target is { IsRule: true, Lighting: null }
                ? new ProfileStudioLighting(false)
                : target?.Lighting;
            if (defer && (lighting?.Enabled == true || lighting is null && studio.HasSuspendedOutput))
            {
                UpdateStudioDeviceSignature();
                studio.RefreshDevices();
            }
            error = await studio.SetProfileLightingAsync(lighting, defer);
        });
        return error;
    }

    private async Task<ProfileStudioLighting?> CaptureProfileStudioLightingAsync(CancellationToken token)
    {
        ProfileStudioLighting? captured = null;
        await _viewModel.RunLightingOnDispatcherAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            var page = LightingStudioPage;
            captured = await page.CaptureProfileStudioLightingAsync(token);
        });
        return captured;
    }

    private Task SuspendStudioLightingForDisplayAsync() =>
        _studioSession?.SuspendForExternalAsync() ?? Task.CompletedTask;

    private Task InvalidateStudioLightingStateAsync() =>
        _studioSession?.InvalidateOutputStateAsync() ?? Task.CompletedTask;

    private async Task RearmStudioLightingAfterWakeAsync()
    {
        if (_studioSession is not { } studio) return;
        try
        {
            if (await studio.RearmOutputAfterWakeAsync())
            {
                _studioDevicesDirty = true;
                _diagnosticLog.TryWrite("lighting-studio", "Output rearmed after peripheral wake.");
            }
        }
        catch (Exception error) when (RuntimeErrors.IsExpected(error))
        {
            _studioDevicesDirty = true;
            _diagnosticLog.TryWrite("lighting-studio", $"Wake rearm failed: {error.Message}");
        }
    }

    private async Task ResumeStudioLightingAfterExternalAsync()
    {
        if (_studioSession is not { } studio) return;
        try
        {
            if (studio.HasSuspendedOutput && UpdateStudioDeviceSignature()) studio.RefreshDevices();
            await studio.ResumeAfterExternalAsync();
        }
        catch (Exception error) when (studio.HasProfileEffect && RuntimeErrors.IsExpected(error))
        {
            _diagnosticLog.TryWrite("lighting-rules", $"profile effect resume failed: {error.Message}");
            _viewModel.Refresh.RequestStudioRebind();
        }
    }

    private IReadOnlyList<StudioDeviceOption> BuildStudioDevices()
    {
        var options = new List<StudioDeviceOption>();
        foreach (var descriptor in _viewModel.CurrentDeviceDescriptors)
        {
            if (StudioBladeDevices.Resolve(descriptor) is not { } profile) continue;
            options.Add(new StudioDeviceOption(
                descriptor.Name,
                descriptor,
                descriptor.Id,
                descriptor.ProductId,
                profile.Rows,
                profile.Columns,
                IsBlade: true,
                BladeFrameMode: profile.Mode,
                Category: "keyboard"));
        }

        foreach (var row in _viewModel.RazerHid.Devices)
        {
            var connection = row.Connection;
            if (connection.Definition.Category == DeviceCategory.Laptop) continue;
            if (connection.Definition.ProductId == StudioArgbDevice.ProductId) continue;

            var staticZone = StudioHidOutputRouter.FindStaticZone(connection);
            var writesFrames = connection.Capabilities.Contains(RazerHidBackendCapability.MatrixFrameWrite);
            // A matrix definition without frame writes has no HID output path, so
            // offering it here would add a row that the router can never target.
            if (connection.Definition.MatrixDimensions is { } dimensions && writesFrames)
            {
                options.Add(new StudioDeviceOption(
                    row.Name,
                    null,
                    connection.InstanceId,
                    connection.Definition.ProductId,
                    dimensions.Rows,
                    dimensions.Columns,
                    Category: CategoryName(connection.Definition.Category))
                {
                    EditionId = RazerProductEditions.ArtworkEdition(connection.Definition.ProductId, connection.EditionId),
                    HasNoPixelOutput = connection.IsReady && !writesFrames,
                    IsOutputAvailable = connection.IsReady,
                });
                continue;
            }

            if (staticZone is not null)
            {
                // Without frame writes, every LED in the zone shows one color; the
                // canvas gets one representative cell instead of a per-key promise.
                options.Add(new StudioDeviceOption(
                    row.Name,
                    null,
                    connection.InstanceId,
                    connection.Definition.ProductId,
                    1,
                    1,
                    IsSingleZone: true,
                    Category: CategoryName(connection.Definition.Category))
                {
                    EditionId = RazerProductEditions.ArtworkEdition(connection.Definition.ProductId, connection.EditionId),
                    IsOutputAvailable = connection.IsReady,
                });
            }
        }

        // Verified frame writers retain their official manifest's sampling matrix.
        foreach (var chroma in _viewModel.Accessories.ChromaDevices)
        {
            var connection = chroma.Connection;
            if (connection.ProductId == StudioArgbDevice.ProductId ||
                connection.Channel == RazerChromaChannel.None) continue;
            var matrix = RazerChromaStandardService.SupportsCustomFrames(connection.ProductId);
            options.Add(new StudioDeviceOption(
                connection.Name,
                null,
                connection.OutputId,
                connection.ProductId,
                matrix ? 7 : 1,
                matrix ? 5 : 1,
                IsSingleZone: !matrix,
                Category: CategoryName(connection.Category)));
        }

        // Keyboards owned by the keyboard page join the canvas through a synthetic
        // matrix definition; their settings page stays unchanged.
        foreach (var keyboard in _viewModel.Accessories.KeyboardDevices)
        {
            var connection = StudioKeyboardCatalog.CreateConnection(keyboard.Connection);
            if (connection?.Definition.MatrixDimensions is not { } keyboardMatrix ||
                options.Any(option => string.Equals(
                    option.EffectiveInstanceId, connection.InstanceId, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            options.Add(new StudioDeviceOption(
                connection.Definition.DisplayName,
                null,
                connection.InstanceId,
                connection.Definition.ProductId,
                keyboardMatrix.Rows,
                keyboardMatrix.Columns,
                Category: "keyboard") { PhysicalDeviceKey = keyboard.Connection.PhysicalDeviceKey });
        }

        if (_viewModel.RazerHid.ArgbConnection is { } argb)
        {
            var info = StudioArgbDevice.Create(
                argb.InstanceId, argb.DisplayName, ArgbStripSettings.Load());
            options.Add(new StudioDeviceOption(
                info.Name,
                null,
                info.InstanceId,
                info.ProductId,
                info.Rows,
                info.Columns,
                IsArgb: true,
                Layout: info.Layout,
                Category: "argb") { IsOutputAvailable = argb.IsReady });
        }

        AddHeadsetStudioDevice(options);
        AddCoolingPadStudioDevice(options);
        foreach (var option in _viewModel.Accessories.RazerIot.GetStudioDeviceOptions())
        {
            options.Add(new StudioDeviceOption(
                option.Name,
                null,
                option.InstanceId,
                option.ProductId,
                option.Rows,
                option.Columns,
                IsArgb: true,
                Layout: option.Layout,
                Category: option.Category)
            {
                IsOutputAvailable = option.IsOutputAvailable,
            });
        }
        options.AddRange(StudioDeviceOption.PackOptions(_viewModel.PackMice.Editors()));
        return options;
    }

    internal async Task RefreshStudioArgbAsync()
    {
        try
        {
            var previous = _viewModel.RazerHid.ArgbConnection?.InstanceId;
            await _viewModel.RazerHid.RefreshArgbDiscoveredAsync(_lifetime.Token);
            if (previous != _viewModel.RazerHid.ArgbConnection?.InstanceId) RequestStudioDeviceRefresh();
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Device enumeration failing must not break opening the studio page.
        }
    }

    private StudioHidOutputRouter? CreateStudioHidRouter(StudioInputSampler sampler)
    {
        if (_viewModel.RazerHid.DeviceService is not { } service) return null;
        var router = new StudioHidOutputRouter(
            service,
            () => _viewModel.RazerHid.CurrentConnections
                .Where(connection =>
                    connection.Definition.Category != DeviceCategory.Laptop &&
                    connection.Definition.ProductId != StudioArgbDevice.ProductId)
                .Concat(_viewModel.Accessories.KeyboardDevices
                    .Select(row => StudioKeyboardCatalog.CreateConnection(row.Connection))
                    .Where(connection => connection is not null)
                    .Select(connection => connection!))
                .ToArray(),
            inputProvider: (rows, columns) => sampler.Sample(rows, columns),
            brightnessProvider: _viewModel.RazerHid.GetSavedLightingBrightness);
        router.BeforeTakeOverAsync = _viewModel.RazerHid.PrepareStudioLightingAsync;
        _viewModel.RazerHid.StopStudioLightingForShutdownAsync = router.StopForShutdownAsync;
        router.UseBaselineAsync = _viewModel.RazerHid.UseStudioBaselineAsync;
        router.IsOutputSuspended = id => _viewModel.Refresh.IsMouseLightingSuspended(id) ||
            _viewModel.Accessories.IsKeyboardWirelessIdle(id);
        _viewModel.RazerHid.BrightnessStudioApplier = async (instanceId, zone, brightness, token) =>
        {
            var studio = _studioSession;
            return studio?.AppliedOutputIncludes(instanceId) == true &&
                await router.ApplyBrightnessAsync(instanceId, zone, brightness, token);
        };
        return router;
    }

    private StudioOnboardDeviceAccess? _studioOnboard;
    private StudioOnboardDeviceAccess StudioOnboard => _studioOnboard ??= new(
        () => _viewModel.RazerHid.DeviceService,
        () => _viewModel.RazerHid.CurrentConnections.ToArray(),
        (instanceId, productId) =>
        {
            var row = _viewModel.Accessories.KeyboardDevices.FirstOrDefault(row =>
                StudioKeyboardCatalog.CreateConnection(row.Connection) is { } connection &&
                connection.Definition.ProductId == productId &&
                StudioLedSelection.SameInstance(connection.InstanceId, instanceId));
            return row is null ? null : new StudioOnboardKeyboard(
                row.Detail.ReadActiveOnboardProfileIdAsync,
                row.Detail.SetActiveOnboardProfileIdAsync,
                row.Detail.ReadOnboardSlotInfoAsync);
        });

    private Task<byte?> ReadStudioOnboardProfileAsync(string id, ushort productId, CancellationToken token) =>
        StudioOnboard.ReadAsync(id, productId, token);
    private Task WriteStudioOnboardProfileAsync(string id, ushort productId, byte slot, CancellationToken token) =>
        StudioOnboard.WriteAsync(id, productId, slot, token);
    private Task<StudioOnboardSlotInfo?> ReadStudioOnboardProfileNamesAsync(string id, ushort productId, CancellationToken token) =>
        StudioOnboard.ReadNamesAsync(id, productId, token);

    private StudioArgbOutputRouter? CreateStudioArgbRouter(StudioInputSampler sampler)
    {
        var service = _viewModel.RazerHid.SpecialLightingService;
        if (service is null) return null;
        return new StudioArgbOutputRouter(
            service,
            () => ArgbStripSettings.Load(),
            (rows, columns) => sampler.Sample(rows, columns));
    }

    private StudioChromaStandardOutputRouter CreateStudioChromaRouter(StudioInputSampler sampler) =>
        new(
            () => _viewModel.Accessories.ChromaDevices
                .Select(row => row.Connection)
                .Where(connection => connection.ProductId != StudioArgbDevice.ProductId)
                .ToArray(),
            (rows, columns) => sampler.Sample(rows, columns))
        {
            IsOutputSuspended = _viewModel.Refresh.IsMouseLightingSuspended,
        };

    private StudioIotOutputRouter CreateStudioIotRouter(StudioInputSampler sampler) =>
        _viewModel.Accessories.RazerIot.CreateStudioIotRouter(
            (rows, columns) => sampler.Sample(rows, columns));

    private StudioASRockOutputRouter? CreateStudioAsRockRouter(StudioInputSampler sampler) =>
        _viewModel.Accessories.RazerIot.CreateStudioAsRockRouter(
            (rows, columns) => sampler.Sample(rows, columns));

    internal void ForwardBladeMappingInput(BladeMappingInputEvent input)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            _studioSession?.HandleMappingInput(input);
            _lightingStudioPage?.HandleMappingInput(input);
        });
    }
}
