using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using OpenSynapse.Windows.Lighting;
using OpenSynapse.Windows.Protocols;

namespace OpenSynapse.Windows.Devices;

internal interface IRazerMixer053ENative : IDisposable
{
    bool IsAvailable { get; }
    Task<bool> InitializeAsync(CancellationToken cancellationToken = default);
    IReadOnlyList<RazerMixer053ENativeDevice> EnumerateDevices(int dataFlow);
    RazerMixer053ENativePeak? ReadPeak(RazerMixer053ENativeDevice device);
    bool? ReadRoute(int input, int output);
    bool SetRoute(int input, int output, bool enabled);
    bool? ReadMicEqEnabled();
    int? ReadMicEqBand(int bandIndex);
}

/// <summary>
/// Optional bridge to Razer's 053E mixer DLL. The DLL is not redistributed; when
/// it is absent the provider is unavailable and route/EQ writes stay disabled.
/// The routing and microphone-EQ calls mirror the bundle's PropertyControl
/// encodings exactly; the returned JSON is validated byte for byte.
/// </summary>
public sealed class RazerMixer053ENative : IRazerMixer053ENative
{
    public const string DllFileName = "RzNative_053E.dll";

    private const int PeakBufferLength = 8;
    private const int MaxDevices = 64;
    private static readonly TimeSpan InitializeTimeout = TimeSpan.FromSeconds(5);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate bool BoolDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetDeviceCountDelegate(int dataFlow);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetDeviceByIdDelegate(int dataFlow, int index);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr PropertyControlDelegate(
        int id,
        int jackType,
        int dataFlow,
        int deviceState,
        [MarshalAs(UnmanagedType.LPStr)] string propertyName,
        IntPtr value,
        int valueLength,
        IntPtr extra,
        int extraLength,
        int isSet);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMallocDelegate(IntPtr pointer);

    private sealed record Exports(
        BoolDelegate Initialize,
        BoolDelegate Terminate,
        GetDeviceCountDelegate GetDeviceCount,
        GetDeviceByIdDelegate GetDeviceById,
        PropertyControlDelegate PropertyControl,
        FreeMallocDelegate FreeMalloc);

    private readonly IntPtr _handle;
    private readonly Exports? _exports;
    private readonly Action<string>? _diagnostic;
    private readonly object _nativeGate = new();
    private readonly object _initializeGate = new();
    private Task<bool>? _initializeTask;
    private Exception? _initializeError;
    private bool _initialized;
    private bool _disposed;

    private RazerMixer053ENative(IntPtr handle, string? dllPath, Exports? exports, Action<string>? diagnostic)
    {
        _handle = handle;
        DllPath = dllPath;
        _exports = exports;
        _diagnostic = diagnostic;
    }

    public bool IsAvailable => !_disposed && _handle != IntPtr.Zero && _exports is not null;

    public string? DllPath { get; }

    public static RazerMixer053ENative Load(Action<string>? diagnostic = null) =>
        Load(
            AppContext.BaseDirectory,
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            diagnostic);

    internal static RazerMixer053ENative Load(
        string? appDirectory,
        string? localAppData,
        Action<string>? diagnostic)
    {
        var path = FindDll(appDirectory, localAppData);
        if (path is null)
        {
            diagnostic?.Invoke("053E native DLL not found; using HID subset.");
            return new RazerMixer053ENative(IntPtr.Zero, null, null, diagnostic);
        }

        IntPtr handle = IntPtr.Zero;
        try
        {
            handle = NativeLibrary.Load(path);
            var exports = new Exports(
                LoadRequired<BoolDelegate>(handle, "Initialize"),
                LoadRequired<BoolDelegate>(handle, "Terminate"),
                LoadRequired<GetDeviceCountDelegate>(handle, "MixerSDKLib_GetDeviceCount"),
                LoadRequired<GetDeviceByIdDelegate>(handle, "MixerSDKLib_GetDeviceById"),
                LoadRequired<PropertyControlDelegate>(handle, "MixerSDKLib_PropertyControl"),
                LoadRequired<FreeMallocDelegate>(handle, "FreeMalloc"));
            return new RazerMixer053ENative(handle, path, exports, diagnostic);
        }
        catch (Exception exception) when (IsLoadFailure(exception))
        {
            if (handle != IntPtr.Zero)
            {
                NativeLibrary.Free(handle);
            }

            diagnostic?.Invoke($"053E native DLL unavailable ({path}): {exception.Message}");
            return new RazerMixer053ENative(IntPtr.Zero, path, null, diagnostic);
        }
    }

    /// <summary>
    /// Initializes the native mixer on a worker thread. The caller waits at most
    /// five seconds; a timeout leaves the provider unavailable and the HID path
    /// untouched.
    /// </summary>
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
            _initializeTask ??= Task.Run(InitializeCore);
            initializeTask = _initializeTask;
        }

        try
        {
            var initialized = await initializeTask
                .WaitAsync(InitializeTimeout, cancellationToken)
                .ConfigureAwait(false);
            if (!initialized)
            {
                _diagnostic?.Invoke(
                    $"053E native Initialize failed: {_initializeError?.Message ?? "unknown error"}");
                return false;
            }

            _initialized = true;
            return true;
        }
        catch (TimeoutException)
        {
            _diagnostic?.Invoke("053E native Initialize timed out; using HID subset.");
            return false;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native Initialize failed: {exception.Message}");
            return false;
        }
    }

    public IReadOnlyList<RazerMixer053ENativeDevice> EnumerateDevices(int dataFlow)
    {
        if (!_initialized || _disposed || dataFlow is < 0 or > 1)
        {
            return [];
        }

        int count;
        try
        {
            lock (_nativeGate)
            {
                count = _exports!.GetDeviceCount(dataFlow);
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native GetDeviceCount failed: {exception.Message}");
            return [];
        }

        if (count <= 0)
        {
            return [];
        }

        var devices = new List<RazerMixer053ENativeDevice>(Math.Min(count, MaxDevices));
        for (var index = 0; index < Math.Min(count, MaxDevices); index++)
        {
            string json;
            try
            {
                IntPtr pointer;
                lock (_nativeGate)
                {
                    pointer = _exports!.GetDeviceById(dataFlow, index);
                }

                json = ReadString(pointer);
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"053E native GetDeviceById({dataFlow}, {index}) failed: {exception.Message}");
                continue;
            }

            if (TryParseDevice(json, out var device))
            {
                devices.Add(device);
            }
            else
            {
                _diagnostic?.Invoke($"053E native device JSON was not recognized: {json}");
            }
        }

        return devices;
    }

    /// <summary>
    /// Reads one peak value through RazerT2GetPeakValue. This is a read-only
    /// property call; the returned bytes are two little-endian floats.
    /// </summary>
    public RazerMixer053ENativePeak? ReadPeak(RazerMixer053ENativeDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (!_initialized || _disposed)
        {
            return null;
        }

        var value = Marshal.AllocHGlobal(PeakBufferLength);
        var extra = Marshal.AllocHGlobal(PeakBufferLength);
        try
        {
            Marshal.WriteInt64(value, 0);
            Marshal.WriteInt64(extra, 0);

            IntPtr pointer;
            lock (_nativeGate)
            {
                pointer = _exports!.PropertyControl(
                    device.Id,
                    device.JackType,
                    device.DataFlow,
                    device.DeviceState,
                    "RazerT2GetPeakValue",
                    value,
                    PeakBufferLength,
                    extra,
                    PeakBufferLength,
                    0);
            }

            var json = ReadString(pointer);
            if (TryParsePeakJson(json, out var peak))
            {
                return peak;
            }

            _diagnostic?.Invoke($"053E native peak response was not recognized: {json}");
            return null;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native peak read failed: {exception.Message}");
            return null;
        }
        finally
        {
            Marshal.FreeHGlobal(value);
            Marshal.FreeHGlobal(extra);
        }
    }

    public bool? ReadRoute(int input, int output)
    {
        ValidateRoute(input, output);
        if (!_initialized || _disposed)
        {
            return null;
        }

        try
        {
            var pointer = CallProperty(
                "RazerT2MixerSettingControl",
                BuildInt32Value(0),
                BuildInt32Pair(input, output),
                extraLength: 8,
                isSet: 0);
            var json = ReadString(pointer);
            if (TryDecodeRouteJson(json, out var enabled))
            {
                return enabled;
            }

            _diagnostic?.Invoke(
                $"053E native route read ({input}->{output}) response was not recognized: {json}");
            return null;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native route read ({input}->{output}) failed: {exception.Message}");
            return null;
        }
    }

    public bool SetRoute(int input, int output, bool enabled)
    {
        ValidateRoute(input, output);
        if (!_initialized || _disposed)
        {
            return false;
        }

        try
        {
            var pointer = CallProperty(
                "RazerT2MixerSettingControl",
                BuildInt32Value(enabled ? 1 : 0),
                BuildInt32Pair(input, output),
                extraLength: 8,
                isSet: 1);
            var json = ReadString(pointer);
            if (IsPropertySuccessJson(json))
            {
                return true;
            }

            _diagnostic?.Invoke(
                $"053E native route write ({input}->{output}={enabled}) was rejected: {json}");
            return false;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native route write ({input}->{output}) failed: {exception.Message}");
            return false;
        }
    }

    public bool? ReadMicEqEnabled()
    {
        if (!_initialized || _disposed)
        {
            return null;
        }

        try
        {
            var pointer = CallProperty(
                "RazerT2DSPEQEnable",
                new byte[8],
                new byte[8],
                extraLength: -1,
                isSet: 0);
            var json = ReadString(pointer);
            if (TryDecodeMicEqEnabledJson(json, out var enabled))
            {
                return enabled;
            }

            _diagnostic?.Invoke($"053E native microphone EQ enable response was not recognized: {json}");
            return null;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native microphone EQ enable read failed: {exception.Message}");
            return null;
        }
    }

    public int? ReadMicEqBand(int bandIndex)
    {
        if (bandIndex is < 0 or >= RazerMixer053EProtocol.MicEqBandCount)
        {
            throw new ArgumentOutOfRangeException(nameof(bandIndex), "053E microphone EQ band must be 0..9.");
        }

        if (!_initialized || _disposed)
        {
            return null;
        }

        try
        {
            var pointer = CallProperty(
                "RazerT2DSPEQBandControl",
                new byte[8],
                BuildInt32Pair(bandIndex, 0),
                extraLength: 8,
                isSet: 0);
            var json = ReadString(pointer);
            if (TryDecodeMicEqBandJson(json, out var level))
            {
                return level;
            }

            _diagnostic?.Invoke(
                $"053E native microphone EQ band {bandIndex} response was not recognized: {json}");
            return null;
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"053E native microphone EQ band {bandIndex} read failed: {exception.Message}");
            return null;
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
                _exports!.Terminate();
            }
            catch (Exception exception)
            {
                _diagnostic?.Invoke($"053E native Terminate failed: {exception.Message}");
            }
        }

        // shortcut: an Initialize that exceeded the five-second wait may still be
        // running inside the DLL; freeing it there would be unsafe.
        if ((_initializeTask is null || _initializeTask.IsCompleted) && _handle != IntPtr.Zero)
        {
            NativeLibrary.Free(_handle);
        }
    }

    internal static IReadOnlyList<string> BuildCandidatePaths(string? appDirectory, string? localAppData) =>
        BuildSearchRoots(appDirectory, localAppData)
            .Select(root => Path.Combine(root, DllFileName))
            .ToArray();

    internal static string? FindDll(string? appDirectory, string? localAppData) =>
        RazerNativeFileSearch.FindDll(DllFileName, BuildSearchRoots(appDirectory, localAppData));

    private static IReadOnlyList<string> BuildSearchRoots(string? appDirectory, string? localAppData)
    {
        var roots = new List<string>(8);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(localAppData, "Razer", "Synapse3", "Apps", "Synapse"));
        }

        if (!string.IsNullOrWhiteSpace(appDirectory))
        {
            roots.Add(appDirectory);
        }

        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            roots.Add(Path.Combine(
                localAppData,
                "Razer",
                "RazerAppEngine",
                "User Data",
                "Apps",
                "Synapse"));
            // MW resource manifests keep the version suffix and may save the
            // RzNative_1342 resource under Apps\Common by PID or decimal path.
            roots.Add(Path.Combine(localAppData, "Razer", "Synapse3", "Apps", "Common", "053E"));
            roots.Add(Path.Combine(localAppData, "Razer", "Synapse3", "Apps", "Common", "1342"));
            roots.Add(Path.Combine(
                localAppData,
                "Razer",
                "RazerAppEngine",
                "User Data",
                "Apps",
                "Common",
                "053E"));
            roots.Add(Path.Combine(
                localAppData,
                "Razer",
                "RazerAppEngine",
                "User Data",
                "Apps",
                "Common",
                "1342"));
        }

        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static bool TryParseDevice(
        string? json,
        out RazerMixer053ENativeDevice device)
    {
        device = default!;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (!TryGetInt32(root, "ID", out var id) ||
                !TryGetInt32(root, "JackType", out var jackType) ||
                !TryGetInt32(root, "DataFlow", out var dataFlow) ||
                !TryGetInt32(root, "DeviceState", out var deviceState))
            {
                return false;
            }

            device = new RazerMixer053ENativeDevice(id, jackType, dataFlow, deviceState, json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryParsePeakJson(string? json, out RazerMixer053ENativePeak peak)
    {
        peak = default;
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("data", out var data) ||
                data.ValueKind != JsonValueKind.Array ||
                data.GetArrayLength() < PeakBufferLength)
            {
                return false;
            }

            var bytes = new byte[data.GetArrayLength()];
            var index = 0;
            foreach (var item in data.EnumerateArray())
            {
                if (!item.TryGetInt32(out var value) || value is < 0 or > 255)
                {
                    return false;
                }

                bytes[index++] = (byte)value;
            }

            return TryConvertPeak(bytes, out peak);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    internal static bool TryConvertPeak(
        ReadOnlySpan<byte> data,
        out RazerMixer053ENativePeak peak)
    {
        peak = default;
        if (data.Length < PeakBufferLength)
        {
            return false;
        }

        var left = BinaryPrimitives.ReadSingleLittleEndian(data[..4]);
        var right = BinaryPrimitives.ReadSingleLittleEndian(data[4..8]);
        if (!float.IsFinite(left) || !float.IsFinite(right))
        {
            return false;
        }

        peak = new RazerMixer053ENativePeak(left, right);
        return true;
    }

    internal static byte[] BuildInt32Value(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    internal static byte[] BuildInt32Pair(int first, int second)
    {
        var bytes = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(0, 4), first);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4, 4), second);
        return bytes;
    }

    internal static bool TryDecodeRouteJson(string? json, out bool enabled)
    {
        enabled = false;
        if (!TryDecodePropertyData(json, out var data) ||
            !TryParseLeadingAsciiInt(data, out var value))
        {
            return false;
        }

        enabled = value > 0;
        return true;
    }

    internal static bool TryDecodeMicEqEnabledJson(string? json, out bool enabled)
    {
        enabled = false;
        if (!TryDecodePropertyData(json, out var data) ||
            !TryParseLeadingAsciiInt(data, out var value))
        {
            return false;
        }

        enabled = value > 0;
        return true;
    }

    internal static bool TryDecodeMicEqBandJson(string? json, out int level)
    {
        level = 0;
        if (!TryDecodePropertyData(json, out var data) || data.Length < 8)
        {
            return false;
        }

        // The bundle reads a signed 32-bit value from data offset 5 (1-based),
        // which is index 4 in the zero-based JSON byte array.
        var decoded = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4, 4));
        if (decoded is < RazerMixer053EProtocol.MicEqMinLevel or
            > RazerMixer053EProtocol.MicEqMaxLevel)
        {
            return false;
        }

        level = decoded;
        return true;
    }

    private IntPtr CallProperty(
        string propertyName,
        byte[] valueBytes,
        byte[] extraBytes,
        int extraLength,
        int isSet)
    {
        var value = Marshal.AllocHGlobal(Math.Max(1, valueBytes.Length));
        var extra = Marshal.AllocHGlobal(Math.Max(1, extraBytes.Length));
        try
        {
            if (valueBytes.Length > 0)
            {
                Marshal.Copy(valueBytes, 0, value, valueBytes.Length);
            }

            if (extraBytes.Length > 0)
            {
                Marshal.Copy(extraBytes, 0, extra, extraBytes.Length);
            }

            lock (_nativeGate)
            {
                return _exports!.PropertyControl(
                    0,
                    0,
                    0,
                    0,
                    propertyName,
                    value,
                    valueBytes.Length,
                    extra,
                    extraLength,
                    isSet);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(value);
            Marshal.FreeHGlobal(extra);
        }
    }

    private static void ValidateRoute(int input, int output)
    {
        if (input is < 0 or >= RazerMixer053EProtocol.RouteInputCount)
        {
            throw new ArgumentOutOfRangeException(nameof(input), "053E routing input must be 0..7.");
        }

        if (output is < 0 or >= RazerMixer053EProtocol.RouteOutputCount)
        {
            throw new ArgumentOutOfRangeException(nameof(output), "053E routing output must be 0..3.");
        }
    }

    private static bool TryDecodePropertyData(string? json, out byte[] data)
    {
        data = [];
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (root.TryGetProperty("status", out var status) &&
                status.ValueKind == JsonValueKind.String &&
                string.Equals(status.GetString(), "FAIL", StringComparison.Ordinal))
            {
                return false;
            }

            if (!root.TryGetProperty("data", out var payload) ||
                payload.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var bytes = new byte[payload.GetArrayLength()];
            var index = 0;
            foreach (var item in payload.EnumerateArray())
            {
                if (!item.TryGetInt32(out var value) || value is < 0 or > 255)
                {
                    return false;
                }

                bytes[index++] = (byte)value;
            }

            data = bytes;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryParseLeadingAsciiInt(ReadOnlySpan<byte> data, out int value)
    {
        value = 0;
        var index = 0;
        while (index < data.Length && data[index] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            index++;
        }

        var start = index;
        if (index < data.Length && data[index] is (byte)'+' or (byte)'-')
        {
            index++;
        }

        var digits = 0;
        while (index + digits < data.Length && data[index + digits] is >= (byte)'0' and <= (byte)'9')
        {
            digits++;
        }

        return digits > 0 &&
            int.TryParse(
                System.Text.Encoding.ASCII.GetString(data.Slice(start, index - start + digits)),
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out value);
    }

    private static bool IsPropertySuccessJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            return !document.RootElement.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "FAIL", StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private bool InitializeCore()
    {
        try
        {
            return _exports!.Initialize();
        }
        catch (Exception exception)
        {
            _initializeError = exception;
            return false;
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

    private static bool IsLoadFailure(Exception exception) =>
        exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
            MarshalDirectiveException or InvalidOperationException or TimeoutException;
}

public sealed record RazerMixer053ENativeDevice(
    int Id,
    int JackType,
    int DataFlow,
    int DeviceState,
    string Json);

public readonly record struct RazerMixer053ENativePeak(float Left, float Right);

public sealed record RazerMixer053ENativeDevicePeak(
    RazerMixer053ENativeDevice Device,
    RazerMixer053ENativePeak Peak);

public sealed record RazerMixer053ENativeProbe(
    IReadOnlyList<RazerMixer053ENativeDevice> CaptureDevices,
    IReadOnlyList<RazerMixer053ENativeDevice> RenderDevices,
    IReadOnlyList<RazerMixer053ENativeDevicePeak> Peaks);
