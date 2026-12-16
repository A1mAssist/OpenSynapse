using System.Runtime.InteropServices;

namespace OpenSynapse.Windows.Lighting;

/// <summary>
/// Optional P/Invoke bridge to RazerAppEngine's IoTNative.dll. The DLL and its
/// Razer_IoT_SDK dependency are never redistributed; only an installed, verified
/// middleware copy is loaded. Export signatures and callback shape come from the
/// official 7254 IotMgr ConfigureFFI table and IoTNative_v1.0.20.0.dll.
/// </summary>
public sealed class RazerIotNative : IRazerIotNative
{
    public const string DllFileName = "IoTNative.dll";

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int InitDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr PointerDelegate();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void FreeMallocDelegate(IntPtr pointer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolIntDelegate(int value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolPointerDelegate(IntPtr callback);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte BoolStringDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ConnectDelegate(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,
        int timeoutMs);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DisconnectDelegate([MarshalAs(UnmanagedType.LPUTF8Str)] string host);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RunFw25Delegate(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string commandName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string payloadJson,
        int payloadLength,
        byte isUdp);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int RunEsp32Delegate(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string host,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string commandName,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string payloadJson,
        int payloadLength);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void NativeCallbackDelegate(IntPtr ansiJson);

    private sealed record Exports(
        InitDelegate Init,
        BoolDelegate UnInit,
        PointerDelegate GetDllVersion,
        FreeMallocDelegate FreeMalloc,
        BoolPointerDelegate SetNodeFFIEvent,
        BoolIntDelegate StartMdnsDeviceScan,
        BoolDelegate StopMdnsDeviceScan,
        BoolStringDelegate IsNetDeviceConnected,
        ConnectDelegate ConnectNetDevice,
        DisconnectDelegate DisconnectNetDevice,
        RunFw25Delegate RunCmdFw25,
        RunEsp32Delegate RunCmdEsp32);

    private static readonly object LoadDirectoryGate = new();

    private readonly IntPtr _handle;
    private readonly Exports? _exports;
    private readonly Action<string>? _diagnostic;
    private readonly object _gate = new();
    private NativeCallbackDelegate? _callback;
    private bool _initialized;
    private bool _disposed;

    private RazerIotNative(
        IntPtr handle,
        string? dllPath,
        Exports? exports,
        string? loadFailure,
        Action<string>? diagnostic)
    {
        _handle = handle;
        _exports = exports;
        _diagnostic = diagnostic;
        DllPath = dllPath;
        LoadFailure = loadFailure;
        if (exports is not null)
        {
            try
            {
                DllVersion = ReadNativeString(exports.GetDllVersion, exports.FreeMalloc);
            }
            catch (Exception exception)
            {
                diagnostic?.Invoke($"IoTNative GetDLLVersion failed: {exception.Message}");
            }
        }
    }

    public bool IsLoaded => !_disposed && _handle != IntPtr.Zero && _exports is not null;

    public string? DllPath { get; }

    public string? DllVersion { get; }

    public string? LoadFailure { get; }

    public event Action<string>? RawEvent;

    public static RazerIotNative Load(Action<string>? diagnostic = null) =>
        Load(FindDll(), diagnostic);

    internal static RazerIotNative Load(string? path, Action<string>? diagnostic = null)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            diagnostic?.Invoke("IoTNative.dll was not found in OpenSynapse or installed Razer directories.");
            return new RazerIotNative(IntPtr.Zero, path, null, "IoTNative.dll was not found.", diagnostic);
        }

        IntPtr handle = IntPtr.Zero;
        try
        {
            // IoTNative dynamically loads Razer_IoT_SDK.dll from its own directory. The
            // probe confirmed that SetDllDirectory is required when the DLL is loaded
            // from an extracted middleware layout. Keep the change scoped to Load.
            lock (LoadDirectoryGate)
            {
                var previousError = Marshal.GetLastPInvokeError();
                SetDllDirectoryW(Path.GetDirectoryName(path));
                try
                {
                    handle = NativeLibrary.Load(path);
                }
                finally
                {
                    SetDllDirectoryW(null);
                    Marshal.SetLastPInvokeError(previousError);
                }
            }

            var exports = new Exports(
                LoadRequired<InitDelegate>(handle, "Init"),
                LoadRequired<BoolDelegate>(handle, "UnInit"),
                LoadRequired<PointerDelegate>(handle, "GetDLLVersion"),
                LoadRequired<FreeMallocDelegate>(handle, "FreeMalloc"),
                LoadRequired<BoolPointerDelegate>(handle, "SetNodeFFIEvent"),
                LoadRequired<BoolIntDelegate>(handle, "IOT_StartMdnsDeviceScan"),
                LoadRequired<BoolDelegate>(handle, "IOT_StopMdnsDeviceScan"),
                LoadRequired<BoolStringDelegate>(handle, "IOT_IsNetDeviceConnected"),
                LoadRequired<ConnectDelegate>(handle, "IOT_ConnectNetDevice"),
                LoadRequired<DisconnectDelegate>(handle, "IOT_DisconnectNetDevice"),
                LoadRequired<RunFw25Delegate>(handle, "IOT_RunCmdFw25"),
                LoadRequired<RunEsp32Delegate>(handle, "IOT_RunCmdEsp32"));
            return new RazerIotNative(handle, path, exports, null, diagnostic);
        }
        catch (Exception exception) when (IsLoadFailure(exception))
        {
            if (handle != IntPtr.Zero)
            {
                NativeLibrary.Free(handle);
            }

            var failure = $"IoTNative.dll could not be loaded from {path}: {exception.Message}";
            diagnostic?.Invoke(failure);
            return new RazerIotNative(IntPtr.Zero, path, null, failure, diagnostic);
        }
    }

    public RazerIotNativeInitResult Initialize()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!IsLoaded)
            {
                return RazerIotNativeInitResult.NotLoaded(LoadFailure);
            }

            if (_initialized)
            {
                return new RazerIotNativeInitResult(true, 1);
            }

            int code;
            try
            {
                code = _exports!.Init();
            }
            catch (Exception exception)
            {
                return new RazerIotNativeInitResult(
                    false,
                    -1,
                    $"IoTNative Init threw {exception.GetType().Name}: {exception.Message}");
            }

            if (code is not (0 or 1))
            {
                return new RazerIotNativeInitResult(
                    false,
                    code,
                    code switch
                    {
                        -1 => "IoTNative initialization failed with an unknown error.",
                        -2 => "IoTNative refused the Razer_IoT_SDK signature check.",
                        -3 => "IoTNative could not load Razer_IoT_SDK.dll from its directory.",
                        -4 => "IoTNative could not resolve required Razer_IoT_SDK exports.",
                        _ => $"IoTNative Init returned {code}.",
                    });
            }

            _initialized = true;
            _callback = OnNativeCallback;
            try
            {
                var registered = _exports!.SetNodeFFIEvent(
                    Marshal.GetFunctionPointerForDelegate(_callback)) != 0;
                if (!registered)
                {
                    _exports.UnInit();
                    _initialized = false;
                    _callback = null;
                    return new RazerIotNativeInitResult(
                        false,
                        code,
                        "IoTNative did not accept the NodeFFI callback.");
                }
            }
            catch (Exception exception)
            {
                try
                {
                    _exports!.UnInit();
                }
                catch
                {
                }

                _initialized = false;
                _callback = null;
                return new RazerIotNativeInitResult(
                    false,
                    code,
                    $"IoTNative SetNodeFFIEvent threw {exception.GetType().Name}: {exception.Message}");
            }

            return new RazerIotNativeInitResult(true, code);
        }
    }

    public bool StartMdnsScan(int durationMs)
    {
        lock (_gate)
        {
            return IsCallable && _exports!.StartMdnsDeviceScan(durationMs) != 0;
        }
    }

    public bool StopMdnsScan()
    {
        lock (_gate)
        {
            return IsCallable && _exports!.StopMdnsDeviceScan() != 0;
        }
    }

    public bool IsNetDeviceConnected(string host)
    {
        lock (_gate)
        {
            return IsCallable && _exports!.IsNetDeviceConnected(host) != 0;
        }
    }

    public int ConnectNetDevice(string host, int timeoutMs)
    {
        lock (_gate)
        {
            return IsCallable ? _exports!.ConnectNetDevice(host, timeoutMs) : int.MinValue;
        }
    }

    public int DisconnectNetDevice(string host)
    {
        lock (_gate)
        {
            return IsCallable ? _exports!.DisconnectNetDevice(host) : int.MinValue;
        }
    }

    public int RunCmdFw25(string host, string commandName, string payloadJson, int payloadLength, bool isUdp)
    {
        lock (_gate)
        {
            return IsCallable
                ? _exports!.RunCmdFw25(host, commandName, payloadJson, payloadLength, (byte)(isUdp ? 1 : 0))
                : -1;
        }
    }

    public int RunCmdEsp32(string host, string commandName, string payloadJson, int payloadLength)
    {
        lock (_gate)
        {
            return IsCallable ? _exports!.RunCmdEsp32(host, commandName, payloadJson, payloadLength) : -1;
        }
    }

    public void Dispose()
    {
        IntPtr handle;
        Exports? exports;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            RawEvent = null;
            if (_initialized)
            {
                try
                {
                    _exports!.UnInit();
                }
                catch (Exception exception)
                {
                    _diagnostic?.Invoke($"IoTNative UnInit failed: {exception.Message}");
                }

                _initialized = false;
            }

            handle = _handle;
            exports = _exports;
        }

        GC.KeepAlive(exports);
        GC.KeepAlive(_callback);
        _callback = null;
        if (handle != IntPtr.Zero)
        {
            NativeLibrary.Free(handle);
        }
    }

    public static string? FindDll() => FindDll(GetSearchRoots());

    internal static string? FindDll(IEnumerable<string> roots) =>
        RazerNativeFileSearch.FindDll(DllFileName, roots);

    internal static IReadOnlyList<string> GetSearchRoots()
    {
        var roots = new List<string> { AppContext.BaseDirectory };
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            roots.Add(Path.Combine(local, "Razer", "RazerAppEngine", "User Data", "Apps", "Common"));
            roots.Add(Path.Combine(local, "Razer", "RazerAppEngine", "User Data", "Apps", "Synapse"));
            roots.Add(Path.Combine(local, "Razer", "Synapse3", "Apps", "Common"));
            roots.Add(Path.Combine(local, "Razer", "Synapse3", "Apps", "Synapse"));
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (!string.IsNullOrWhiteSpace(programFiles))
        {
            roots.Add(Path.Combine(programFiles, "Razer", "Synapse3", "Apps", "Common"));
            roots.Add(Path.Combine(programFiles, "Razer", "Synapse3", "Apps", "Synapse"));
        }

        return roots;
    }

    private bool IsCallable => !_disposed && _initialized && _exports is not null;

    private void OnNativeCallback(IntPtr pointer)
    {
        if (pointer == IntPtr.Zero || _disposed)
        {
            return;
        }

        string? json = null;
        try
        {
            json = Marshal.PtrToStringUTF8(pointer);
            if (string.IsNullOrEmpty(json))
            {
                json = Marshal.PtrToStringAnsi(pointer);
            }
        }
        catch (Exception exception)
        {
            _diagnostic?.Invoke($"IoTNative callback string read failed: {exception.Message}");
            return;
        }

        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        try
        {
            RawEvent?.Invoke(json);
        }
        catch (Exception exception)
        {
            // Never allow a managed exception to unwind through a native callback.
            _diagnostic?.Invoke($"IoTNative callback handler failed: {exception.Message}");
        }
    }

    private static string? ReadNativeString(PointerDelegate read, FreeMallocDelegate free)
    {
        var pointer = read();
        if (pointer == IntPtr.Zero)
        {
            return null;
        }

        try
        {
            return Marshal.PtrToStringAnsi(pointer);
        }
        finally
        {
            free(pointer);
        }
    }

    private static T LoadRequired<T>(IntPtr handle, string name) where T : Delegate
    {
        if (!NativeLibrary.TryGetExport(handle, name, out var address) || address == IntPtr.Zero)
        {
            throw new EntryPointNotFoundException($"IoTNative export '{name}' was not found.");
        }

        return Marshal.GetDelegateForFunctionPointer<T>(address);
    }

    private static bool IsLoadFailure(Exception exception) =>
        exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or
            IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or
            MarshalDirectiveException;

    [DllImport("kernel32.dll", EntryPoint = "SetDllDirectoryW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string? directory);
}
