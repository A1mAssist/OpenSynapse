namespace OpenSynapse.Windows.Devices;

public sealed record RazerRaptorPanelState(
    int DisplayMode,
    int Brightness,
    int Contrast,
    int Overdrive,
    int Gamma,
    int ColorPreset,
    int Red,
    int Green,
    int Blue,
    int? Gamut,
    bool? ThxCinemaEnabled)
{
    internal int RawRed { get; init; } = -1;
    internal int RawGreen { get; init; } = -1;
    internal int RawBlue { get; init; } = -1;
}

public sealed record RazerRaptorPanelPatch(
    int? DisplayMode = null,
    int? Brightness = null,
    int? Contrast = null,
    int? Overdrive = null,
    int? Gamma = null,
    int? ColorPreset = null,
    int? Red = null,
    int? Green = null,
    int? Blue = null,
    int? Gamut = null,
    bool? ThxCinemaEnabled = null);

public sealed record RazerRaptorPanelReadResult(
    bool Available,
    RazerRaptorPanelState? State,
    string? Error);

/// <summary>
/// ScarlettNative panel control for Raptor 27 (0F12) and Raptor 27 165 Hz (0F28).
/// Reads, writes and verifies only fields supported by the exact PID. Hardware
/// changes are restored on failure and when the session is disposed.
/// </summary>
public sealed class RazerRaptorScarlettService : IAsyncDisposable
{
    public const ushort Raptor27ProductId = 0x0F12;
    public const ushort Raptor27HighRefreshProductId = 0x0F28;
    public const int CustomDisplayMode = 5;
    public const int CustomColorPreset = 11;

    private static readonly int[] Raptor27MonitorProductIds = [3858, 5120, 5121, 5122];
    private static readonly int[] Raptor27HighRefreshMonitorProductIds = [3880, 5125, 5126, 5127];
    private static readonly int[] AllowedColorPresets = [5, 12, 4, 8, 1, 11];
    private static readonly TimeSpan ReadbackDelay = TimeSpan.FromMilliseconds(20);
    private static readonly TimeSpan ThxSettleDelay = TimeSpan.FromMilliseconds(100);
    private const int ReadbackAttempts = 3;
    private readonly record struct VideoGainBytes(int Red, int Green, int Blue);

    private readonly ushort _productId;
    private readonly IRazerRaptorScarlettNative? _native;
    private readonly Action<string>? _diagnostic;
    private readonly object _gate = new();
    private readonly HashSet<string> _writtenFields = new(StringComparer.Ordinal);
    private RazerRaptorMonitorInfo? _monitor;
    private RazerRaptorPanelState? _snapshot;
    private RazerRaptorPanelState? _baseline;
    private VideoGainBytes? _baselineGain;
    private bool _disposed;

    public RazerRaptorScarlettService(
        ushort productId,
        Action<string>? diagnostic = null)
        : this(productId, RazerRaptorScarlettNative.Load(diagnostic), diagnostic)
    {
    }

    internal RazerRaptorScarlettService(
        ushort productId,
        IRazerRaptorScarlettNative? native,
        Action<string>? diagnostic = null)
    {
        _productId = productId;
        _native = native;
        _diagnostic = diagnostic;
    }

    public ushort ProductId => _productId;
    public bool IsAvailable => _monitor is not null && _snapshot is not null;
    public string? MonitorSerial => _monitor?.SerialNumber;
    public RazerRaptorPanelState? Current => _snapshot;
    public bool SupportsGamut => _productId == Raptor27HighRefreshProductId;
    public bool SupportsThx => _productId == Raptor27HighRefreshProductId;

    public static bool IsSupported(ushort productId) =>
        productId is Raptor27ProductId or Raptor27HighRefreshProductId;

    public static bool SupportsGamutFor(ushort productId) =>
        productId == Raptor27HighRefreshProductId;

    public static bool SupportsThxFor(ushort productId) =>
        productId == Raptor27HighRefreshProductId;

    public async Task<RazerRaptorPanelReadResult> LoadAsync(
        string? expectedSerial = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsSupported(_productId))
        {
            return new RazerRaptorPanelReadResult(false, null, "This PID is not a Raptor 27 model.");
        }

        if (_native is null || !_native.IsAvailable)
        {
            return new RazerRaptorPanelReadResult(
                false,
                null,
                $"Razer ScarlettNative {RazerRaptorScarlettNative.RequiredVersion} is not installed.");
        }

        if (!await _native.InitializeAsync(cancellationToken).ConfigureAwait(false))
        {
            return new RazerRaptorPanelReadResult(false, null, "ScarlettNative could not be initialized.");
        }

        return await Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(RazerRaptorScarlettService));
                    }

                    if (_monitor is { } existing)
                    {
                        if (TryReadSnapshotCore(
                                existing.SerialNumber,
                                out var existingState,
                                out var existingError,
                                out var existingGain))
                        {
                            _snapshot = existingState;
                            _baseline ??= existingState;
                            _baselineGain ??= existingGain;
                            return new RazerRaptorPanelReadResult(true, existingState, null);
                        }

                        return new RazerRaptorPanelReadResult(false, null, existingError);
                    }

                    var monitors = _native.GetMonitorList();
                    if (!TrySelectMonitor(monitors, _productId, expectedSerial, out var monitor, out var error) ||
                        monitor is null)
                    {
                        return new RazerRaptorPanelReadResult(false, null, error);
                    }

                    if (!TryReadSnapshotCore(
                            monitor.SerialNumber,
                            out var state,
                            out var readError,
                            out var gain) ||
                        state is null)
                    {
                        return new RazerRaptorPanelReadResult(false, null, readError);
                    }

                    _monitor = monitor;
                    _snapshot = state;
                    _baseline = state;
                    _baselineGain = gain;
                    return new RazerRaptorPanelReadResult(true, state, null);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<RazerRaptorPanelReadResult> ReadSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_monitor is not { } monitor)
        {
            return new RazerRaptorPanelReadResult(false, null, "The Raptor panel is not initialized.");
        }

        return await Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (!TryReadSnapshotCore(
                            monitor.SerialNumber,
                            out var state,
                            out var error,
                            out var gain) ||
                        state is null)
                    {
                        return new RazerRaptorPanelReadResult(false, null, error);
                    }

                    _snapshot = state;
                    _baseline ??= state;
                    _baselineGain ??= gain;
                    return new RazerRaptorPanelReadResult(true, state, null);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<RazerRaptorPanelState> ApplyAsync(
        RazerRaptorPanelPatch patch,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(patch);
        ValidatePatch(patch);
        if (_monitor is not { } monitor || _native is not { IsAvailable: true })
        {
            throw new InvalidOperationException("The Raptor native panel is unavailable.");
        }

        return await Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(RazerRaptorScarlettService));
                    }

                    return ApplyCore(monitor, patch, cancellationToken);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores a previously read state for rollback. Unlike a public percent
    /// patch, the MCCS RGB bytes come from the original snapshot so odd hardware
    /// values such as 128 restore as 128 rather than being re-encoded to 127.
    /// </summary>
    public async Task<RazerRaptorPanelState> RestoreStateAsync(
        RazerRaptorPanelPatch patch,
        RazerRaptorPanelState restoreValues,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(patch);
        ArgumentNullException.ThrowIfNull(restoreValues);
        ValidatePatch(patch);
        if ((patch.Red is not null || patch.Green is not null || patch.Blue is not null) &&
            (restoreValues.RawRed is < 0 or > 255 ||
             restoreValues.RawGreen is < 0 or > 255 ||
             restoreValues.RawBlue is < 0 or > 255))
        {
            throw new InvalidDataException("Raptor rollback does not contain the original RGB bytes.");
        }

        if (_monitor is not { } monitor || _native is not { IsAvailable: true })
        {
            throw new InvalidOperationException("The Raptor native panel is unavailable.");
        }

        return await Task.Run(
            () =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(RazerRaptorScarlettService));
                    }

                    return ApplyCore(monitor, patch, cancellationToken, restoreValues);
                }
            },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Restores the values observed when this service first loaded the monitor.
    /// Only fields written by this session are restored.
    /// </summary>
    public async Task RestoreBaselineAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || _monitor is null || _baseline is null || _writtenFields.Count == 0)
        {
            return;
        }

        var baseline = _baseline;
        var monitor = _monitor;
        var restoreGain = _writtenFields.Contains("gain");
        var patch = new RazerRaptorPanelPatch(
            DisplayMode: _writtenFields.Contains("display-mode") ? baseline.DisplayMode : null,
            Brightness: _writtenFields.Contains("brightness") ? baseline.Brightness : null,
            Contrast: _writtenFields.Contains("contrast") ? baseline.Contrast : null,
            Overdrive: _writtenFields.Contains("overdrive") ? baseline.Overdrive : null,
            Gamma: _writtenFields.Contains("gamma") ? baseline.Gamma : null,
            ColorPreset: _writtenFields.Contains("color-preset") ? baseline.ColorPreset : null,
            Gamut: _writtenFields.Contains("gamut") ? baseline.Gamut : null,
            ThxCinemaEnabled: _writtenFields.Contains("thx") ? baseline.ThxCinemaEnabled : null);
        try
        {
            if (patch != new RazerRaptorPanelPatch())
            {
                await ApplyAsync(patch, cancellationToken).ConfigureAwait(false);
            }

            if (restoreGain)
            {
                if (_baselineGain is not { } baselineGain)
                {
                    throw new InvalidOperationException("Raptor baseline video gain is unavailable.");
                }

                bool restored;
                lock (_gate)
                {
                    restored = TryRestoreGainRaw(monitor.SerialNumber, baselineGain);
                }

                if (!restored)
                {
                    throw new InvalidOperationException("Raptor baseline video gain did not verify.");
                }

                _snapshot = baseline;
            }

            _writtenFields.Clear();
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Raptor baseline restore failed: {exception.Message}");
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            if (_native is { IsAvailable: true } && _monitor is not null)
            {
                await RestoreBaselineAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally
        {
            _disposed = true;
            _native?.Dispose();
        }
    }

    internal static bool TrySelectMonitor(
        IReadOnlyList<RazerRaptorMonitorInfo> monitors,
        ushort productId,
        string? expectedSerial,
        out RazerRaptorMonitorInfo? monitor,
        out string? error)
    {
        monitor = null;
        error = null;
        var expectedProducts = productId == Raptor27HighRefreshProductId
            ? Raptor27HighRefreshMonitorProductIds
            : productId == Raptor27ProductId
                ? Raptor27MonitorProductIds
                : [];
        var candidates = monitors
            .Where(item => expectedProducts.Contains(item.ProductId))
            .Where(item => string.IsNullOrWhiteSpace(item.SerialNumber) == false)
            .ToArray();
        if (candidates.Length == 0)
        {
            error = "ScarlettNative did not report a matching Raptor 27 monitor.";
            return false;
        }

        var serial = expectedSerial?.Trim();
        if (!string.IsNullOrWhiteSpace(serial))
        {
            var exact = candidates
                .Where(item => string.Equals(item.SerialNumber.Trim(), serial, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (exact.Length == 1)
            {
                monitor = exact[0];
                return true;
            }

            if (exact.Length > 1)
            {
                var active = exact.Where(item => item.Active).ToArray();
                if (active.Length == 1)
                {
                    monitor = active[0];
                    return true;
                }

                error = "ScarlettNative reported ambiguous entries for the connected monitor serial.";
                return false;
            }

            error = $"ScarlettNative did not report the connected monitor serial '{serial}'.";
            return false;
        }

        var serials = candidates
            .Select(item => item.SerialNumber.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (serials.Length != 1)
        {
            error = "Multiple Raptor 27 monitors were reported without a device serial to disambiguate them.";
            return false;
        }

        if (candidates.Length == 1)
        {
            monitor = candidates[0];
            return true;
        }

        var activeCandidates = candidates.Where(item => item.Active).ToArray();
        if (activeCandidates.Length == 1)
        {
            monitor = activeCandidates[0];
            return true;
        }

        error = "ScarlettNative reported multiple entries for one monitor without a unique active input.";
        return false;
    }

    private RazerRaptorPanelState ApplyCore(
        RazerRaptorMonitorInfo monitor,
        RazerRaptorPanelPatch patch,
        CancellationToken cancellationToken,
        RazerRaptorPanelState? exactGainSource = null)
    {
        if (!TryReadSnapshotCore(
                monitor.SerialNumber,
                out var current,
                out var readError,
                out var currentGain) ||
            current is null)
        {
            throw new InvalidDataException(readError ?? "The current Raptor panel state could not be read.");
        }

        _baselineGain ??= currentGain;
        var original = current;
        var originalGain = currentGain
            ?? throw new InvalidDataException("The current Raptor video gain could not be read.");
        var hardware = current;
        var hardwareGain = originalGain;
        var target = Merge(original, patch);
        ValidateState(target);
        var rollbacks = new List<Action>();
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var serial = monitor.SerialNumber;

        void RefreshHardware()
        {
            if (!TryReadSnapshotCore(
                    serial,
                    out var refreshed,
                    out var refreshError,
                    out var refreshedGain) ||
                refreshed is null ||
                refreshedGain is null)
            {
                throw new InvalidDataException(
                    refreshError ?? "The Raptor panel state could not be re-read after switching modes.");
            }

            hardware = refreshed;
            hardwareGain = refreshedGain.Value;
        }

        void WriteSettingWithRollback(
            RazerRaptorPanelSetting setting,
            int comparisonPrevious,
            int desired,
            string key,
            int rollbackValue)
        {
            if (comparisonPrevious == desired)
            {
                if (rollbackValue != desired)
                {
                    rollbacks.Add(() => TryRestoreSetting(serial, setting, rollbackValue));
                    changed.Add(key);
                }

                return;
            }

            if (!_native!.WriteSetting(setting, desired, serial))
            {
                TryRestoreSetting(serial, setting, rollbackValue);
                throw new InvalidOperationException($"Raptor {setting} write was rejected.");
            }

            if (!WaitForSetting(serial, setting, desired, cancellationToken))
            {
                TryRestoreSetting(serial, setting, rollbackValue);
                throw new InvalidOperationException($"Raptor {setting} readback did not match.");
            }

            rollbacks.Add(() => TryRestoreSetting(serial, setting, rollbackValue));
            changed.Add(key);
        }

        void WriteGainWithRollback(
            VideoGainBytes hardwareBefore,
            RazerRaptorPanelState hardwarePublic,
            RazerRaptorPanelState desired)
        {
            VideoGainBytes wanted;
            if (exactGainSource is not null)
            {
                wanted = new VideoGainBytes(
                    exactGainSource.RawRed,
                    exactGainSource.RawGreen,
                    exactGainSource.RawBlue);
            }
            else
            {
                int WantedChannel(
                    int? patchValue,
                    int desiredPublic,
                    int hardwarePublicValue,
                    int hardwareRaw,
                    int originalRaw)
                {
                    if (patchValue is null)
                    {
                        // A companion setting switch (display mode or color preset)
                        // may reset untouched channels. Restore the exact pre-patch
                        // bytes so unrelated channels remain unchanged.
                        return originalRaw;
                    }

                    return desiredPublic == hardwarePublicValue
                        ? hardwareRaw
                        : EncodeVideoGainPercent(desiredPublic);
                }

                wanted = new VideoGainBytes(
                    WantedChannel(
                        patch.Red,
                        desired.Red,
                        hardwarePublic.Red,
                        hardwareBefore.Red,
                        originalGain.Red),
                    WantedChannel(
                        patch.Green,
                        desired.Green,
                        hardwarePublic.Green,
                        hardwareBefore.Green,
                        originalGain.Green),
                    WantedChannel(
                        patch.Blue,
                        desired.Blue,
                        hardwarePublic.Blue,
                        hardwareBefore.Blue,
                        originalGain.Blue));
            }

            if (hardwareBefore == wanted)
            {
                if (originalGain != hardwareBefore)
                {
                    rollbacks.Add(() => TryRestoreGainRaw(serial, originalGain));
                    changed.Add("gain");
                }

                return;
            }

            if (!_native!.WriteVideoGain(wanted.Red, wanted.Green, wanted.Blue, serial))
            {
                TryRestoreGainRaw(serial, originalGain);
                throw new InvalidOperationException("Raptor video gain write was rejected.");
            }

            if (!WaitForGain(
                    serial,
                    wanted,
                    cancellationToken))
            {
                TryRestoreGainRaw(serial, originalGain);
                throw new InvalidOperationException("Raptor video gain readback did not match.");
            }

            rollbacks.Add(() => TryRestoreGainRaw(serial, originalGain));
            changed.Add("gain");
        }

        try
        {
            if (patch.DisplayMode is not null)
            {
                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.DisplayMode,
                    hardware.DisplayMode,
                    target.DisplayMode,
                    "display-mode",
                    original.DisplayMode);
                if (changed.Contains("display-mode"))
                {
                    // Switching display mode may reset brightness, contrast,
                    // overdrive, gamma and gamut on the monitor. Compare later
                    // writes against the post-switch hardware state.
                    RefreshHardware();
                }
            }

            if (target.DisplayMode == CustomDisplayMode)
            {
                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.Brightness,
                    hardware.Brightness,
                    target.Brightness,
                    "brightness",
                    original.Brightness);

                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.Contrast,
                    hardware.Contrast,
                    target.Contrast,
                    "contrast",
                    original.Contrast);

                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.Overdrive,
                    hardware.Overdrive,
                    target.Overdrive,
                    "overdrive",
                    original.Overdrive);

                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.Gamma,
                    hardware.Gamma,
                    target.Gamma,
                    "gamma",
                    original.Gamma);

                if (SupportsGamut && target.Gamut is { } gamut)
                {
                    WriteSettingWithRollback(
                        RazerRaptorPanelSetting.Gamut,
                        hardware.Gamut ?? original.Gamut ?? 0,
                        gamut,
                        "gamut",
                        original.Gamut ?? gamut);
                }
            }

            if (patch.ColorPreset is not null)
            {
                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.ColorPreset,
                    hardware.ColorPreset,
                    target.ColorPreset,
                    "color-preset",
                    original.ColorPreset);
                if (changed.Contains("color-preset"))
                {
                    // Changing color preset can reset the RGB gain bytes.
                    RefreshHardware();
                }
            }

            if (target.ColorPreset == CustomColorPreset &&
                (exactGainSource is null ||
                 patch.Red is not null ||
                 patch.Green is not null ||
                 patch.Blue is not null))
            {
                WriteGainWithRollback(hardwareGain, hardware, target);
            }

            if (SupportsThx && patch.ThxCinemaEnabled is { } thx)
            {
                var previousMode = hardware.ThxCinemaEnabled == true ? 2 : 0;
                var desiredMode = thx ? 2 : 0;
                WriteSettingWithRollback(
                    RazerRaptorPanelSetting.ThxMode,
                    previousMode,
                    desiredMode,
                    "thx",
                    previousMode);
                if (!thx && target.DisplayMode != CustomDisplayMode)
                {
                    if (cancellationToken.CanBeCanceled)
                    {
                        cancellationToken.WaitHandle.WaitOne(ThxSettleDelay);
                        cancellationToken.ThrowIfCancellationRequested();
                    }
                    else
                    {
                        Thread.Sleep(ThxSettleDelay);
                    }

                    var actualDisplay = _native!.ReadSetting(
                        RazerRaptorPanelSetting.DisplayMode,
                        serial);
                    if (actualDisplay is < 0 or > 5)
                    {
                        throw new InvalidDataException(
                            $"Raptor DisplayMode returned an out-of-range value {actualDisplay} after disabling THX.");
                    }

                    if (actualDisplay != target.DisplayMode)
                    {
                        WriteSettingWithRollback(
                            RazerRaptorPanelSetting.DisplayMode,
                            actualDisplay,
                            target.DisplayMode,
                            "display-mode",
                            actualDisplay);
                    }
                }
            }

            if (!TryReadSnapshotCore(
                    serial,
                    out var finalState,
                    out var finalError,
                    out _) ||
                finalState is null)
            {
                throw new InvalidDataException(finalError ?? "The Raptor panel state could not be verified.");
            }

            foreach (var field in changed)
            {
                _writtenFields.Add(field);
            }

            _snapshot = finalState;
            return finalState;
        }
        catch
        {
            for (var index = rollbacks.Count - 1; index >= 0; index--)
            {
                try
                {
                    rollbacks[index]();
                }
                catch (Exception exception) when (IsExpected(exception))
                {
                    _diagnostic?.Invoke($"Raptor rollback failed: {exception.Message}");
                }
            }

            throw;
        }
    }

    private bool TryReadSnapshotCore(
        string serial,
        out RazerRaptorPanelState? state,
        out string? error,
        out VideoGainBytes? gainBytes)
    {
        state = null;
        error = null;
        gainBytes = null;
        try
        {
            int ReadRequired(RazerRaptorPanelSetting setting, int minimum, int maximum)
            {
                var value = _native!.ReadSetting(setting, serial);
                if (value < minimum || value > maximum)
                {
                    throw new InvalidDataException(
                        $"Raptor {setting} returned an out-of-range value {value}.");
                }

                return value;
            }

            var displayMode = ReadRequired(RazerRaptorPanelSetting.DisplayMode, 0, 5);
            var brightness = ReadRequired(RazerRaptorPanelSetting.Brightness, 0, 100);
            var contrast = ReadRequired(RazerRaptorPanelSetting.Contrast, 0, 100);
            var overdrive = ReadRequired(RazerRaptorPanelSetting.Overdrive, 0, 2);
            var gamma = ReadRequired(RazerRaptorPanelSetting.Gamma, 0, 2);
            var colorPreset = ReadRequired(RazerRaptorPanelSetting.ColorPreset, 0, 255);
            if (!AllowedColorPresets.Contains(colorPreset))
            {
                throw new InvalidDataException(
                    $"Raptor returned an unknown color preset 0x{colorPreset:X2}.");
            }

            var packedGain = _native!.ReadVideoGain(serial);
            if (!RazerRaptorScarlettNative.TryDecodeVideoGain(
                    packedGain,
                    out var rawRed,
                    out var rawGreen,
                    out var rawBlue))
            {
                throw new InvalidDataException(
                    $"Raptor video gain 0x{(uint)packedGain:X8} could not be decoded.");
            }
            var rawGain = new VideoGainBytes(rawRed, rawGreen, rawBlue);
            var red = DecodeVideoGainPercent(rawRed);
            var green = DecodeVideoGainPercent(rawGreen);
            var blue = DecodeVideoGainPercent(rawBlue);

            int? gamut = null;
            bool? thx = null;
            if (SupportsGamut)
            {
                gamut = ReadRequired(RazerRaptorPanelSetting.Gamut, 0, 2);
            }

            if (SupportsThx)
            {
                var rawThx = _native!.ReadSetting(RazerRaptorPanelSetting.ThxMode, serial);
                if (rawThx is not (0 or 2))
                {
                    throw new InvalidDataException(
                        $"Raptor returned an unknown THX cinema mode {rawThx}.");
                }

                thx = rawThx == 2;
            }

            state = new RazerRaptorPanelState(
                displayMode,
                brightness,
                contrast,
                overdrive,
                gamma,
                colorPreset,
                red,
                green,
                blue,
                gamut,
                thx)
            {
                RawRed = rawRed,
                RawGreen = rawGreen,
                RawBlue = rawBlue,
            };
            gainBytes = rawGain;
            return true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            error = exception.Message;
            _diagnostic?.Invoke($"Raptor panel read failed: {exception.Message}");
            return false;
        }
    }

    private bool WaitForSetting(
        string serial,
        RazerRaptorPanelSetting setting,
        int expected,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < ReadbackAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_native!.ReadSetting(setting, serial) == expected)
            {
                return true;
            }

            if (attempt + 1 < ReadbackAttempts)
            {
                Thread.Sleep(ReadbackDelay);
            }
        }

        return false;
    }

    private bool WaitForGain(
        string serial,
        VideoGainBytes gain,
        CancellationToken cancellationToken)
    {
        var expected = RazerRaptorScarlettNative.PackVideoGain(gain.Red, gain.Green, gain.Blue);
        for (var attempt = 0; attempt < ReadbackAttempts; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_native!.ReadVideoGain(serial) == expected)
            {
                return true;
            }

            if (attempt + 1 < ReadbackAttempts)
            {
                Thread.Sleep(ReadbackDelay);
            }
        }

        return false;
    }

    private void TryRestoreSetting(
        string serial,
        RazerRaptorPanelSetting setting,
        int previous)
    {
        try
        {
            if (!_native!.WriteSetting(setting, previous, serial) ||
                !WaitForSetting(serial, setting, previous, CancellationToken.None))
            {
                _diagnostic?.Invoke($"Raptor restore of {setting} did not verify.");
            }
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Raptor restore of {setting} failed: {exception.Message}");
        }
    }

    private bool TryRestoreGainRaw(string serial, VideoGainBytes gain)
    {
        try
        {
            if (!_native!.WriteVideoGain(gain.Red, gain.Green, gain.Blue, serial) ||
                !WaitForGain(serial, gain, CancellationToken.None))
            {
                _diagnostic?.Invoke("Raptor restore of video gain did not verify.");
                return false;
            }

            return true;
        }
        catch (Exception exception) when (IsExpected(exception))
        {
            _diagnostic?.Invoke($"Raptor restore of video gain failed: {exception.Message}");
            return false;
        }
    }

    private void ValidatePatch(RazerRaptorPanelPatch patch)
    {
        ValidateRange(patch.DisplayMode, 0, 5, nameof(patch.DisplayMode));
        ValidateRange(patch.Brightness, 0, 100, nameof(patch.Brightness));
        ValidateRange(patch.Contrast, 0, 100, nameof(patch.Contrast));
        ValidateRange(patch.Overdrive, 0, 2, nameof(patch.Overdrive));
        ValidateRange(patch.Gamma, 0, 2, nameof(patch.Gamma));
        if (patch.ColorPreset is { } preset && !AllowedColorPresets.Contains(preset))
        {
            throw new ArgumentOutOfRangeException(
                nameof(patch.ColorPreset),
                "Raptor color preset is not supported by the hardware.");
        }

        ValidateRange(patch.Red, 0, 100, nameof(patch.Red));
        ValidateRange(patch.Green, 0, 100, nameof(patch.Green));
        ValidateRange(patch.Blue, 0, 100, nameof(patch.Blue));
        ValidateRange(patch.Gamut, 0, 2, nameof(patch.Gamut));
        if (!SupportsGamut && patch.Gamut is not null)
        {
            throw new NotSupportedException("Raptor 27 (0F12) does not support color gamut selection.");
        }

        if (!SupportsThx && patch.ThxCinemaEnabled is not null)
        {
            throw new NotSupportedException("Raptor 27 (0F12) does not support THX Cinema mode.");
        }
    }

    private void ValidateState(RazerRaptorPanelState state)
    {
        ValidateRange(state.DisplayMode, 0, 5, nameof(state.DisplayMode));
        ValidateRange(state.Brightness, 0, 100, nameof(state.Brightness));
        ValidateRange(state.Contrast, 0, 100, nameof(state.Contrast));
        ValidateRange(state.Overdrive, 0, 2, nameof(state.Overdrive));
        ValidateRange(state.Gamma, 0, 2, nameof(state.Gamma));
        if (!AllowedColorPresets.Contains(state.ColorPreset))
        {
            throw new InvalidDataException("Raptor color preset is not supported by the hardware.");
        }

        ValidateRange(state.Red, 0, 100, nameof(state.Red));
        ValidateRange(state.Green, 0, 100, nameof(state.Green));
        ValidateRange(state.Blue, 0, 100, nameof(state.Blue));
        ValidateRange(state.Gamut, 0, 2, nameof(state.Gamut));
    }

    private static RazerRaptorPanelState Merge(
        RazerRaptorPanelState current,
        RazerRaptorPanelPatch patch) => new(
        patch.DisplayMode ?? current.DisplayMode,
        patch.Brightness ?? current.Brightness,
        patch.Contrast ?? current.Contrast,
        patch.Overdrive ?? current.Overdrive,
        patch.Gamma ?? current.Gamma,
        patch.ColorPreset ?? current.ColorPreset,
        patch.Red ?? current.Red,
        patch.Green ?? current.Green,
        patch.Blue ?? current.Blue,
        patch.Gamut ?? current.Gamut,
        patch.ThxCinemaEnabled ?? current.ThxCinemaEnabled);

    // ScarlettNative routes RGB gain to MCCS VCP 0x16/0x18/0x1A, whose values
    // are 0..255. Use exact integer math for Razer's floor(2.55 * percent)
    // mapping so 100% is 255 instead of drifting to 254 in binary floating point.
    internal static int EncodeVideoGainPercent(int percent) =>
        percent is >= 0 and <= 100
            ? (percent * 255) / 100
            : throw new ArgumentOutOfRangeException(nameof(percent));

    internal static int DecodeVideoGainPercent(int value) =>
        value is >= 0 and <= 255
            ? (int)Math.Round(value * 100.0 / 255.0, MidpointRounding.AwayFromZero)
            : throw new ArgumentOutOfRangeException(nameof(value));

    private static void ValidateRange(int? value, int minimum, int maximum, string name)
    {
        if (value is { } actual && (actual < minimum || actual > maximum))
        {
            throw new ArgumentOutOfRangeException(
                name,
                $"Raptor {name} must be between {minimum} and {maximum}.");
        }
    }

    private static bool IsExpected(Exception exception) =>
        exception is IOException or InvalidDataException or InvalidOperationException or
            NotSupportedException or TimeoutException or UnauthorizedAccessException or
            System.ComponentModel.Win32Exception or ArgumentException;
}
