using System.Globalization;
using System.Text.Json;
using OpenSynapse.Core.Devices;
using OpenSynapse.Core.Profiles;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.App.ViewModels;

public sealed partial class RazerCoolingPadViewModel
{
    private static string ProfileKey => $"1532:{RazerCoolingPadProtocol.ProductId:X4}";

    /// <summary>
    /// Saves one cooling-pad entry. A failed save restores the whole entry so the
    /// in-memory profile cannot disagree with the hardware rollback.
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

        var profileName = document.ActiveProfileName;
        var created = !document.Devices.TryGetValue(ProfileKey, out var device);
        device ??= new DeviceProfileSettings();
        device.CoolingPad ??= new CoolingPadProfileSettings();
        var previous = JsonSerializer.SerializeToNode(device);
        mutate(device.CoolingPad);
        if (created)
        {
            document.Devices[ProfileKey] = device;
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
            var devices = document.Profiles.GetValueOrDefault(profileName)?.Devices ?? document.Devices;
            if (created)
            {
                devices.Remove(ProfileKey);
                return;
            }

            devices[ProfileKey] =
                previous?.Deserialize<DeviceProfileSettings>() ?? new DeviceProfileSettings();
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

    /// <summary>
    /// Restores the editable rows and host controller from the effective resolved
    /// profile. Repeated replay of the same active curve preserves in-progress edits.
    /// </summary>
    private void ReplayCustomCurveFromProfile(CoolingPadProfileSettings settings)
    {
        if (_disposed || !_isConnected || FanLocked) return;
        if (!TryReadCustomCurveProfile(settings, out var points, out var source, out var error))
        {
            StopHostCurve();
            ClearDeviceTarget();
            SetCurveStatus(AppStrings.FormatText("CoolingPadCurveError", error));
            return;
        }

        if (_performanceMonitor is null)
        {
            StopHostCurve();
            SetCurveStatus(AppStrings.Text("CoolingPadCurveTemperatureUnavailable"));
            return;
        }

        if (_curveActive && _activeCurveSource == source &&
            _activeCustomCurve.Count == points.Count &&
            _activeCustomCurve.SequenceEqual(points))
        {
            return;
        }

        for (var index = 0; index < _customCurvePoints.Count; index++)
        {
            _customCurvePoints[index].Celsius =
                index < points.Count ? points[index].Celsius : 0;
            _customCurvePoints[index].Rpm =
                index < points.Count ? points[index].Rpm : RazerCoolingPadProtocol.MinimumRpm;
        }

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

    private async Task<RazerCoolingPadCoolingMode?> ReadCoolingModeOrDefaultAsync(
        CancellationToken cancellationToken)
    {
        if (_service is null)
        {
            return null;
        }

        try
        {
            return await _service.ReadCoolingModeAsync(cancellationToken);
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            return null;
        }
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
    private async Task RestoreCoolingModeAsync(
        RazerCoolingPadCoolingMode? state,
        CancellationToken cancellationToken)
    {
        ClearDeviceTarget();
        if (_service is null || state is not { } previous || FanLocked)
        {
            return;
        }

        try
        {
            if (previous.ModeId is <= 2 or 6)
            {
                var preset = (RazerCoolingPadFixedMode)previous.ModeId;
                await _service.SetFixedModeAsync(preset, previous.Rpm, cancellationToken);
                await RefreshTargetAfterModeChangeAsync(_service, cancellationToken, preset);
            }
            else if (previous.ModeId is 3 or 4 or 5)
            {
                await _service.SetSmartModeAsync((RazerCoolingPadSmartMode)previous.ModeId, cancellationToken);
                await RefreshTargetAfterModeChangeAsync(_service, cancellationToken);
            }
            else if (previous.Rpm is >= RazerCoolingPadProtocol.MinimumRpm and <= RazerCoolingPadProtocol.MaximumRpm)
            {
                UpdateDeviceTarget(await _service.SetSpeedRpmAsync(previous.Rpm, cancellationToken));
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            // The save failure is what the caller must see; rollback is best effort.
        }
    }
}
