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
    private static string? CategoryName(DeviceCategory category) =>
        category == DeviceCategory.Unknown ? null : category.ToString().ToLowerInvariant();

    internal Task SuspendStudioLightingAsync() =>
        _lightingStudioPage?.SuspendAppliedEffectAsync() ?? Task.CompletedTask;

    private bool _studioOwnedLightingBeforeDeviceIoPause;

    private async Task<bool> OnRazerDeviceIoPauseChangedAsync(bool paused)
    {
        var succeeded = true;
        if (paused)
        {
            _studioOwnedLightingBeforeDeviceIoPause = _lightingStudioPage?.ViewModel is { } studio &&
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

    /// <summary>
    /// Replays the studio project that was live at the last exit. The page is
    /// created hidden; nothing is applied when the user never pressed Apply.
    /// </summary>
    internal async Task RestoreAppliedStudioLightingAsync()
    {
        if (LightingHardwareControlPolicy.IsDisabled || !LightingStudioViewModel.HasAppliedProject)
        {
            return;
        }

        var created = _lightingStudioPage is null;
        try
        {
            var page = EnsureRestoreStudioPage();
            if (UpdateStudioDeviceSignature() && !created) page.ViewModel?.RefreshDevices();
            if (await page.RestoreAppliedEffectAsync())
            {
                if (page.ViewModel is { IsManualReplayPending: true } studio)
                {
                    _diagnosticLog.TryWrite("lighting-studio", $"Startup playback pending: {studio.StatusText}");
                    await RetryStartupStudioLightingAsync(studio);
                }
                return;
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            _diagnosticLog.TryWrite("lighting-studio", $"Startup playback failed: {error.Message}");
        }

        if (created && !IsPageCurrent("studio") && _lightingStudioPage?.ViewModel?.StartupReplaySuperseded != true)
        {
            ReleasePage("studio");
        }
    }

    // A ready endpoint may reject its first request without changing its identity.
    // Retry the pending selection on the discovery schedule without restarting live output.
    private async Task RetryStartupStudioLightingAsync(LightingStudioViewModel studio)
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

    private async Task RebindManualStudioLightingAsync(LightingStudioViewModel studio, bool retryOnly = false)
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

    /// <summary>
    /// Creates the hidden restore page without adding it to the page cache; cache
    /// trimming here would evict the settings page and drop its update prompt.
    /// </summary>
    private LightingStudioPage EnsureRestoreStudioPage()
    {
        if (_lightingStudioPage is { } existing)
        {
            return existing;
        }

        var page = CreateLightingStudioPage();
        _lightingStudioPage = page;
        return page;
    }

    private async Task<string?> SetStudioLightingTargetAsync(StudioLightingTarget? target, bool defer)
    {
        string? error = null;
        await _viewModel.RunLightingOnDispatcherAsync(async () =>
        {
            // A disabled profile must intercept the later startup replay as well.
            if (_lightingStudioPage is null && target?.PlaysEffect != true &&
                !LightingStudioViewModel.HasAppliedProject) return;
            var page = EnsureRestoreStudioPage();
            if (page.ViewModel is not { } studio) return;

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
            var page = EnsureRestoreStudioPage();
            captured = await page.CaptureProfileStudioLightingAsync(token);
        });
        return captured;
    }

    private Task SuspendStudioLightingForDisplayAsync() =>
        _lightingStudioPage?.ViewModel?.SuspendForExternalAsync() ?? Task.CompletedTask;

    private Task InvalidateStudioLightingStateAsync() =>
        _lightingStudioPage?.ViewModel?.InvalidateOutputStateAsync() ?? Task.CompletedTask;

    private async Task RearmStudioLightingAfterWakeAsync()
    {
        if (_lightingStudioPage?.ViewModel is not { } studio) return;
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
        if (_lightingStudioPage?.ViewModel is not { } studio) return;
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

        // Class-0x10 devices (mice, lamps, docks) have no frame channel on either
        // stack; the studio drives them through one representative colour.
        foreach (var chroma in _viewModel.Accessories.ChromaDevices)
        {
            var connection = chroma.Connection;
            if (connection.ProductId == StudioArgbDevice.ProductId ||
                connection.Channel == RazerChromaChannel.None) continue;
            options.Add(new StudioDeviceOption(
                connection.Name,
                null,
                connection.OutputId,
                connection.ProductId,
                1,
                1,
                IsSingleZone: true,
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
            var studio = _lightingStudioPage?.ViewModel;
            return studio?.AppliedOutputIncludes(instanceId) == true &&
                await router.ApplyBrightnessAsync(instanceId, zone, brightness, token);
        };
        return router;
    }

    private async Task<byte?> ReadStudioOnboardProfileAsync(
        string instanceId,
        ushort productId,
        CancellationToken cancellationToken)
    {
        try
        {
            var workspace = _viewModel.RazerHid;
            if (workspace.DeviceService is { } service)
            {
                var hidConnection = workspace.CurrentConnections.FirstOrDefault(item =>
                    StudioLedSelection.SameInstance(item.InstanceId, instanceId));
                if (hidConnection is not null)
                {
                    if (hidConnection.Definition.ProductId != productId ||
                        !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead))
                    {
                        return null;
                    }
                    byte? active = null;
                    await service.RunExclusiveAsync(hidConnection, async token =>
                    {
                        var read = await service.GetActiveOnboardProfileIdAsync(hidConnection, token)
                            .ConfigureAwait(false);
                        active = read > 0 ? read : null;
                    }, cancellationToken).ConfigureAwait(false);
                    return active;
                }
            }

            foreach (var row in _viewModel.Accessories.KeyboardDevices)
            {
                var keyboardConnection = StudioKeyboardCatalog.CreateConnection(row.Connection);
                if (keyboardConnection is null ||
                    !StudioLedSelection.SameInstance(keyboardConnection.InstanceId, instanceId) ||
                    keyboardConnection.Definition.ProductId != productId)
                {
                    continue;
                }
                return await row.Detail.ReadActiveOnboardProfileIdAsync(cancellationToken)
                    .ConfigureAwait(false);
            }
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            return null;
        }
    }

    /// <summary>Selects the physical keyboard slot so Studio and the device stay on the same profile.</summary>
    private async Task WriteStudioOnboardProfileAsync(
        string instanceId,
        ushort productId,
        byte slot,
        CancellationToken cancellationToken)
    {
        if (slot == 0) throw new ArgumentOutOfRangeException(nameof(slot));
        var workspace = _viewModel.RazerHid;
        if (workspace.DeviceService is { } service)
        {
            var hidConnection = workspace.CurrentConnections.FirstOrDefault(item =>
                StudioLedSelection.SameInstance(item.InstanceId, instanceId));
            if (hidConnection is not null)
            {
                if (hidConnection.Definition.ProductId != productId ||
                    !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead) ||
                    !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileWrite))
                {
                    throw new NotSupportedException(
                        "The selected device cannot read and switch its onboard profile.");
                }
                await service.RunExclusiveAsync(hidConnection, async token =>
                {
                    var previous = await service.GetActiveOnboardProfileIdAsync(hidConnection, token)
                        .ConfigureAwait(false);
                    if (previous == 0)
                        throw new InvalidDataException("The current onboard profile is unavailable.");
                    if (previous == slot) return;
                    try
                    {
                        await service.SetActiveOnboardProfileIdAsync(hidConnection, slot, token)
                            .ConfigureAwait(false);
                        var actual = await service.GetActiveOnboardProfileIdAsync(hidConnection, token)
                            .ConfigureAwait(false);
                        if (actual != slot)
                        {
                            throw new InvalidOperationException(
                                $"The device kept onboard profile {actual} instead of {slot}.");
                        }
                    }
                    catch (Exception failure)
                    {
                        try
                        {
                            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                            await service.SetActiveOnboardProfileIdAsync(hidConnection, previous, cleanup.Token)
                                .ConfigureAwait(false);
                            var restored = await service.GetActiveOnboardProfileIdAsync(hidConnection, cleanup.Token)
                                .ConfigureAwait(false);
                            if (restored != previous)
                            {
                                throw new InvalidOperationException(
                                    $"The device kept onboard profile {restored} instead of {previous}.");
                            }
                        }
                        catch (Exception recovery)
                        {
                            throw new IOException(
                                "The onboard profile switch failed and the previous slot could not be restored.",
                                new AggregateException(failure, recovery));
                        }
                        throw;
                    }
                }, cancellationToken).ConfigureAwait(false);
                return;
            }
        }

        foreach (var row in _viewModel.Accessories.KeyboardDevices)
        {
            var keyboardConnection = StudioKeyboardCatalog.CreateConnection(row.Connection);
            if (keyboardConnection is null ||
                !StudioLedSelection.SameInstance(keyboardConnection.InstanceId, instanceId) ||
                keyboardConnection.Definition.ProductId != productId)
            {
                continue;
            }
            await row.Detail.SetActiveOnboardProfileIdAsync(slot, cancellationToken).ConfigureAwait(false);
            return;
        }
        throw new InvalidOperationException("The selected keyboard is no longer connected.");
    }

    /// <summary>
    /// Actual onboard slot ids and stored names for the studio selector. Pointer
    /// keyboards keep a last-used pointer in slot 1, so only their real presets
    /// (2..N) are offered. Slot 1 on other keyboards is the default profile and
    /// has no stored name.
    /// </summary>
    private async Task<StudioOnboardSlotInfo?> ReadStudioOnboardProfileNamesAsync(
        string instanceId,
        ushort productId,
        CancellationToken cancellationToken)
    {
        try
        {
            var workspace = _viewModel.RazerHid;
            if (workspace.DeviceService is { } service)
            {
                var hidConnection = workspace.CurrentConnections.FirstOrDefault(item =>
                    StudioLedSelection.SameInstance(item.InstanceId, instanceId));
                if (hidConnection is not null)
                {
                    if (hidConnection.Definition.ProductId != productId ||
                        !hidConnection.Capabilities.Contains(RazerHidBackendCapability.OnboardProfileRead))
                    {
                        return null;
                    }

                    return await service.RunExclusiveAsync(hidConnection, async token =>
                    {
                        var names = new Dictionary<byte, string>();
                        IReadOnlyList<byte>? ids = null;
                        try
                        {
                            ids = await service.GetOnboardProfileIdsAsync(hidConnection, token).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (token.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                        {
                            // Without 0x81 the fallback range below is the best we have.
                        }

                        var pointerSlots = RazerHidDeviceService.UsesOnboardProfilePointer(productId);
                        var slots = ids is { Count: > 0 }
                            ? (pointerSlots ? ids.Where(id => id >= 2) : ids)
                                .Distinct().OrderBy(id => id).ToArray()
                            : [];
                        if (slots.Length == 0)
                        {
                            var first = pointerSlots ? 2 : 1;
                            slots = Enumerable.Range(first, 6 - first).Select(id => (byte)id).ToArray();
                        }

                        // Try every real slot; pointer keyboards already filtered slot 1,
                        // while non-pointer models may store a user-visible preset name.
                        foreach (var slot in slots)
                        {
                            token.ThrowIfCancellationRequested();
                            try
                            {
                                var name = await service.GetOnboardProfileNameAsync(hidConnection, slot, token)
                                    .ConfigureAwait(false);
                                if (!string.IsNullOrWhiteSpace(name)) names[slot] = name.Trim();
                            }
                            catch (OperationCanceledException) when (token.IsCancellationRequested)
                            {
                                throw;
                            }
                            catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
                            {
                                // Names are optional: keep the generic label for this
                                // slot and still try the rest instead of dropping names.
                            }
                        }

                        return new StudioOnboardSlotInfo(slots, names);
                    }, cancellationToken).ConfigureAwait(false);
                }
            }

            foreach (var row in _viewModel.Accessories.KeyboardDevices)
            {
                var keyboardConnection = StudioKeyboardCatalog.CreateConnection(row.Connection);
                if (keyboardConnection is null ||
                    !StudioLedSelection.SameInstance(keyboardConnection.InstanceId, instanceId) ||
                    keyboardConnection.Definition.ProductId != productId)
                {
                    continue;
                }

                return await row.Detail.ReadOnboardSlotInfoAsync(cancellationToken).ConfigureAwait(false);
            }

            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (RuntimeErrors.IsExpected(exception))
        {
            return null;
        }
    }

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
        _dispatcherQueue.TryEnqueue(() => _lightingStudioPage?.HandleMappingInput(input));
    }
}
