using System.Globalization;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Core.Sensors;
using OpenSynapse.Windows.Devices;
using Windows.UI;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerKeyboardViewModel
{
    private int _appliedBrightness = 100;
    private int _appliedEffectIndex;
    private bool _hasAppliedEffect;
    private Color _appliedPrimaryColor = Color.FromArgb(255, 0, 255, 0);
    private Color _appliedSecondaryColor = Color.FromArgb(255, 255, 0, 0);

    internal Func<PowerSourceKind>? CurrentPowerSource { get; set; }
    private sealed record KeyboardEditTarget(Func<ProfileDocument?> ResolveProfile, Func<bool> IsAttached, Func<bool> IsCurrent)
    {
        internal ProfileDocument? Profile => ResolveProfile();
    }

    private KeyboardEditTarget CaptureKeyboardEdit()
    {
        var root = _getProfile?.Invoke();
        var name = ProfileNameOverride?.Invoke() ?? root?.ActiveProfileName;
        var definition = name is not null ? root?.Profiles.GetValueOrDefault(name) : null;
        var preset = ActivePreset;
        var power = CurrentPowerSource?.Invoke();
        bool Attached() => root is not null && definition is not null && ReferenceEquals(root, _getProfile?.Invoke()) &&
            ReferenceEquals(definition, root.Profiles.GetValueOrDefault(name!));
        return new(() => Attached() ? DeviceProfileSelection.For(root!, name!) : null, Attached, () => !_shutdown &&
            (root is null ? _getProfile?.Invoke() is null : Attached()) &&
            name == (ProfileNameOverride?.Invoke() ?? root?.ActiveProfileName) &&
            preset == ActivePreset && power == CurrentPowerSource?.Invoke());
    }

    [NotProfileScoped]
    public async Task ApplyPersistedProfileAsync(
        PowerSourceKind powerSource,
        CancellationToken cancellationToken = default)
    {
        if (CurrentKeyboardProfile() is not { } document) return;
        _restoringProfile = true;
        try { await RestoreProfileAsync(document, powerSource, cancellationToken); }
        finally { _restoringProfile = false; }
    }

    [NotProfileScoped]
    internal async Task<(bool Succeeded, string? Error)> ApplyRuleProfileAsync(
        ProfileDocument document,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken)
    {
        if (IsExcludedFrom(document)) return (true, null);
        var errors = new List<string>();
        _restoringProfile = true;
        try { await RestoreProfileAsync(document, powerSource, cancellationToken, errors); }
        finally { _restoringProfile = false; }
        return (errors.Count == 0, errors.Count == 0 ? null : string.Join("; ", errors.Distinct()));
    }

    internal RazerHidDeviceConnection? StudioConnection => StudioKeyboardCatalog.CreateConnection(_connection);
    internal string RuleInstanceId => StudioConnection?.InstanceId ?? _connection.DevicePath;

    internal DeviceDescriptor CreateProfileDescriptor() => new(
        RuleInstanceId,
        _connection.Name,
        0x1532,
        RazerProductAliases.Canonical(_connection.ProductId),
        DeviceAccessState.Available,
        DeviceCapabilityState.PendingValidation,
        0,
        0,
        0,
        "keyboard",
        DeviceCategory.Keyboard);

    private async Task RestoreProfileAsync(
        ProfileDocument document,
        PowerSourceKind powerSource,
        CancellationToken cancellationToken,
        List<string>? errors = null)
    {
        if (IsExcludedFrom(document))
        {
            return;
        }

        var descriptor = CreateProfileDescriptor();
        var resolved = ProfileResolver.ResolveWithDeviceKey(
            document, descriptor, powerSource, ProfileDeviceKey);
        var keyboard = resolved.Keyboard;

        if (_hasLighting)
        {
            await ApplyPersistedChromaAsync(resolved.Chroma, cancellationToken, errors);
        }

        if (keyboard.GamingModeEnabled is bool gameMode && _hasGameMode && gameMode != GameModeEnabled)
        {
            await ApplyGameModeFromProfileAsync(gameMode, cancellationToken, errors).ConfigureAwait(false);
        }
        if (_hasGameMode)
        {
            await ApplyGameModeOptionsFromProfileAsync(keyboard, cancellationToken, errors).ConfigureAwait(false);
        }
        if (keyboard.ModTapEnabled is bool modTap)
        {
            await ApplyPersistedModTapAsync(modTap, cancellationToken, errors)
                .ConfigureAwait(false);
        }

        if (keyboard.PollingRateHertz is int rate && _hasPolling && !IsFactoryPresetActive)
        {
            var index = Array.IndexOf(PollingRates, rate);
            if (index >= 0 && index != SelectedPollingIndex)
            {
                SelectedPollingIndex = index;
                if (await WriteProfileSettingAsync(
                        "keyboard.polling-rate",
                        (service, token) => service.SetPollingRateAsync(rate, token, ActivePreset),
                        cancellationToken,
                        errors))
                {
                    _appliedPollingIndex = index;
                }
                else
                {
                    SelectedPollingIndex = _appliedPollingIndex;
                }
            }
        }

        LoadFullscreenPollingState(keyboard);

        if (keyboard.ButtonMappings is { Count: > 0 } mappings)
        {
            await ApplyPersistedMappingsAsync(mappings, keyboard.MappingOnboardProfileId, cancellationToken, errors);
        }

        if (keyboard.Oled is not null)
        {
            await ApplyPersistedOledAsync(keyboard, cancellationToken);
        }
    }

    [NotProfileScoped]
    private async Task ApplyPersistedChromaAsync(
        ChromaProfileSettings settings,
        CancellationToken cancellationToken,
        List<string>? errors = null)
    {
        if (_hasBrightness &&
            settings.BrightnessPercent is int brightness &&
            _appliedBrightness != brightness &&
            await WriteChromaProfileSettingAsync(
                "chroma.brightness",
                (service, token) => service.SetBrightnessAsync((byte)brightness, token),
                cancellationToken,
                errors))
        {
            _appliedBrightness = brightness;
            Brightness = brightness;
        }

        if (string.IsNullOrWhiteSpace(settings.Effect))
        {
            return;
        }

        if (!Enum.TryParse<RazerChromaEffect>(settings.Effect, ignoreCase: true, out var effect) ||
            !Effects.Contains(effect))
        {
            _diagnostic?.Invoke($"profile chroma.effect: unsupported effect {settings.Effect}");
            return;
        }

        if (!TryBuildColors(effect, settings, out var colors))
        {
            _diagnostic?.Invoke("profile chroma.effect: saved colors are invalid");
            return;
        }

        var index = Array.IndexOf(Effects, effect);
        var appliedColors = EffectColors(
            Effects[_appliedEffectIndex], _appliedPrimaryColor, _appliedSecondaryColor);
        if (_hasAppliedEffect && index == _appliedEffectIndex && appliedColors.SequenceEqual(colors))
        {
            return;
        }

        if (!await WriteChromaProfileSettingAsync(
                "chroma.effect",
                (service, token) => service.SetEffectAsync(effect, colors, token),
                cancellationToken,
                errors))
        {
            return;
        }

        SelectedLightingEffectIndex = index;
        _appliedEffectIndex = index;
        _hasAppliedEffect = true;
        if (TryParseColor(settings.PrimaryColor, out var primary))
        {
            PrimaryColor = primary;
            _appliedPrimaryColor = primary;
        }
        if (TryParseColor(settings.SecondaryColor, out var secondary))
        {
            SecondaryColor = secondary;
            _appliedSecondaryColor = secondary;
        }
    }

    [ProfileSetting("chroma.brightness", DeviceCategory.Keyboard)]
    public async Task ApplyBrightnessAsync(CancellationToken cancellationToken = default)
    {
        var target = CaptureKeyboardEdit();
        var desired = (int)Math.Round(Brightness);
        var previous = _appliedBrightness;
        if (await RunChromaWriteAsync(
                (service, token) => service.SetBrightnessAsync((byte)desired, token),
                cancellationToken,
                device =>
                {
                    device.Chroma ??= new ChromaProfileSettings();
                    device.Chroma.BrightnessPercent = desired;
                },
                (service, token) => service.SetBrightnessAsync((byte)previous, token),
                () => Brightness = previous) && target.IsCurrent())
        {
            _appliedBrightness = desired;
        }
    }

    [ProfileSetting("chroma.effect", DeviceCategory.Keyboard)]
    public async Task ApplyLightingAsync(CancellationToken cancellationToken = default)
    {
        var target = CaptureKeyboardEdit();
        var index = SelectedLightingEffectIndex;
        var effect = Effects[index];
        var primary = PrimaryColor;
        var secondary = SecondaryColor;
        var previousIndex = _appliedEffectIndex;
        var previousPrimary = _appliedPrimaryColor;
        var previousSecondary = _appliedSecondaryColor;

        if (await RunChromaWriteAsync(
                (service, token) => service.SetEffectAsync(
                    effect, EffectColors(effect, primary, secondary), token),
                cancellationToken,
                device =>
                {
                    device.Chroma ??= new ChromaProfileSettings();
                    device.Chroma.Effect = effect.ToString();
                    device.Chroma.PrimaryColor = ToHex(primary);
                    device.Chroma.SecondaryColor = ToHex(secondary);
                },
                (service, token) => service.SetEffectAsync(
                    Effects[previousIndex],
                    EffectColors(Effects[previousIndex], previousPrimary, previousSecondary),
                    token),
                () =>
                {
                    SelectedLightingEffectIndex = previousIndex;
                    PrimaryColor = previousPrimary;
                    SecondaryColor = previousSecondary;
                }) && target.IsCurrent())
        {
            _appliedEffectIndex = index;
            _hasAppliedEffect = true;
            _appliedPrimaryColor = primary;
            _appliedSecondaryColor = secondary;
        }
    }

    private static byte[] EffectColors(
        RazerChromaEffect effect,
        Color primary,
        Color secondary) =>
        effect switch
        {
            RazerChromaEffect.Static => [primary.R, primary.G, primary.B],
            RazerChromaEffect.Breathing =>
                [primary.R, primary.G, primary.B, secondary.R, secondary.G, secondary.B],
            _ => [],
        };

    private static string ToHex(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private async Task<bool> RunChromaWriteAsync(
        Func<RazerChromaStandardService, CancellationToken, Task> write,
        CancellationToken cancellationToken,
        Action<DeviceProfileSettings>? mutateProfile = null,
        Func<RazerChromaStandardService, CancellationToken, Task>? rollbackHardware = null,
        Action? rollbackUi = null)
    {
        if (!BeginOperation()) return false;
        var target = CaptureKeyboardEdit();
        try
        {
            await write(OpenChromaService(), cancellationToken);
            if (mutateProfile is not null)
            {
                var saved = false;
                if ((target.IsAttached() || _getProfile is null) && !IsExcludedFrom(target.Profile))
                {
                    try
                    {
                        saved = await PeripheralProfileStore.SaveAsync(
                            target.Profile,
                            _saveProfile,
                            ProfileDeviceKey,
                            mutateProfile,
                            cancellationToken);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                    }
                    catch (Exception exception)
                    {
                        _diagnostic?.Invoke($"profile chroma: {exception.Message}");
                    }
                }

                if (!saved)
                {
                    if (target.IsCurrent()) rollbackUi?.Invoke();
                    if (target.IsCurrent() && rollbackHardware is not null)
                    {
                        try
                        {
                            await rollbackHardware(OpenChromaService(), CancellationToken.None);
                        }
                        catch
                        {
                            // The save failure is the error the user must see.
                        }
                    }

                    throw new InvalidOperationException(
                        AppStrings.Text("RazerHidSettingProfileSaveFailed"));
                }
            }

            if (target.IsCurrent())
            {
                ErrorText = string.Empty;
                OperationStatusText = AppStrings.Text("BlackSharkSaved");
            }
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            if (target.IsCurrent())
            {
                ErrorText = exception.Message;
                OperationStatusText = string.Empty;
            }
        }
        finally
        {
            IsBusy = false;
        }
        return false;
    }

    private static bool TryBuildColors(
        RazerChromaEffect effect,
        ChromaProfileSettings settings,
        out byte[] colors)
    {
        colors = [];
        if (effect is not (RazerChromaEffect.Static or RazerChromaEffect.Breathing))
        {
            return true;
        }

        if (!TryParseColor(settings.PrimaryColor, out var primary))
        {
            return false;
        }
        if (effect == RazerChromaEffect.Static)
        {
            colors = [primary.R, primary.G, primary.B];
            return true;
        }

        if (!TryParseColor(settings.SecondaryColor, out var secondary))
        {
            return false;
        }

        colors =
            [primary.R, primary.G, primary.B, secondary.R, secondary.G, secondary.B];
        return true;
    }

    private static bool TryParseColor(string? value, out Color color)
    {
        color = default;
        var hex = value?.Trim().TrimStart('#');
        if (hex is not { Length: 6 } ||
            !uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var packed))
        {
            return false;
        }

        color = Color.FromArgb(
            255, (byte)(packed >> 16), (byte)(packed >> 8), (byte)packed);
        return true;
    }

    private async Task<bool> WriteChromaProfileSettingAsync(
        string key,
        Func<RazerChromaStandardService, CancellationToken, Task> write,
        CancellationToken cancellationToken,
        List<string>? errors = null)
    {
        try
        {
            await write(OpenChromaService(), cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var message = $"profile {key}: {exception.Message}";
            _diagnostic?.Invoke(message);
            errors?.Add(message);
            return false;
        }
    }

    [NotProfileScoped]
    private async Task ApplyPersistedMappingsAsync(
        IReadOnlyList<ButtonMappingProfile> mappings,
        int? onboardSlot,
        CancellationToken cancellationToken,
        List<string>? errors = null)
    {
        var service = OpenService();
        byte? slot = null;
        if (HasPresetProfiles)
        {
            if (onboardSlot is not (> 0 and <= byte.MaxValue)) return;
            slot = (byte)onboardSlot.Value;
            if (RazerKeyboardService.IsFactoryPreset(_connection.DisplayProductId, slot.Value) ||
                await service.TryGetActiveOnboardProfileIdAsync(cancellationToken) != slot) return;
        }
        var transport = new RazerKeyboardMappingTransport(service, slot.HasValue ? () => slot : null);
        var fallback = await RazerMappingAssetService.Shared.GetFallbackButtonIdsAsync(
            RazerProductAliases.Canonical(_connection.ProductId),
            RazerMappingDeviceKind.Keyboard,
            cancellationToken).ConfigureAwait(false);
        if (fallback.Length > 0) transport.UseFallbackButtonIds(fallback);
        foreach (var mapping in mappings)
        {
            if (mapping.FunctionId is not { } functionId)
            {
                continue;
            }

            if (!RazerHuntsmanV3ProKeys.TryResolveProfileButtonId(
                    _connection.ProductId,
                    mapping.ButtonId,
                    mapping.Extra,
                    out var buttonId))
            {
                _diagnostic?.Invoke(
                    $"profile keyboard.mapping: saved key {mapping.ButtonId} is not in the firmware key table");
                continue;
            }

            var mode = mapping.Mode ?? 0;
            var key = $"keyboard.mapping.{mode}.{buttonId}";
            try
            {
                var data = mapping.FunctionData?.ToArray() ?? [];
                var current = await transport.GetAssignmentAsync(buttonId, mode, cancellationToken);
                if (current.FunctionId != functionId || !current.Data.SequenceEqual(data))
                {
                    await transport.SetAssignmentAsync(
                        buttonId, mode, functionId, data, cancellationToken);
                }
                if (mapping.AnalogActuationThreshold is { } press && mapping.AnalogReleaseThreshold is { } release)
                    await transport.SetActuationAsync(buttonId, mode, new(press, release), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (IsExpectedException(exception))
            {
                var message = $"profile {key}: {exception.Message}";
                _diagnostic?.Invoke(message);
                errors?.Add(message);
            }
        }
    }

    private async Task<bool> WriteProfileSettingAsync(
        string key,
        Func<RazerKeyboardService, CancellationToken, Task> write,
        CancellationToken cancellationToken,
        List<string>? errors = null)
    {
        try
        {
            await write(OpenService(), cancellationToken);
            return true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (IsExpectedException(exception))
        {
            var message = $"profile {key}: {exception.Message}";
            _diagnostic?.Invoke(message);
            errors?.Add(message);
            return false;
        }
    }

    private async Task<bool> SaveKeyboardSettingAsync(
        KeyboardEditTarget target,
        Action<KeyboardProfileSettings> edit,
        Action? revertUi,
        Func<CancellationToken, Task<bool>>? revertHardware,
        CancellationToken cancellationToken)
    {
        var document = target.Profile;
        if (!target.IsAttached() || document is null || _saveProfile is null || IsExcludedFrom(document))
        {
            return false;
        }

        var saved = false;
        try
        {
            saved = await PeripheralProfileStore.SaveAsync(document, _saveProfile, ProfileDeviceKey,
                device => edit(device.Keyboard), cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
            saved = false;
        }
        if (saved)
        {
            return true;
        }

        if (!target.IsCurrent()) return false;
        revertUi?.Invoke();
        var rollbackFailed = false;
        if (target.IsCurrent() && revertHardware is not null)
        {
            try
            {
                rollbackFailed = !await revertHardware(CancellationToken.None);
            }
            catch
            {
                rollbackFailed = true;
            }
        }
        if (!target.IsCurrent()) return false;
        OperationStatusText = string.Empty;
        ErrorText = AppStrings.Text(rollbackFailed
            ? "RazerHidSettingProfileSaveRollbackFailed"
            : "RazerHidSettingProfileSaveFailed");
        return false;
    }
}
