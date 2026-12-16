using System.Runtime.InteropServices;
using System.Text.Json;

namespace OpenSynapse.Windows.Devices;

public enum RazerRaptorPanelSetting
{
    Brightness,
    Contrast,
    DisplayMode,
    ColorPreset,
    Overdrive,
    Gamma,
    Gamut,
    ThxMode,
}

public sealed record RazerRaptorMonitorInfo(
    int ProductId,
    string SerialNumber,
    string DeviceName,
    string DeviceId,
    bool Active);

internal interface IRazerRaptorScarlettNative : IDisposable
{
    bool IsAvailable { get; }
    string? DllPath { get; }
    Task<bool> InitializeAsync(CancellationToken cancellationToken = default);
    IReadOnlyList<RazerRaptorMonitorInfo> GetMonitorList();
    int ReadSetting(RazerRaptorPanelSetting setting, string monitorId);
    bool WriteSetting(RazerRaptorPanelSetting setting, int value, string monitorId);
    int ReadVideoGain(string monitorId);
    bool WriteVideoGain(int red, int green, int blue, string monitorId);
}

/// <summary>
/// Optional bridge to Razer's ScarlettNative monitor component. Only the exact
/// manifest-pinned 1.0.11.0 ABI is accepted. When it is absent or mismatched the
/// provider stays unavailable and Chroma lighting continues independently.
/// </summary>
public sealed class RazerRaptorScarlettNative : IRazerRaptorScarlettNative
{
    public const string RequiredVersion = "1.0.11.0";
    public const string VersionedDllFileName = "ScarlettNative_v1.0.11.0.dll";
    public const string DllFileName = "ScarlettNative.dll";
    internal const int Dp1InputType = 15;
    internal const int Hdmi1InputType = 17;
    internal const int UsbCInputType = 19;

    private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(5);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool BoolDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr StringDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate int GetIntDelegate([MarshalAs(UnmanagedType.LPStr)] string monitorId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate bool SetIntDelegate(
        int value,
        [MarshalAs(UnmanagedType.LPStr)] string monitorId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
    private delegate bool SetVideoGainDelegate(
        int red,
        int green,
        int blue,
        [MarshalAs(UnmanagedType.LPStr)] string monitorId);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMallocDelegate(IntPtr pointer);

    private sealed record Exports(
        BoolDelegate Initialize,
        BoolDelegate DestroyAll,
        StringDelegate GetDllVersion,
        StringDelegate GetMonitorList,
        FreeMallocDelegate FreeMalloc,
        GetIntDelegate GetBrightness,
        SetIntDelegate SetBrightness,
        GetIntDelegate GetContrast,
        SetIntDelegate SetContrast,
        GetIntDelegate GetDisplayMode,
        SetIntDelegate SetDisplayMode,
        GetIntDelegate GetColorPreset,
        SetIntDelegate SetColorPreset,
        GetIntDelegate GetOverdrive,
        SetIntDelegate SetOverdrive,
        GetIntDelegate GetGamma,
        SetIntDelegate SetGamma,
        GetIntDelegate GetVideoGain,
        SetVideoGainDelegate SetVideoGain,
        GetIntDelegate GetGamut,
        SetIntDelegate SetGamut,
        GetIntDelegate GetThxMode,
        SetIntDelegate SetThxMode);

    private readonly IntPtr _handle;
    private readonly Exports? _exports;
    private readonly Action<string>? _diagnostic;
    private readonly object _nativeGate = new();
    private readonly object _initializeGate = new();
    private Task<bool>? _initializeTask;
    private bool _initialized;
    private bool _disposed;

    private RazerRaptorScarlettNative(
        IntPtr handle,
        string? dllPath,
        Exports? exports,
        Action<string>? diagnostic)
    {
        _handle = handle;
        DllPath = dllPath;
        _exports = exports;
        _diagnostic = diagnostic;
    }

    public bool IsAvailable => !_disposed && _handle != IntPtr.Zero && _exports is not null;
    public string? DllPath { get; }

    public static RazerRaptorScarlettNative Load(Action<string>? diagnostic = null) =>
        Load(
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            diagnostic);

    internal static RazerRaptorScarlettNative Load(
        string? appDirectory,
        string? localAppData,
        Action<string>? diagnostic) =>
        LoadFromRoots(BuildSearchRoots(appDirectory, localAppData), diagnostic);

    internal static RazerRaptorScarlettNative LoadFromRoots(
        IEnumerable<string> roots,
        Action<string>? diagnostic)
    {
        foreach (var path in FindCandidatePaths(roots))
        {
            var native = TryLoad(path, diagnostic);
            if (native.IsAvailable)
            {
                return native;
            }
        }

        diagnostic?.Invoke(
            $"Raptor native component {VersionedDllFileName} ({RequiredVersion}) was not found.");
        return new RazerRaptorScarlettNative(IntPtr.Zero, null, null, diagnostic);
    }

    internal static IReadOnlyList<string> BuildCandidatePaths(
        string? appDirectory,
        string? localAppData) =>
        FindCandidatePaths(BuildSearchRoots(appDirectory, localAppData));

    private static IReadOnlyList<string> BuildSearchRoots(
        string? appDirectory,
        string? localAppData)
    {
        var roots = new List<string>();
        if (!string.IsNullOrWhiteSpace(appDirectory))
        {
            roots.Add(appDirectory);
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "Razer", "RazerAppEngine", "User Data", "Apps", "Synapse"));
            roots.Add(Path.Combine(localAppData, "Razer", "Synapse3", "Apps", "Synapse"));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        var commonData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        if (!string.IsNullOrWhiteSpace(programFiles)) roots.Add(Path.Combine(programFiles, "Razer"));
        if (!string.IsNullOrWhiteSpace(programFilesX86)) roots.Add(Path.Combine(programFilesX86, "Razer"));
        if (!string.IsNullOrWhiteSpace(commonData)) roots.Add(Path.Combine(commonData, "Razer"));

        return roots;
    }

    internal static IReadOnlyList<string> FindCandidatePaths(IEnumerable<string> roots)
    {
        var results = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots.Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            foreach (var name in new[] { VersionedDllFileName, DllFileName })
            {
                var direct = Path.Combine(root, name);
                if (File.Exists(direct) && seen.Add(Path.GetFullPath(direct)))
                {
                    results.Add(Path.GetFullPath(direct));
                }
            }
        }

        // Razer installs versioned resources below the Synapse app directory. Search
        // only the Razer-owned roots, newest fixed version name first is not needed
        // because this component pins 1.0.11.0 exactly.
        foreach (var root in roots.Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!Directory.Exists(root))
            {
                continue;
            }

            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    MaxRecursionDepth = 6,
                };
                foreach (var path in Directory.EnumerateFiles(root, VersionedDllFileName, options))
                {
                    var fullPath = Path.GetFullPath(path);
                    if (seen.Add(fullPath))
                    {
                        results.Add(fullPath);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }

        return results;
    }

    public async Task<bool> InitializeAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsAvailable)
        {
            return false;
        }

        if (_initialized)
        {
            return true;
        }

        Task<bool> initializeTask;
        lock (_initializeGate)
        {
            _initializeTask ??= Task.Run(() => _exports!.Initialize());
            initializeTask = _initializeTask;
        }

        try
        {
            var initialized = await initializeTask
                .WaitAsync(InitializeTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (!initialized)
            {
                _diagnostic?.Invoke("Raptor native Initialize failed.");
                return false;
            }

            _initialized = true;
            return true;
        }
        catch (TimeoutException)
        {
            _diagnostic?.Invoke("Raptor native Initialize timed out.");
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Raptor native Initialize failed: {exception.Message}");
            return false;
        }
    }

    public IReadOnlyList<RazerRaptorMonitorInfo> GetMonitorList()
    {
        if (!_initialized || _disposed)
        {
            return [];
        }

        try
        {
            IntPtr pointer;
            lock (_nativeGate)
            {
                pointer = _exports!.GetMonitorList();
            }

            var json = ReadString(pointer);
            if (TryParseMonitorList(json, out var monitors))
            {
                return monitors;
            }

            _diagnostic?.Invoke($"Raptor monitor list was not recognized: {json}");
            return [];
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Raptor GetMonitorList failed: {exception.Message}");
            return [];
        }
    }

    public int ReadSetting(RazerRaptorPanelSetting setting, string monitorId)
    {
        if (!_initialized || _disposed || string.IsNullOrWhiteSpace(monitorId))
        {
            return -1;
        }

        try
        {
            lock (_nativeGate)
            {
                return setting switch
                {
                    RazerRaptorPanelSetting.Brightness => _exports!.GetBrightness(monitorId),
                    RazerRaptorPanelSetting.Contrast => _exports!.GetContrast(monitorId),
                    RazerRaptorPanelSetting.DisplayMode => _exports!.GetDisplayMode(monitorId),
                    RazerRaptorPanelSetting.ColorPreset => _exports!.GetColorPreset(monitorId),
                    RazerRaptorPanelSetting.Overdrive => _exports!.GetOverdrive(monitorId),
                    RazerRaptorPanelSetting.Gamma => _exports!.GetGamma(monitorId),
                    RazerRaptorPanelSetting.Gamut => _exports!.GetGamut(monitorId),
                    RazerRaptorPanelSetting.ThxMode => _exports!.GetThxMode(monitorId),
                    _ => -1,
                };
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Raptor read {setting} failed: {exception.Message}");
            return -1;
        }
    }

    public bool WriteSetting(
        RazerRaptorPanelSetting setting,
        int value,
        string monitorId)
    {
        if (!_initialized || _disposed || string.IsNullOrWhiteSpace(monitorId))
        {
            return false;
        }

        try
        {
            lock (_nativeGate)
            {
                return setting switch
                {
                    RazerRaptorPanelSetting.Brightness => _exports!.SetBrightness(value, monitorId),
                    RazerRaptorPanelSetting.Contrast => _exports!.SetContrast(value, monitorId),
                    RazerRaptorPanelSetting.DisplayMode => _exports!.SetDisplayMode(value, monitorId),
                    RazerRaptorPanelSetting.ColorPreset => _exports!.SetColorPreset(value, monitorId),
                    RazerRaptorPanelSetting.Overdrive => _exports!.SetOverdrive(value, monitorId),
                    RazerRaptorPanelSetting.Gamma => _exports!.SetGamma(value, monitorId),
                    RazerRaptorPanelSetting.Gamut => _exports!.SetGamut(value, monitorId),
                    RazerRaptorPanelSetting.ThxMode => _exports!.SetThxMode(value, monitorId),
                    _ => false,
                };
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Raptor write {setting} failed: {exception.Message}");
            return false;
        }
    }

    public int ReadVideoGain(string monitorId)
    {
        if (!_initialized || _disposed || string.IsNullOrWhiteSpace(monitorId))
        {
            return -1;
        }

        try
        {
            lock (_nativeGate)
            {
                return _exports!.GetVideoGain(monitorId);
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Raptor video-gain read failed: {exception.Message}");
            return -1;
        }
    }

    public bool WriteVideoGain(int red, int green, int blue, string monitorId)
    {
        if (!_initialized || _disposed || string.IsNullOrWhiteSpace(monitorId))
        {
            return false;
        }

        try
        {
            lock (_nativeGate)
            {
                // ScarlettNative_v1.0.11.0 registers are R=0x16, G=0x18, B=0x1A.
                // The exported order is (red, green, blue, monitorId).
                return _exports!.SetVideoGain(red, green, blue, monitorId);
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"Raptor video-gain write failed: {exception.Message}");
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_initialized)
        {
            try
            {
                lock (_nativeGate)
                {
                    _exports!.DestroyAll();
                }
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"Raptor native DestroyAll failed: {exception.Message}");
            }
        }

        if ((_initializeTask is null || _initializeTask.IsCompleted) && _handle != IntPtr.Zero)
        {
            NativeLibrary.Free(_handle);
        }
    }

    internal static bool TryParseMonitorList(
        string? json,
        out IReadOnlyList<RazerRaptorMonitorInfo> monitors)
    {
        monitors = [];
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("MonitorData", out var data) ||
                data.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var result = new List<RazerRaptorMonitorInfo>();
            foreach (var item in data.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetInt32(item, "ProductID", out var productId) ||
                    !TryGetString(item, "DeviceSerialNumber", out var serial) ||
                    string.IsNullOrWhiteSpace(serial))
                {
                    continue;
                }

                TryGetString(item, "DeviceName", out var name);
                TryGetString(item, "DeviceID", out var deviceId);
                var inputType = ResolveInputType(productId);
                var active = inputType is not null &&
                    TryGetInt32(item, "DeviceActiveInputType", out var activeType) &&
                    activeType == inputType.Value;
                result.Add(new RazerRaptorMonitorInfo(
                    productId,
                    serial.Trim(),
                    name ?? string.Empty,
                    deviceId ?? string.Empty,
                    active));
            }

            monitors = result;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static int? ResolveInputType(int monitorProductId) => monitorProductId switch
    {
        5120 or 5125 => Hdmi1InputType,
        5121 or 5126 => Dp1InputType,
        5122 or 5127 => UsbCInputType,
        _ => null,
    };

    internal static bool TryDecodeVideoGain(
        int packed,
        out int red,
        out int green,
        out int blue)
    {
        red = (packed >> 16) & 0xFF;
        green = (packed >> 8) & 0xFF;
        blue = packed & 0xFF;
        return packed >= 0;
    }

    internal static int PackVideoGain(int red, int green, int blue) =>
        (blue & 0xFF) | ((green & 0xFF) << 8) | ((red & 0xFF) << 16);

    private static RazerRaptorScarlettNative TryLoad(
        string path,
        Action<string>? diagnostic)
    {
        if (!File.Exists(path))
        {
            return new RazerRaptorScarlettNative(IntPtr.Zero, path, null, diagnostic);
        }

        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = NativeLibrary.Load(path);
            var free = LoadRequired<FreeMallocDelegate>(handle, "FreeMalloc");
            var version = LoadRequired<StringDelegate>(handle, "GetDLLVersion");
            var versionPointer = version();
            string actual;
            try
            {
                actual = versionPointer == IntPtr.Zero
                    ? string.Empty
                    : Marshal.PtrToStringAnsi(versionPointer) ?? string.Empty;
            }
            finally
            {
                if (versionPointer != IntPtr.Zero)
                {
                    free(versionPointer);
                }
            }

            if (!string.Equals(actual.Trim(), RequiredVersion, StringComparison.Ordinal))
            {
                diagnostic?.Invoke(
                    $"Raptor native version mismatch at {path}: found '{actual}', required {RequiredVersion}.");
                NativeLibrary.Free(handle);
                return new RazerRaptorScarlettNative(IntPtr.Zero, path, null, diagnostic);
            }

            var exports = new Exports(
                LoadRequired<BoolDelegate>(handle, "Initialize"),
                LoadRequired<BoolDelegate>(handle, "DestroyAll"),
                version,
                LoadRequired<StringDelegate>(handle, "GetMonitorList"),
                free,
                LoadRequired<GetIntDelegate>(handle, "GetMonitorBrightness"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorBrightness"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorContrast"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorContrast"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorDisplayMode"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorDisplayMode"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorColorPresetMode"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorColorPresetMode"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorOverdriveMode"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorOverdriveMode"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorGammaMode"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorGammaMode"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorVideoGain"),
                LoadRequired<SetVideoGainDelegate>(handle, "SetMonitorVideoGain"),
                LoadRequired<GetIntDelegate>(handle, "GetColorGamut"),
                LoadRequired<SetIntDelegate>(handle, "SetColorGamut"),
                LoadRequired<GetIntDelegate>(handle, "GetMonitorTHXMode"),
                LoadRequired<SetIntDelegate>(handle, "SetMonitorTHXMode"));
            return new RazerRaptorScarlettNative(handle, path, exports, diagnostic);
        }
        catch (Exception exception) when (IsLoadFailure(exception))
        {
            if (handle != IntPtr.Zero)
            {
                NativeLibrary.Free(handle);
            }

            diagnostic?.Invoke($"Raptor native DLL unavailable ({path}): {exception.Message}");
            return new RazerRaptorScarlettNative(IntPtr.Zero, path, null, diagnostic);
        }
    }

    private string ReadString(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero)
        {
            return string.Empty;
        }

        try
        {
            return Marshal.PtrToStringAnsi(pointer) ?? string.Empty;
        }
        finally
        {
            _exports!.FreeMalloc(pointer);
        }
    }

    private static T LoadRequired<T>(IntPtr handle, string export) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(handle, export, out var address))
        {
            throw new EntryPointNotFoundException(export);
        }

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private static bool TryGetInt32(JsonElement root, string name, out int value)
    {
        value = 0;
        return root.TryGetProperty(name, out var property) && property.TryGetInt32(out value);
    }

    private static bool TryGetString(JsonElement root, string name, out string? value)
    {
        value = null;
        if (!root.TryGetProperty(name, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.String)
        {
            value = property.GetString();
            return true;
        }

        if (property.ValueKind == JsonValueKind.Number && property.TryGetInt64(out var number))
        {
            value = number.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static bool IsLoadFailure(Exception exception) =>
        exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
            MarshalDirectiveException or InvalidOperationException or AccessViolationException;
}
