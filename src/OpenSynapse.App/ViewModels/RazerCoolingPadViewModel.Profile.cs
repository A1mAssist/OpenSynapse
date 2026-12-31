using System.Globalization;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Devices;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private static string ProfileKey => $"1532:{RazerCoolingPadProtocol.ProductId:X4}";

    private object EditContext
    {
        get
        {
            var document = _getProfile?.Invoke();
            return (_service, _lastPowerSource, document, document?.ActiveProfileName,
                document?.Profiles.GetValueOrDefault(document.ActiveProfileName));
        }
    }

    /// <summary>
    /// Roll back only this pad's settings, including after profile normalization.
    /// </summary>
    private async Task<bool> SaveProfileAsync(
        Action<CoolingPadProfileSettings> mutate,
        CancellationToken cancellationToken)
    {
        var document = _getProfile?.Invoke();
        var save = _saveProfile;
        if (document is null || save is null)
        {
            return true;
        }

        var owner = document.Profiles.GetValueOrDefault(document.ActiveProfileName);
        var originalDevices = document.Devices;
        var created = !originalDevices.TryGetValue(ProfileKey, out var device);
        device ??= new DeviceProfileSettings();
        var previous = JsonSerializer.SerializeToNode(device.CoolingPad);
        device.CoolingPad ??= new CoolingPadProfileSettings();
        mutate(device.CoolingPad);
        if (created)
        {
            originalDevices[ProfileKey] = device;
        }

        try
        {
            if (await save(cancellationToken))
            {
                return true;
            }
        }
        catch
        {
            Restore();
            throw;
        }

        Restore();
        return false;

        void Restore()
        {
            // Normalization can replace a profile's dictionary while saving. A
            // removed or re-created profile must never redirect undo to its successor.
            if (created)
            {
                if (ReferenceEquals(originalDevices.GetValueOrDefault(ProfileKey), device)) originalDevices.Remove(ProfileKey);
                if (owner is not null && ReferenceEquals(owner.Devices.GetValueOrDefault(ProfileKey), device)) owner.Devices.Remove(ProfileKey);
                return;
            }

            device.CoolingPad = previous?.Deserialize<CoolingPadProfileSettings>() ?? new();
        }
    }

    private async Task<bool> ApplyFanEditAsync(
        Func<RazerCoolingPadService, RazerCoolingPadService.FanState, Task>? write,
        Action<CoolingPadProfileSettings> mutate,
        CancellationToken cancellationToken,
        int? settledBeforeEdit = null)
    {
        var context = _saveProfile is null ? null : EditContext;
        var service = _service!;
        bool OwnsFan() => IsConnected && _service == service && !FanLocked;
        bool Current() => !_disposed && OwnsFan() && (context is null || Equals(context, EditContext));

        await _curveTask;
        cancellationToken.ThrowIfCancellationRequested();
        if (!Current()) return false;

        RazerCoolingPadService.FanState previous = default;
        if (write is not null)
        {
            previous = await service.ReadFanStateAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (!Current()) return false;
            // The physical button can beat the slider debounce without changing 0D:90.
            if (settledBeforeEdit is { } expected && previous.Target != expected) return false;
        }

        var committed = false;
        var written = false;
        try
        {
            if (write is not null)
            {
                await write(service, previous);
                written = true;
            }

            cancellationToken.ThrowIfCancellationRequested();
            committed = Current() && await SaveProfileAsync(mutate, cancellationToken) && Current();
            if (committed)
            {
                _physicalGearSelected = false;
                _fanProfileName = _getProfile?.Invoke()?.ActiveProfileName;
            }
            return committed;
        }
        catch (Exception error) when (written && IsExpected(error))
        {
            return false;
        }
        finally
        {
            if (written && !committed && OwnsFan())
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var restored = await RestoreCoolingModeAsync(previous.Mode, cleanup.Token, previous.Target ?? _confirmedRpm);
                if (!_disposed && OwnsFan())
                {
                    LoadFixedPresetRpms(service);
                    var message = AppStrings.Text(!restored ? "RazerHidSettingProfileSaveRollbackFailed" :
                        !Current() ? "SettingAutoApplyCancelled" : "RazerHidSettingProfileSaveFailed");
                    SetError(message);
                    if (SelectedFanControlIndex == 1) SetCurveStatus(message);
                }
            }
        }
    }

    private static Dictionary<string, string> CreateLightingParameters(
        int brightness,
        byte flags,
        byte rate,
        IReadOnlyList<byte> colors) => new(StringComparer.Ordinal)
    {
        ["brightness"] = brightness.ToString(CultureInfo.InvariantCulture),
        ["flags"] = flags.ToString(CultureInfo.InvariantCulture),
        ["rate"] = rate.ToString(CultureInfo.InvariantCulture),
        ["colors"] = string.Join(",", colors),
    };

    private static RazerCoolingPadTemperatureSource CurveSource(CoolingPadProfileSettings? settings) =>
        settings?.FanCurve?.TemperatureMode switch
        {
            BladeFanCurveTemperatureMode.Gpu => RazerCoolingPadTemperatureSource.Gpu,
            BladeFanCurveTemperatureMode.Both => RazerCoolingPadTemperatureSource.CpuAndGpu,
            _ => RazerCoolingPadTemperatureSource.Cpu,
        };

    private static BladeFanCurveProfile CreateCurveProfile(int sourceIndex) => new()
    {
        TemperatureMode = sourceIndex switch
        {
            1 => BladeFanCurveTemperatureMode.Gpu,
            2 => BladeFanCurveTemperatureMode.Both,
            _ => BladeFanCurveTemperatureMode.Cpu,
        },
    };

    private static BladeFanCurveProfile CreateCustomCurveProfile(
        int sourceIndex,
        IReadOnlyList<RazerCoolingPadCurve.Point> points) => new()
    {
        TemperatureMode = sourceIndex switch
        {
            1 => BladeFanCurveTemperatureMode.Gpu,
            2 => BladeFanCurveTemperatureMode.Both,
            _ => BladeFanCurveTemperatureMode.Cpu,
        },
        CpuPoints = points
            .Select(point => new BladeFanCurvePoint(point.Celsius, point.Rpm, point.Rpm))
            .ToList(),
        GpuPoints = points
            .Select(point => new BladeFanCurvePoint(point.Celsius, point.Rpm, point.Rpm))
            .ToList(),
    };

    private void ResetCurveDraft()
    {
        CancelFanAutoApply();
        var defaults = RazerCoolingPadCurve.CpuPoints(RazerCoolingPadCurveMode.Balanced);
        var suppress = _suppressFanAutoApply;
        _suppressFanAutoApply = true;
        try
        {
            for (var index = 0; index < _customCurvePoints.Count; index++)
            {
                _customCurvePoints[index].Celsius = index < defaults.Length ? defaults[index].Celsius : 0;
                _customCurvePoints[index].Rpm = index < defaults.Length ? defaults[index].Rpm : RazerCoolingPadProtocol.MinimumRpm;
            }
        }
        finally { _suppressFanAutoApply = suppress; }
    }

    private void ReplayCustomCurveFromProfile(CoolingPadProfileSettings settings, bool resetDraft)
    {
        if (_disposed || !_isConnected || FanLocked) return;
        if (!TryReadCustomCurveProfile(settings, out var points, out var source, out var error))
        {
            StopHostCurve();
            ClearDeviceTarget();
            SelectedCurveModeIndex = 4;
            SelectedFanControlIndex = 1;
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", error));
            return;
        }

        if (_performanceMonitor is null)
        {
            StopHostCurve();
            SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
            return;
        }

        if (!resetDraft && _curveActive && _activeCurveSource == source && _activeCustomCurve.SequenceEqual(points)) return;
        var suppress = _suppressFanAutoApply;
        _suppressFanAutoApply = true;
        try
        {
            for (var index = 0; index < _customCurvePoints.Count; index++)
            {
                _customCurvePoints[index].Celsius =
                    index < points.Count ? points[index].Celsius : 0;
                _customCurvePoints[index].Rpm =
                    index < points.Count ? points[index].Rpm : RazerCoolingPadProtocol.MinimumRpm;
            }
        }
        finally { _suppressFanAutoApply = suppress; }

        SelectedCurveSourceIndex = (int)source;
        SelectedCurveModeIndex = 4;
        ActivateCustomCurve(points, source);
    }

    private static bool TryReadCustomCurveProfile(
        CoolingPadProfileSettings settings,
        out List<RazerCoolingPadCurve.Point> points,
        out RazerCoolingPadTemperatureSource source,
        out string error)
    {
        points = [];
        source = RazerCoolingPadTemperatureSource.Cpu;
        error = string.Empty;
        var curve = settings.FanCurve;
        if (curve is null)
        {
            error = "saved custom curve has no breakpoints";
            return false;
        }

        if (curve.TemperatureMode is not (
            BladeFanCurveTemperatureMode.Cpu or
            BladeFanCurveTemperatureMode.Gpu or
            BladeFanCurveTemperatureMode.Both))
        {
            error = "saved custom curve has an unsupported temperature source";
            return false;
        }

        source = curve.TemperatureMode switch
        {
            BladeFanCurveTemperatureMode.Gpu => RazerCoolingPadTemperatureSource.Gpu,
            BladeFanCurveTemperatureMode.Both => RazerCoolingPadTemperatureSource.CpuAndGpu,
            _ => RazerCoolingPadTemperatureSource.Cpu,
        };
        var rows = source == RazerCoolingPadTemperatureSource.Gpu &&
                   curve.GpuPoints is { Count: > 0 }
            ? curve.GpuPoints
            : curve.CpuPoints;
        if (rows is null || rows.Count is < 2 or > 5)
        {
            error = "saved custom curve needs 2 to 5 breakpoints";
            return false;
        }

        foreach (var row in rows)
        {
            var rpm = source == RazerCoolingPadTemperatureSource.Gpu
                ? row.GpuFanSpeedRpm
                : row.CpuFanSpeedRpm;
            var temperature = row.TemperatureCelsius;
            if (temperature <= 0 || temperature > 120 ||
                rpm < RazerCoolingPadProtocol.MinimumRpm ||
                rpm > RazerCoolingPadProtocol.MaximumRpm ||
                (points.Count > 0 && temperature <= points[^1].Celsius))
            {
                error = "saved custom curve contains invalid or unsorted breakpoints";
                points.Clear();
                return false;
            }

            points.Add(new RazerCoolingPadCurve.Point(temperature, rpm));
        }

        return true;
    }

    private async Task<bool> RestoreLightingAsync(RazerCoolingPadLightingState? state)
    {
        if (_service is null || state is null)
        {
            return false;
        }

        try
        {
            var restored = await _service.SetLightingAsync(
                state.BrightnessPercent,
                state.EffectId,
                state.Flags,
                state.Rate,
                state.Colors.ToArray(),
                CancellationToken.None);
            ApplyLightingState(restored);
            return true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return false;
        }
    }

    /// <summary>Best-effort restore used after a profile save failure.</summary>
    private async Task<bool> RestoreCoolingModeAsync(
        RazerCoolingPadCoolingMode? state,
        CancellationToken cancellationToken,
        int? target = null)
    {
        if (_service is not { } service || FanLocked) return false;
        ResetButtonCycle();
        ClearDeviceTarget();
        try
        {
            var rpm = await service.RestoreFanAsync(state, target, cancellationToken);
            if (_disposed || _service != service || FanLocked) return false;
            UpdateDeviceTarget(rpm);
            if (_curveActive)
            {
                SelectedCurveModeIndex = _activeCustomCurve.Count > 0 ? 4 : (int)_activeCurveMode + 1;
                SelectedCurveSourceIndex = (int)_activeCurveSource;
                SelectedFanControlIndex = 1;
            }
            else if (state is { ModeId: 3 or 4 or 5 } smart)
            {
                SelectedCurveModeIndex = smart.ModeId - 2;
                SelectedFanControlIndex = 1;
            }
            else if (state is { ModeId: <= 2 } preset && preset.Rpm == rpm &&
                RazerCoolingPadProtocol.NormalizeFixedPresetRpm((RazerCoolingPadFixedMode)preset.ModeId, rpm) == rpm)
            {
                ShowFixedMode(preset.ModeId, rpm);
            }
            else if (FixedPresetForReportedTarget(rpm) is { } observed)
            {
                ShowFixedMode((byte)observed, rpm);
            }
            return true;
        }
        catch (Exception exception) when (IsExpected(exception) || exception is OperationCanceledException)
        {
            return false;
        }
    }
}
